using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using PXOptimize.Core;
using PXOptimize.Domain;

namespace PXOptimize.App.Services;

/// <summary>Integrações com o Windows: inicialização automática, tarefas agendadas, tema da barra de título e regras de execução.</summary>
public static class SystemIntegration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "PXOptimize";
    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "PXOptimize.exe");

    public static void SetStartWithWindows(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (enabled) k.SetValue(RunName, $"\"{ExePath}\" --minimized");
        else k.DeleteValue(RunName, false);
    }

    public static bool IsStartWithWindows()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(RunName) != null;
    }

    public sealed record MaintenanceTask(string Name, string Argument, string Schedule, string Description);

    public static readonly MaintenanceTask[] MaintenanceTasks =
    {
        new("PX Optimize - Analise rapida", "--scheduled-scan", "WEEKLY", "Análise rápida semanal (somente leitura)."),
        new("PX Optimize - Limpeza autorizada", "--scheduled-clean", "MONTHLY", "Limpeza mensal apenas das categorias autorizadas em Configurações."),
        new("PX Optimize - Relatorio", "--scheduled-report", "MONTHLY", "Relatório HTML mensal salvo em Documentos\\PX Optimize."),
    };

    /// <summary>Cria a tarefa no Agendador do Windows para o usuário atual (sem privilégios elevados).</summary>
    public static async Task<(bool ok, string message)> CreateTaskAsync(MaintenanceTask t, string frequency, string time)
    {
        var sc = frequency switch { "Diariamente" => "DAILY", "Semanalmente" => "WEEKLY", "Mensalmente" => "MONTHLY", _ => t.Schedule };
        if (!System.Text.RegularExpressions.Regex.IsMatch(time, @"^([01]\d|2[0-3]):[0-5]\d$")) return (false, "Horário inválido (use HH:MM).");
        var args = new List<string> { "/Create", "/F", "/TN", "\\" + t.Name, "/TR", $"\"{ExePath}\" {t.Argument}", "/SC", sc, "/ST", time, "/RL", "LIMITED" };
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemExe("schtasks.exe"), args, TimeSpan.FromSeconds(30));
        return (r.ExitCode == 0, r.ExitCode == 0 ? $"Tarefa '{t.Name}' agendada ({frequency}, {time})." : (r.Error + r.Output).Trim());
    }

    public static async Task<(bool ok, string message)> DeleteTaskAsync(MaintenanceTask t)
    {
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemExe("schtasks.exe"), new[] { "/Delete", "/F", "/TN", "\\" + t.Name }, TimeSpan.FromSeconds(30));
        return (r.ExitCode == 0, r.ExitCode == 0 ? $"Tarefa '{t.Name}' removida." : (r.Error + r.Output).Trim());
    }

    public static async Task<bool> TaskExistsAsync(MaintenanceTask t)
    {
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemExe("schtasks.exe"), new[] { "/Query", "/TN", "\\" + t.Name }, TimeSpan.FromSeconds(15));
        return r.ExitCode == 0;
    }

    // ----- Regras para manutenção automática: não rodar durante jogos/tela cheia ou com bateria baixa -----
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

    public static (bool allowed, string reason) CanRunMaintenance(BatteryInfo battery)
    {
        try
        {
            if (SHQueryUserNotificationState(out var st) == 0 && st is 2 or 3 or 4)
                return (false, st == 3 ? "Aplicativo Direct3D em tela cheia (jogo) em execução." : "Usuário ocupado ou apresentação em andamento.");
        }
        catch { }
        if (battery.Present && battery.OnAc == false && battery.ChargePercent is < 40)
            return (false, $"Notebook na bateria com {battery.ChargePercent}%.");
        return (true, "");
    }

    // ----- Barra de título escura (Windows 10 20H1+ / Windows 11) -----
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void ApplyTitleBarTheme(Window w, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            var v = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref v, sizeof(int)) != 0) DwmSetWindowAttribute(hwnd, 19, ref v, sizeof(int));
        }
        catch { }
    }

    public static void OpenFolder(string path) => ProcessRunner.OpenShell("explorer.exe", $"\"{path}\"");

    public static void SelectInExplorer(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true }); } catch { }
    }
}
