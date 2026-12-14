using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using PXOptimize.Core;

namespace PXOptimize.Infrastructure;

/// <summary>Armazenamento de segredos (chaves de API) cifrados com DPAPI no escopo do usuário atual.</summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private readonly ISettingsStore _store;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PXOptimize.Secrets.v1");
    public DpapiSecretStore(ISettingsStore store) => _store = store;

    public void SetSecret(string name, string? value)
    {
        if (string.IsNullOrEmpty(value)) { _store.Remove("secret:" + name); return; }
        var enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
        _store.Set("secret:" + name, Convert.ToBase64String(enc));
    }

    public string? GetSecret(string name)
    {
        var b64 = _store.Get("secret:" + name);
        if (string.IsNullOrEmpty(b64)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(b64), Entropy, DataProtectionScope.CurrentUser)); }
        catch { return null; }
    }

    public bool HasSecret(string name) => !string.IsNullOrEmpty(_store.Get("secret:" + name));
}

/// <summary>Cifragem de dados pessoais em repouso com DPAPI (somente o mesmo usuário do Windows consegue decifrar).</summary>
public sealed class DpapiDataProtector : IDataProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PXOptimize.PersonalData.v1");

    public string Protect(string plain) =>
        "dp1:" + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain ?? ""), Entropy, DataProtectionScope.CurrentUser));

    public string? Unprotect(string protectedText)
    {
        if (string.IsNullOrEmpty(protectedText)) return "";
        if (!protectedText.StartsWith("dp1:", StringComparison.Ordinal)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedText[4..]), Entropy, DataProtectionScope.CurrentUser)); }
        catch { return null; }
    }
}

/// <summary>Log estruturado (JSON por linha) em %LOCALAPPDATA%\PXOptimize\logs.</summary>
public sealed class FileLogService : ILogService
{
    private readonly object _lock = new();
    private string FilePath => Path.Combine(AppPaths.Logs, $"pxoptimize-{DateTime.Now:yyyyMMdd}.log");

    private void Write(string level, string source, string message, Exception? ex = null)
    {
        var line = JsonSerializer.Serialize(new { t = DateTime.Now.ToString("o"), level, source, message, exception = ex?.ToString() });
        lock (_lock)
        {
            try { File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8); } catch { }
        }
        Debug.WriteLine($"[{level}] {source}: {message}");
    }

    public void Info(string source, string message) => Write("INFO", source, message);
    public void Warn(string source, string message) => Write("WARN", source, message);
    public void Error(string source, string message, Exception? ex = null) => Write("ERROR", source, message, ex);

    public static void CleanOldLogs(int days)
    {
        try
        {
            foreach (var f in Directory.GetFiles(AppPaths.Logs, "*.log"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-days)) File.Delete(f);
        }
        catch { }
    }
}

/// <summary>
/// Executa comandos privilegiados iniciando o PXOptimize.PrivilegedWorker com elevação (UAC).
/// O comando é validado antes do envio e novamente dentro do worker. O resultado volta por arquivo JSON
/// em uma pasta do perfil do usuário; nenhuma porta de rede é aberta.
/// </summary>
public sealed class ElevationService : IElevationService
{
    private readonly ILogService _log;
    public ElevationService(ILogService log) => _log = log;

    public bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static string WorkerPath => Path.Combine(AppContext.BaseDirectory, "PXOptimize.PrivilegedWorker.exe");

    public async Task<PrivilegedResult> RunAsync(PrivilegedCommand command, CancellationToken ct = default)
    {
        var err = command.Validate();
        if (err != null) return PrivilegedResult.Fail(err);
        if (!File.Exists(WorkerPath)) return PrivilegedResult.Fail("Componente PXOptimize.PrivilegedWorker.exe não encontrado na pasta do aplicativo.");

        var resultFile = Path.Combine(AppPaths.Worker, Guid.NewGuid().ToString("N") + ".json");
        var psi = new ProcessStartInfo(WorkerPath)
        {
            UseShellExecute = true,
            Verb = IsElevated ? "" : "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            Arguments = $"--command {command.ToBase64()} --result \"{resultFile}\"",
        };
        _log.Info("Elevation", $"Solicitando operação privilegiada: {command.Operation}");
        Process? p;
        try { p = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return PrivilegedResult.Fail("A elevação foi cancelada pelo usuário.");
        }
        catch (Exception ex) { return PrivilegedResult.Fail(ex.Message); }
        if (p == null) return PrivilegedResult.Fail("Não foi possível iniciar o processo privilegiado.");
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { return PrivilegedResult.Fail("Operação cancelada. O processo privilegiado pode continuar em execução até concluir com segurança."); }

        try
        {
            if (!File.Exists(resultFile)) return PrivilegedResult.Fail($"O processo privilegiado terminou sem resultado (código {p.ExitCode}).");
            var json = await File.ReadAllTextAsync(resultFile, ct);
            File.Delete(resultFile);
            var r = JsonSerializer.Deserialize<PrivilegedResult>(json);
            _log.Info("Elevation", $"Operação {command.Operation} concluída: sucesso={r?.Success}");
            return r ?? PrivilegedResult.Fail("Resultado inválido do processo privilegiado.");
        }
        catch (Exception ex) { return PrivilegedResult.Fail(ex.Message); }
    }
}
