namespace PXOptimize.Domain;

/// <summary>Texto padrão para informações que não puderam ser coletadas. Nunca inventamos valores.</summary>
public static class NA
{
    public const string Text = "Não disponível";
    public static string Or(string? value) => string.IsNullOrWhiteSpace(value) ? Text : value.Trim();
    public static string Or<T>(T? value, Func<T, string> format) where T : struct => value.HasValue ? format(value.Value) : Text;
}

public sealed class OsInfo
{
    public string ComputerName { get; set; } = NA.Text;
    public string Caption { get; set; } = NA.Text;
    public string Version { get; set; } = NA.Text;
    public string Build { get; set; } = NA.Text;
    public string DisplayVersion { get; set; } = NA.Text;
    public string Architecture { get; set; } = NA.Text;
    public DateTime? InstallDate { get; set; }
    public DateTime? LastBoot { get; set; }
    public string Manufacturer { get; set; } = NA.Text;
    public string Model { get; set; } = NA.Text;
    public bool? IsLaptop { get; set; }
    public bool? HypervisorPresent { get; set; }
    public TimeSpan? Uptime => LastBoot.HasValue ? DateTime.Now - LastBoot.Value : null;
}

public sealed class CpuInfo
{
    public string Manufacturer { get; set; } = NA.Text;
    public string Name { get; set; } = NA.Text;
    public string Architecture { get; set; } = NA.Text;
    public int? Cores { get; set; }
    public int? Threads { get; set; }
    public int? BaseClockMhz { get; set; }
    public int? MaxClockMhz { get; set; }
    public int? L2CacheKb { get; set; }
    public int? L3CacheKb { get; set; }
    public string Socket { get; set; } = NA.Text;
    public string Virtualization { get; set; } = NA.Text;
    public List<string> InstructionSets { get; set; } = new();
}

public sealed class GpuInfo
{
    public string Name { get; set; } = NA.Text;
    public string Manufacturer { get; set; } = NA.Text;
    public long? VramBytes { get; set; }
    public string DriverVersion { get; set; } = NA.Text;
    public string DriverDate { get; set; } = NA.Text;
    public string Kind { get; set; } = NA.Text; // "Integrada (provável)", "Dedicada (provável)"
    public string VideoProcessor { get; set; } = NA.Text;
    public string CurrentMode { get; set; } = NA.Text;
    public string PnpDeviceId { get; set; } = NA.Text;
}

public sealed class MemoryModule
{
    public string Slot { get; set; } = NA.Text;
    public string Manufacturer { get; set; } = NA.Text;
    public string PartNumber { get; set; } = NA.Text;
    public long CapacityBytes { get; set; }
    public int? SpeedMhz { get; set; }
    public int? ConfiguredSpeedMhz { get; set; }
    public string MemoryType { get; set; } = NA.Text;
    public string FormFactor { get; set; } = NA.Text;
}

public sealed class MemoryInfo
{
    public long TotalBytes { get; set; }
    public List<MemoryModule> Modules { get; set; } = new();
    public int? SlotsTotal { get; set; }
    public int SlotsUsed => Modules.Count;
    public string Type => Modules.Select(m => m.MemoryType).FirstOrDefault(t => t != NA.Text) ?? NA.Text;
    public int? ConfiguredSpeed => Modules.Select(m => m.ConfiguredSpeedMhz ?? m.SpeedMhz).FirstOrDefault(v => v.HasValue);
}

public sealed class BoardInfo
{
    public string Manufacturer { get; set; } = NA.Text;
    public string Product { get; set; } = NA.Text;
    public string Version { get; set; } = NA.Text;
    public string Chipset { get; set; } = NA.Text;
    public string BiosVendor { get; set; } = NA.Text;
    public string BiosVersion { get; set; } = NA.Text;
    public string BiosDate { get; set; } = NA.Text;
    public string FirmwareType { get; set; } = NA.Text;
    public string SecureBoot { get; set; } = NA.Text;
    public string Tpm { get; set; } = NA.Text;
}

public sealed class PhysicalDiskInfo
{
    public string DeviceId { get; set; } = NA.Text;
    public string Model { get; set; } = NA.Text;
    public long SizeBytes { get; set; }
    public DiskMediaKind Media { get; set; }
    public string BusType { get; set; } = NA.Text;
    public string HealthStatus { get; set; } = NA.Text; // Íntegro, Aviso, Não íntegro
    public string OperationalStatus { get; set; } = NA.Text;
    public string Firmware { get; set; } = NA.Text;
    public int? TemperatureC { get; set; }
    public int? WearPercent { get; set; }
    public long? PowerOnHours { get; set; }
    public long? ReadErrorsTotal { get; set; }
    public long? WriteErrorsTotal { get; set; }
    public string KindText => Media switch
    {
        DiskMediaKind.HDD => "HDD",
        DiskMediaKind.SSD => BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase) ? "SSD NVMe" : BusType.Equals("SATA", StringComparison.OrdinalIgnoreCase) ? "SSD SATA" : "SSD",
        DiskMediaKind.SCM => "SCM",
        _ => "Desconhecido"
    };
}

