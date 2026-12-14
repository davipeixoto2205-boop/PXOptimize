using System.Diagnostics;
using System.Management;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PXOptimize.Core;

namespace PXOptimize.PrivilegedWorker;

/// <summary>
/// Processo privilegiado do PX Optimize. Executa SOMENTE operações da lista de permissões definida em
/// <see cref="PrivilegedCommand.AllowedOperations"/>, revalidando todos os parâmetros. Nunca executa texto livre,
/// scripts ou comandos recebidos. Grava o resultado em um arquivo JSON na pasta de trabalho do PX Optimize.
/// </summary>
internal static class Program
{
    private static readonly Regex ResultName = new(@"^[0-9a-f]{32}\.json$", RegexOptions.Compiled);

    private static int Main(string[] args)
    {
        string? b64 = null, resultPath = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--command") b64 = args[i + 1];
            if (args[i] == "--result") resultPath = args[i + 1];
        }
        if (b64 == null || resultPath == null || !IsValidResultPath(resultPath)) return 2;

        PrivilegedResult result;
        var cmd = PrivilegedCommand.FromBase64(b64);
        if (cmd == null) result = PrivilegedResult.Fail("Comando inválido.");
        else
        {
            var err = cmd.Validate();
            if (err != null) result = PrivilegedResult.Fail(err);
            else
            {
                try { result = Execute(cmd).GetAwaiter().GetResult(); }
                catch (Exception ex) { result = PrivilegedResult.Fail(ex.Message); }
            }
            Audit(cmd, result);
        }
        File.WriteAllText(resultPath, JsonSerializer.Serialize(result), Encoding.UTF8);
        return result.Success ? 0 : 1;
    }

    /// <summary>O arquivo de resultado deve ser {guid}.json dentro de uma pasta ...\PXOptimize\worker.</summary>
    private static bool IsValidResultPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full) ?? "";
            return ResultName.IsMatch(Path.GetFileName(full))
                   && dir.EndsWith(@"\PXOptimize\worker", StringComparison.OrdinalIgnoreCase)
                   && Directory.Exists(dir) && !File.Exists(full);
        }
        catch { return false; }
    }

    private static void Audit(PrivilegedCommand cmd, PrivilegedResult r)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PXOptimize", "audit");
            Directory.CreateDirectory(dir);
            var line = JsonSerializer.Serialize(new { t = DateTime.Now.ToString("o"), user = Environment.UserName, op = cmd.Operation, args = cmd.Args, success = r.Success, exit = r.ExitCode, error = r.Error });
            File.AppendAllText(Path.Combine(dir, $"privileged-{DateTime.Now:yyyyMM}.log"), line + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }

    private static string Sys(string exe) => ProcessRunner.SystemExe(exe);

    private static async Task<PrivilegedResult> Run(string exe, params string[] args)
    {
        var r = await ProcessRunner.RunAsync(exe, args, TimeSpan.FromHours(2), encoding: exe.EndsWith("sfc.exe", StringComparison.OrdinalIgnoreCase) ? Encoding.Unicode : null);
        var output = r.Output.Replace("\0", "");
        return new PrivilegedResult(r.ExitCode == 0 && !r.TimedOut, r.ExitCode, output, r.TimedOut ? "Tempo limite excedido." : r.Error);
    }

    private static async Task<PrivilegedResult> Execute(PrivilegedCommand c)
    {
        switch (c.Operation)
        {
            case "service-set-start":
            {
                var mode = c.Arg("mode");
                var scMode = mode switch { "Automatic" => "auto", "AutomaticDelayed" => "delayed-auto", "Manual" => "demand", "Disabled" => "disabled", _ => throw new InvalidOperationException() };
                return await Run(Sys("sc.exe"), "config", c.Arg("name"), "start=", scMode);
            }
            case "service-start": return await Run(Sys("sc.exe"), "start", c.Arg("name"));
            case "service-stop": return await Run(Sys("sc.exe"), "stop", c.Arg("name"));
            case "sfc-scan": return await Run(Sys("sfc.exe"), "/scannow");
            case "dism-checkhealth": return await Run(Sys("dism.exe"), "/Online", "/Cleanup-Image", "/CheckHealth");
            case "dism-scanhealth": return await Run(Sys("dism.exe"), "/Online", "/Cleanup-Image", "/ScanHealth");
            case "dism-restorehealth": return await Run(Sys("dism.exe"), "/Online", "/Cleanup-Image", "/RestoreHealth");
            case "dism-component-cleanup": return await Run(Sys("dism.exe"), "/Online", "/Cleanup-Image", "/StartComponentCleanup");
            case "chkdsk-scan": return await Run(Sys("chkdsk.exe"), c.Arg("drive").ToUpperInvariant(), "/scan");
            case "defrag-optimize": return await Run(Sys("defrag.exe"), c.Arg("drive").ToUpperInvariant(), "/O", "/U", "/V");
            case "driver-export":
            {
                var dest = c.Arg("destination");
                Directory.CreateDirectory(dest);
                return await Run(Sys("pnputil.exe"), "/export-driver", "*", dest);
            }
            case "create-restore-point": return CreateRestorePoint(c.Arg("description"));
            case "startup-approved-set":
            {
                var path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + c.Arg("subkey");
                using var k = Registry.LocalMachine.CreateSubKey(path, true);
                var data = new byte[12];
                if (c.Arg("enabled") == "true") data[0] = 0x02;
                else { data[0] = 0x03; BitConverter.GetBytes(DateTime.Now.ToFileTimeUtc()).CopyTo(data, 4); }
                k.SetValue(c.Arg("name"), data, RegistryValueKind.Binary);
                return new PrivilegedResult(true, 0, "Item de inicialização atualizado.", "");
            }
            case "clean-system-temp":
            {
                var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
                long freed = 0; var count = 0; var skipped = 0;
                foreach (var f in PXOptimize.Cleaner.CleanupEngine.SafeEnumerate(root, "*", true, CancellationToken.None))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        if (DateTime.Now - fi.LastWriteTime < TimeSpan.FromHours(24) || !PathGuard.IsUnder(f, root)) continue;
                        var len = fi.Length; fi.Delete(); freed += len; count++;
                    }
                    catch { skipped++; }
                }
                return new PrivilegedResult(true, 0, $"{count} arquivos removidos ({Fmt.Bytes(freed)}); {skipped} em uso ou protegidos foram mantidos.|{freed}", "");
            }
            case "network-renew-ip":
            {
                var a = await Run(Sys("ipconfig.exe"), "/release");
                var b = await Run(Sys("ipconfig.exe"), "/renew");
                return new PrivilegedResult(b.Success, b.ExitCode, a.Output + Environment.NewLine + b.Output, b.Error);
            }
            case "network-winsock-reset":
            {
                var a = await Run(Sys("netsh.exe"), "winsock", "reset");
                var b = await Run(Sys("netsh.exe"), "int", "ip", "reset");
                return new PrivilegedResult(a.Success, a.ExitCode, a.Output + Environment.NewLine + b.Output + Environment.NewLine + "Reinicie o computador para concluir.", a.Error + b.Error);
            }
            case "storage-reliability":
            {
                var rel = PXOptimize.Hardware.StorageCollector.ReadReliabilityCounters();
                return new PrivilegedResult(true, 0, JsonSerializer.Serialize(rel), "");
            }
        }
        return PrivilegedResult.Fail("Operação não implementada.");
    }

    private static PrivilegedResult CreateRestorePoint(string description)
    {
        try
        {
            using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
            using var inParams = cls.GetMethodParameters("CreateRestorePoint");
            inParams["Description"] = "PX Optimize: " + description;
            inParams["RestorePointType"] = 12; // MODIFY_SETTINGS
            inParams["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
            using var outParams = cls.InvokeMethod("CreateRestorePoint", inParams, null);
            var code = Convert.ToInt32(outParams["ReturnValue"]);
            return code == 0
                ? new PrivilegedResult(true, 0, "Ponto de restauração criado.", "")
                : new PrivilegedResult(false, code, "", code == 1058 ? "A Proteção do Sistema está desativada nesta unidade." : $"O Windows recusou a criação (código {code}). O Windows permite no máximo um ponto a cada 24 horas por padrão.");
        }
        catch (Exception ex) { return PrivilegedResult.Fail("Proteção do Sistema indisponível: " + ex.Message); }
    }
}
