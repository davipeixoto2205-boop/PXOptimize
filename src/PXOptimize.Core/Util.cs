using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PXOptimize.Core;

public static class Fmt
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };
    public static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Bytes(long bytes) => Bytes((double)bytes);
    public static string Bytes(double bytes)
    {
        if (bytes < 0) bytes = 0;
        var u = 0;
        while (bytes >= 1024 && u < Units.Length - 1) { bytes /= 1024; u++; }
        return u == 0 ? $"{bytes:0} {Units[u]}" : string.Format(PtBr, "{0:0.##} {1}", bytes, Units[u]);
    }
    public static string Rate(double bps) => Bytes(bps) + "/s";
    public static string Bits(double bytesPerSec)
    {
        var b = bytesPerSec * 8;
        return b >= 1e9 ? string.Format(PtBr, "{0:0.##} Gbps", b / 1e9) : b >= 1e6 ? string.Format(PtBr, "{0:0.##} Mbps", b / 1e6) : string.Format(PtBr, "{0:0.#} Kbps", b / 1e3);
    }
    public static string Span(TimeSpan? t)
    {
        if (t is null) return Domain.NA.Text;
        var v = t.Value;
        return v.TotalDays >= 1 ? $"{(int)v.TotalDays}d {v.Hours}h {v.Minutes}min" : $"{v.Hours}h {v.Minutes}min";
    }
    public static string Date(DateTime? d) => d.HasValue ? d.Value.ToString("dd/MM/yyyy HH:mm", PtBr) : Domain.NA.Text;
}

public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut);

/// <summary>
/// Execução de processos externos com lista de argumentos (sem shell, sem concatenação de strings),
/// evitando injeção de comandos.
/// </summary>
public static class ProcessRunner
{
    static ProcessRunner() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Encoding OemEncoding
    {
        get
        {
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { return Encoding.UTF8; }
        }
    }

    public static async Task<ProcessResult> RunAsync(string fileName, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default, Encoding? encoding = null, Action<string>? onLine = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding ?? OemEncoding,
            StandardErrorEncoding = encoding ?? OemEncoding,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var sbOut = new StringBuilder();
        var sbErr = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) { lock (sbOut) sbOut.AppendLine(e.Data); onLine?.Invoke(e.Data); } };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sbErr) sbErr.AppendLine(e.Data); };
        try { p.Start(); }
        catch (Exception ex) { return new ProcessResult(-1, "", ex.Message, false); }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            if (ct.IsCancellationRequested) throw;
            return new ProcessResult(-1, sbOut.ToString(), sbErr.ToString(), true);
        }
        p.WaitForExit();
        return new ProcessResult(p.ExitCode, sbOut.ToString(), sbErr.ToString(), false);
    }

    public static string SystemExe(string name) => Path.Combine(Environment.SystemDirectory, name);

    /// <summary>Abre um URI oficial (ms-settings:, windowsdefender:, https://) ou ferramenta do sistema via shell.</summary>
    public static bool OpenShell(string target, string? args = null)
    {
        try
        {
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (args != null) psi.Arguments = args;
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Escapa um texto como literal de string do PowerShell entre aspas simples (sem interpolação).</summary>
    public static string PsLiteral(string value) => "'" + value.Replace("'", "''") + "'";
}

/// <summary>Contexto de anonimização: remove nome do usuário e do computador de textos exportados.</summary>
public static class Anonymizer
{
    public static string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var user = Environment.UserName;
        var machine = Environment.MachineName;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile)) text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        if (user.Length >= 3) text = text.Replace(user, "<usuário>", StringComparison.OrdinalIgnoreCase);
        if (machine.Length >= 3) text = text.Replace(machine, "<computador>", StringComparison.OrdinalIgnoreCase);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\b([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", "<MAC>");
        return text;
    }
}