public sealed class VolumeInfo
{
    public string Letter { get; set; } = "";
    public string Label { get; set; } = "";
    public string FileSystem { get; set; } = "";
    public string DriveType { get; set; } = "";
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    public bool IsSystem { get; set; }
    public long UsedBytes => TotalBytes - FreeBytes;
    public double FreePercent => TotalBytes > 0 ? FreeBytes * 100.0 / TotalBytes : 0;
    public double UsedPercent => 100 - FreePercent;
}

public sealed class BatteryInfo
{
    public bool Present { get; set; }
    public string Name { get; set; } = NA.Text;
    public int? ChargePercent { get; set; }
    public string Status { get; set; } = NA.Text;
    public bool? OnAc { get; set; }
    public long? DesignCapacityMwh { get; set; }
    public long? FullChargeCapacityMwh { get; set; }
    public int? CycleCount { get; set; }
    public int? EstimatedRuntimeMin { get; set; }
    public long? ChargeRateMw { get; set; }
    public long? DischargeRateMw { get; set; }
    public double? WearPercent => DesignCapacityMwh is > 0 && FullChargeCapacityMwh is > 0
        ? Math.Max(0, 100.0 - FullChargeCapacityMwh.Value * 100.0 / DesignCapacityMwh.Value) : null;
}

public sealed class NetAdapterInfo
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Type { get; set; } = "";
    public string Status { get; set; } = "";
    public long SpeedMbps { get; set; }
    public string Mac { get; set; } = NA.Text;
    public List<string> IPv4 { get; set; } = new();
    public List<string> IPv6 { get; set; } = new();
    public List<string> Gateways { get; set; } = new();
    public List<string> Dns { get; set; } = new();
    public bool? Dhcp { get; set; }
    public string IPv4Text => IPv4.Count == 0 ? NA.Text : string.Join(", ", IPv4);
    public string GatewayText => Gateways.Count == 0 ? NA.Text : string.Join(", ", Gateways);
    public string DnsText => Dns.Count == 0 ? NA.Text : string.Join(", ", Dns);
}

public sealed class MonitorInfo
{
    public string Name { get; set; } = NA.Text;
    public string Manufacturer { get; set; } = NA.Text;
    public string ProductCode { get; set; } = NA.Text;
    public string Year { get; set; } = NA.Text;
}

public sealed class DeviceInfo
{
    public string Name { get; set; } = NA.Text;
    public string Class { get; set; } = NA.Text;
    public string Manufacturer { get; set; } = NA.Text;
    public string Status { get; set; } = NA.Text;
    public int ErrorCode { get; set; }
    public string ErrorText { get; set; } = "";
    public string DeviceId { get; set; } = NA.Text;
}

public sealed class DriverInfo
{
    public string DeviceName { get; set; } = NA.Text;
    public string DeviceClass { get; set; } = NA.Text;
    public string Manufacturer { get; set; } = NA.Text;
    public string Version { get; set; } = NA.Text;
    public string Date { get; set; } = NA.Text;
    public bool? IsSigned { get; set; }
    public string Signer { get; set; } = NA.Text;
    public string InfName { get; set; } = NA.Text;
    public string HardwareId { get; set; } = NA.Text;
    public int ErrorCode { get; set; }
    public string Status { get; set; } = "OK";
    public string SignedText => IsSigned switch { true => "Assinado", false => "Sem assinatura", _ => NA.Text };
}

public sealed class SystemSnapshot
{
    public DateTime CollectedAt { get; set; } = DateTime.Now;
    public OsInfo Os { get; set; } = new();
    public CpuInfo Cpu { get; set; } = new();
    public List<GpuInfo> Gpus { get; set; } = new();
    public MemoryInfo Memory { get; set; } = new();
    public BoardInfo Board { get; set; } = new();
    public List<PhysicalDiskInfo> Disks { get; set; } = new();
    public List<VolumeInfo> Volumes { get; set; } = new();
    public BatteryInfo Battery { get; set; } = new();
    public List<NetAdapterInfo> Adapters { get; set; } = new();
    public List<MonitorInfo> Monitors { get; set; } = new();
    public List<string> CollectionErrors { get; set; } = new();
}
