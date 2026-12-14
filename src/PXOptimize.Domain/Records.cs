namespace PXOptimize.Domain;

public sealed class TemperatureReading
{
    public string Sensor { get; set; } = "";
    public double Celsius { get; set; }
    public string Source { get; set; } = "";
}

public sealed class MetricsSample
{
    public DateTime Timestamp { get; set; }
    public double CpuPercent { get; set; }
    public double[] PerCorePercent { get; set; } = Array.Empty<double>();
    public double? CpuFrequencyMhz { get; set; }
    public double RamPercent { get; set; }
    public long RamUsedBytes { get; set; }
    public long RamTotalBytes { get; set; }
    public long CommitUsedBytes { get; set; }
    public long CommitLimitBytes { get; set; }
    public long CachedBytes { get; set; }
    public double? GpuPercent { get; set; }
    public long? VramUsedBytes { get; set; }
    public double DiskReadBps { get; set; }
    public double DiskWriteBps { get; set; }
    public double DiskActivePercent { get; set; }
    public double NetRxBps { get; set; }
    public double NetTxBps { get; set; }
    public int ProcessCount { get; set; }
    public int? BatteryPercent { get; set; }
    public List<TemperatureReading> Temperatures { get; set; } = new();
}

public sealed class ProcessEntry
{
    public int Pid { get; set; }
    public int ParentPid { get; set; }
    public string Name { get; set; } = "";
    public double CpuPercent { get; set; }
    public long WorkingSetBytes { get; set; }
    public long PrivateBytes { get; set; }
    public double IoBps { get; set; }
    public double? GpuPercent { get; set; }
    public string SignatureStatus { get; set; } = "";
    public long? GrowthBytes { get; set; }
    public int Threads { get; set; }
    public int Handles { get; set; }
    public int SessionId { get; set; }
    public int BasePriority { get; set; }
    public DateTime? StartTime { get; set; }
    public string Path { get; set; } = "";
    public string Company { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsCritical { get; set; }
    /// <summary>Classe de prioridade derivada da prioridade base do processo (4, 6, 8, 10, 13, 24 e variações de serviços).</summary>
    public string PriorityText => BasePriority switch
    {
        0 => "—",
        <= 5 => "Ociosa",
        <= 7 => "Abaixo do normal",
        <= 9 => "Normal",
        <= 12 => "Acima do normal",
        <= 15 => "Alta",
        _ => "Tempo real"
    };
    public string RunningTime => StartTime.HasValue ? FormatSpan(DateTime.Now - StartTime.Value) : "—";
    private static string FormatSpan(TimeSpan t) => t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h" : t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}min" : $"{t.Minutes}min {t.Seconds}s";
}

public sealed class StartupEntry
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string Path { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Source { get; set; } = ""; // Ex.: HKCU Run, Pasta de inicialização, Tarefa agendada
    public string Scope { get; set; } = ""; // Usuário / Todos os usuários
    public bool Enabled { get; set; }
    public bool CanToggle { get; set; }
    public bool RequiresAdmin { get; set; }
    public string ApprovedHive { get; set; } = ""; // HKCU / HKLM
    public string ApprovedSubKey { get; set; } = ""; // Run / Run32 / StartupFolder
    public string Recommendation { get; set; } = "";
    public string Impact { get; set; } = "Não medido";
    public string Reason { get; set; } = "";
    public string StateText => Enabled ? "Ativado" : "Desativado";
}

public sealed class ServiceEntry
{
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Description { get; set; } = "";
    public string State { get; set; } = "";
    public string StartMode { get; set; } = "";
    public bool DelayedAutoStart { get; set; }
    public string Account { get; set; } = "";
    public string PathName { get; set; } = "";
    public string Company { get; set; } = "";
    public string Category { get; set; } = "";
    public string Importance { get; set; } = "";
    public bool IsProtected { get; set; }
    public List<string> DependsOn { get; set; } = new();
    public List<string> Dependents { get; set; } = new();
    public string DependsOnText => DependsOn.Count == 0 ? "—" : string.Join(", ", DependsOn);
    public string DependentsText => Dependents.Count == 0 ? "—" : string.Join(", ", Dependents);
    public string StartModeText => StartMode switch
    {
        "Auto" => DelayedAutoStart ? "Automático (atraso)" : "Automático",
        "Manual" => "Manual",
        "Disabled" => "Desativado",
        "Boot" => "Boot",
        "System" => "Sistema",
        _ => StartMode
    };
    public string StateText => State switch { "Running" => "Em execução", "Stopped" => "Parado", "Paused" => "Pausado", _ => State };
}

public sealed class InstalledApp
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Publisher { get; set; } = "";
    public long? SizeBytes { get; set; }
    public DateTime? InstallDate { get; set; }
    public string InstallLocation { get; set; } = "";
    public string UninstallString { get; set; } = "";
    public string QuietUninstallString { get; set; } = "";
    public string Kind { get; set; } = "Win32"; // Win32, MSI, Store
    public string Scope { get; set; } = "";
    public string RegistryKey { get; set; } = "";
    public string? UpdateAvailable { get; set; }
}

public sealed class RecoveryRecord
{
    public long Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public string ActionId { get; set; } = "";
    public string Target { get; set; } = "";
    public string OriginalValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public bool Reversible { get; set; }
    public DateTime? RestoredAt { get; set; }
    public string Notes { get; set; } = "";
    public string StatusText => !Reversible ? "Irreversível" : RestoredAt.HasValue ? $"Restaurado em {RestoredAt:dd/MM/yyyy HH:mm}" : "Pode ser restaurado";
}

public sealed class HistoryEntry
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string Category { get; set; } = "";
    public string Action { get; set; } = "";
    public string Details { get; set; } = "";
    public string Result { get; set; } = "";
    public RiskLevel Risk { get; set; } = RiskLevel.Leitura;
}

public sealed class AlertRecord
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string Kind { get; set; } = "";
    public Severity Severity { get; set; }
    public string Message { get; set; } = "";
}

public sealed class BenchmarkResult
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string Test { get; set; } = "";
    public string Methodology { get; set; } = "";
    public double Value { get; set; }
    public string Unit { get; set; } = "";
    public string Details { get; set; } = "";
}

public sealed class GameEntry
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Platform { get; set; } = "";
    public string InstallPath { get; set; } = "";
    public string Executable { get; set; } = "";
    public string LaunchUri { get; set; } = "";
    public string PowerPlanGuid { get; set; } = "";
    public bool RaisePriority { get; set; }
    public bool IsManual { get; set; }
    public long? SizeBytes { get; set; }
}

public sealed class AiMessage
{
    public string Role { get; set; } = "user"; // system, user, assistant
    public string Content { get; set; } = "";
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Provider { get; set; } = "";
    public List<string> SuggestedActions { get; set; } = new();
}

public sealed class EventEntry
{
    public DateTime Time { get; set; }
    public string Log { get; set; } = "";
    public string Source { get; set; } = "";
    public int EventId { get; set; }
    public string Level { get; set; } = "";
    public string Message { get; set; } = "";
    public string Explanation { get; set; } = "";
}

/// <summary>Cliente de um técnico (edição Technician). Nome, contato e observações são gravados cifrados.</summary>
public sealed class ClientRecord
{
    public long Id { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string Name { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Notes { get; set; } = "";
    public int VisitCount { get; set; }
}

/// <summary>Atendimento: computador identificado por hash, resumo e pontuações antes/depois.</summary>
public sealed class ServiceVisit
{
    public long Id { get; set; }
    public long ClientId { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string MachineName { get; set; } = "";
    public string MachineId { get; set; } = "";
    public string Summary { get; set; } = "";
    public int? ScoreBefore { get; set; }
    public int? ScoreAfter { get; set; }
    public string ReportPath { get; set; } = "";
    public string ScoreText => $"{(ScoreBefore?.ToString() ?? "—")} → {(ScoreAfter?.ToString() ?? "—")}";
}

public sealed class PowerPlan
{
    public string Guid { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Active { get; set; }
}
