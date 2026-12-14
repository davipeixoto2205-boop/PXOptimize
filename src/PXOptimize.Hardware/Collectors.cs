using System.Globalization;
using Microsoft.Win32;
using PXOptimize.Domain;

namespace PXOptimize.Hardware;

public static class StorageCollector
{
    /// <summary>Discos físicos via MSFT_PhysicalDisk (Storage Management API), que diferencia HDD/SSD e barramento.</summary>
    public static List<PhysicalDiskInfo> CollectPhysicalDisks()
    {
        var list = new List<PhysicalDiskInfo>();
        foreach (var r in Wmi.Query("SELECT DeviceId, FriendlyName, Model, Size, MediaType, BusType, HealthStatus, OperationalStatus, FirmwareVersion FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
        {
            list.Add(new PhysicalDiskInfo
            {
                DeviceId = NA.Or(r.Str("DeviceId")),
                Model = NA.Or(r.Str("FriendlyName") ?? r.Str("Model")),
                SizeBytes = r.Long("Size") ?? 0,
                Media = r.Int("MediaType") switch { 3 => DiskMediaKind.HDD, 4 => DiskMediaKind.SSD, 5 => DiskMediaKind.SCM, _ => DiskMediaKind.Desconhecido },
                BusType = r.Int("BusType") switch
                {
                    1 => "SCSI", 3 => "ATA", 6 => "Fibre Channel", 7 => "USB", 8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC",
                    15 => "Virtual (arquivo)", 16 => "Espaços de Armazenamento", 17 => "NVMe", _ => NA.Text
                },
                HealthStatus = r.Int("HealthStatus") switch { 0 => "Íntegro", 1 => "Aviso", 2 => "Não íntegro", _ => NA.Text },
                OperationalStatus = (r["OperationalStatus"] as ushort[])?.FirstOrDefault() switch { 2 => "OK", 3 => "Degradado", 5 => "Falha prevista", 6 => "Erro", 10 => "Parado", 0 or null => NA.Text, var x => x.ToString()! },
                Firmware = NA.Or(r.Str("FirmwareVersion")),
            });
        }
        if (list.Count == 0)
        {
            foreach (var r in Wmi.Query("SELECT Model, Size, InterfaceType, Status, Index FROM Win32_DiskDrive"))
                list.Add(new PhysicalDiskInfo
                {
                    DeviceId = r.Str("Index") ?? NA.Text,
                    Model = NA.Or(r.Str("Model")),
                    SizeBytes = r.Long("Size") ?? 0,
                    BusType = NA.Or(r.Str("InterfaceType")),
                    HealthStatus = r.Str("Status") == "OK" ? "Íntegro" : NA.Or(r.Str("Status")),
                });
        }
        // Contadores de confiabilidade (temperatura, desgaste, horas). Normalmente exigem administrador.
        ApplyReliability(list, ReadReliabilityCounters());
        return list;
    }

    public sealed record Reliability(string DeviceId, int? Temperature, int? Wear, long? PowerOnHours, long? ReadErrors, long? WriteErrors);

    public static List<Reliability> ReadReliabilityCounters()
    {
        var list = new List<Reliability>();
        foreach (var r in Wmi.Query("SELECT DeviceId, Temperature, Wear, PowerOnHours, ReadErrorsTotal, WriteErrorsTotal FROM MSFT_StorageReliabilityCounter", @"root\Microsoft\Windows\Storage"))
        {
            list.Add(new Reliability(r.Str("DeviceId") ?? "", r.Int("Temperature") is > 0 and < 150 ? r.Int("Temperature") : null, r.Int("Wear"),
                r.Long("PowerOnHours") is > 0 ? r.Long("PowerOnHours") : null, r.Long("ReadErrorsTotal"), r.Long("WriteErrorsTotal")));
        }
        return list;
    }

    public static void ApplyReliability(List<PhysicalDiskInfo> disks, IEnumerable<Reliability> rel)
    {
        foreach (var x in rel)
        {
            var d = disks.FirstOrDefault(d => d.DeviceId == x.DeviceId);
            if (d == null) continue;
            d.TemperatureC = x.Temperature; d.WearPercent = x.Wear; d.PowerOnHours = x.PowerOnHours; d.ReadErrorsTotal = x.ReadErrors; d.WriteErrorsTotal = x.WriteErrors;
        }
    }

    /// <summary>Estado do TRIM via fsutil (consulta somente leitura).</summary>
    public static async Task<string> TrimStatusAsync()
    {
        var r = await Core.ProcessRunner.RunAsync(Core.ProcessRunner.SystemExe("fsutil.exe"), new[] { "behavior", "query", "DisableDeleteNotify" }, TimeSpan.FromSeconds(10));
        if (r.ExitCode != 0 && string.IsNullOrWhiteSpace(r.Output)) return NA.Text;
        var lines = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var ntfs = lines.FirstOrDefault(l => l.StartsWith("NTFS", StringComparison.OrdinalIgnoreCase));
        if (ntfs == null) return r.Output.Trim();
        return ntfs.Contains("= 0") ? "TRIM ativado (NTFS)" : ntfs.Contains("= 1") ? "TRIM desativado (NTFS)" : ntfs;
    }
}

public static class BatteryCollector
{
    public static BatteryInfo Collect()
    {
        var b = new BatteryInfo();
        var rows = Wmi.Query("SELECT Name, EstimatedChargeRemaining, BatteryStatus, EstimatedRunTime FROM Win32_Battery");
        if (rows.Count == 0) return b;
        var r = rows[0];
        b.Present = true;
        b.Name = NA.Or(r.Str("Name"));
        b.ChargePercent = r.Int("EstimatedChargeRemaining");
        var st = r.Int("BatteryStatus");
        b.Status = st switch
        {
            1 => "Descarregando", 2 => "Conectado à energia", 3 => "Totalmente carregada", 4 => "Baixa", 5 => "Crítica", 6 => "Carregando",
            7 => "Carregando (alta)", 8 => "Carregando (baixa)", 9 => "Carregando (crítica)", 10 => "Indefinido", 11 => "Parcialmente carregada", _ => NA.Text
        };
        b.OnAc = st is 2 or 3 or 6 or 7 or 8 or 9 or 11 ? true : st == 1 ? false : null;
        var rt = r.Int("EstimatedRunTime");
        b.EstimatedRuntimeMin = rt is > 0 and < 71582788 ? rt : null; // 71582788 = "conectado à energia"

        b.DesignCapacityMwh = Wmi.First("SELECT DesignedCapacity FROM BatteryStaticData", @"root\wmi")?.Long("DesignedCapacity") is > 0 and var dc ? dc : null;
        b.FullChargeCapacityMwh = Wmi.First("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", @"root\wmi")?.Long("FullChargedCapacity") is > 0 and var fc ? fc : null;
        b.CycleCount = Wmi.First("SELECT CycleCount FROM BatteryCycleCount", @"root\wmi")?.Int("CycleCount") is > 0 and var cc ? cc : null;
        var bs = Wmi.First("SELECT ChargeRate, DischargeRate FROM BatteryStatus", @"root\wmi");
        if (bs != null)
        {
            b.ChargeRateMw = bs.Long("ChargeRate") is > 0 and var c ? c : null;
            b.DischargeRateMw = bs.Long("DischargeRate") is > 0 and var d ? d : null;
        }
        return b;
    }
}

public static class DeviceCollector
{
    public static string ErrorCodeText(int code) => code switch
    {
        0 => "Funcionando corretamente",
        1 => "Dispositivo não configurado corretamente (código 1)",
        3 => "Driver corrompido ou memória insuficiente (código 3)",
        10 => "O dispositivo não pode ser iniciado (código 10)",
        12 => "Recursos insuficientes / conflito (código 12)",
        14 => "Requer reinicialização (código 14)",
        18 => "Reinstale os drivers (código 18)",
        19 => "Informação de configuração do Registro corrompida (código 19)",
        21 => "O Windows está removendo o dispositivo (código 21)",
        22 => "Dispositivo desabilitado (código 22)",
        24 => "Dispositivo ausente ou não funcionando (código 24)",
        28 => "Driver não instalado (código 28)",
        29 => "Desabilitado pelo firmware (código 29)",
        31 => "O Windows não consegue carregar os drivers (código 31)",
        32 => "Serviço do driver desabilitado (código 32)",
        37 => "Falha ao inicializar o driver (código 37)",
        39 => "Driver corrompido ou ausente (código 39)",
        43 => "O dispositivo reportou problemas e foi parado (código 43)",
        45 => "Dispositivo não conectado no momento (código 45)",
        48 => "Driver bloqueado por problemas conhecidos (código 48)",
        52 => "Assinatura digital do driver não verificada (código 52)",
        _ => $"Erro do Gerenciador de Dispositivos (código {code})"
    };

    public static List<DeviceInfo> DevicesWithErrors()
    {
        return Wmi.Query("SELECT Name, PNPClass, Manufacturer, Status, ConfigManagerErrorCode, PNPDeviceID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
            .Select(Map)
            .Where(d => d.ErrorCode != 45 && d.ErrorCode != 22) // 45 = desconectado; 22 = desabilitado pelo usuário
            .ToList();
    }

    public static List<DeviceInfo> ByClass(params string[] classes)
    {
        var where = string.Join(" OR ", classes.Select(c => $"PNPClass = '{c.Replace("'", "")}'"));
        return Wmi.Query($"SELECT Name, PNPClass, Manufacturer, Status, ConfigManagerErrorCode, PNPDeviceID FROM Win32_PnPEntity WHERE {where}").Select(Map).OrderBy(d => d.Class).ThenBy(d => d.Name).ToList();
    }

    public static List<DeviceInfo> UsbDevices() =>
        Wmi.Query("SELECT Name, PNPClass, Manufacturer, Status, ConfigManagerErrorCode, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB%'").Select(Map).OrderBy(d => d.Name).ToList();

    public static List<DeviceInfo> Printers() =>
        Wmi.Query("SELECT Name, DriverName, PrinterStatus, WorkOffline, Default FROM Win32_Printer").Select(r => new DeviceInfo
        {
            Name = NA.Or(r.Str("Name")),
            Class = "Impressora",
            Manufacturer = NA.Or(r.Str("DriverName")),
            Status = r.Bool("WorkOffline") == true ? "Offline" : r.Int("PrinterStatus") switch { 3 => "Ociosa", 4 => "Imprimindo", 5 => "Aquecendo", 7 => "Offline", 1 or 2 => "Desconhecido", _ => NA.Text },
        }).ToList();

    private static DeviceInfo Map(Wmi.Row r)
    {
        var code = r.Int("ConfigManagerErrorCode") ?? 0;
        return new DeviceInfo
        {
            Name = NA.Or(r.Str("Name")),
            Class = NA.Or(r.Str("PNPClass")),
            Manufacturer = NA.Or(r.Str("Manufacturer")),
            Status = NA.Or(r.Str("Status")),
            ErrorCode = code,
            ErrorText = ErrorCodeText(code),
            DeviceId = NA.Or(r.Str("PNPDeviceID")),
        };
    }

    public static List<DriverInfo> Drivers()
    {
        var errors = Wmi.Query("SELECT PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
            .ToDictionary(r => r.Str("PNPDeviceID") ?? Guid.NewGuid().ToString(), r => r.Int("ConfigManagerErrorCode") ?? 0, StringComparer.OrdinalIgnoreCase);
        var list = Wmi.Query("SELECT DeviceName, DeviceClass, Manufacturer, DriverVersion, DriverDate, IsSigned, Signer, InfName, HardWareID, DeviceID FROM Win32_PnPSignedDriver", timeoutSeconds: 60)
            .Where(r => !string.IsNullOrWhiteSpace(r.Str("DeviceName")))
            .Select(r =>
            {
                var id = r.Str("DeviceID") ?? "";
                var code = errors.TryGetValue(id, out var c) ? c : 0;
                return new DriverInfo
                {
                    DeviceName = NA.Or(r.Str("DeviceName")),
                    DeviceClass = NA.Or(r.Str("DeviceClass")),
                    Manufacturer = NA.Or(r.Str("Manufacturer")),
                    Version = NA.Or(r.Str("DriverVersion")),
                    Date = Wmi.ParseCimDate(r.Str("DriverDate"))?.ToString("dd/MM/yyyy") ?? NA.Text,
                    IsSigned = r.Bool("IsSigned"),
                    Signer = NA.Or(r.Str("Signer")),
                    InfName = NA.Or(r.Str("InfName")),
                    HardwareId = NA.Or(r.Str("HardWareID")),
                    ErrorCode = code,
                    Status = code == 0 ? "OK" : ErrorCodeText(code),
                };
            }).OrderByDescending(d => d.ErrorCode != 0).ThenBy(d => d.DeviceClass).ThenBy(d => d.DeviceName).ToList();
        // Dispositivos com erro sem driver assinado listado (ex.: código 28 — driver ausente)
        foreach (var d in DevicesWithErrors().Where(d => !list.Any(x => x.HardwareId == d.DeviceId)))
            if (d.ErrorCode == 28)
                list.Insert(0, new DriverInfo { DeviceName = d.Name, DeviceClass = d.Class, Manufacturer = d.Manufacturer, ErrorCode = 28, Status = d.ErrorText, HardwareId = d.DeviceId });
        return list;
    }
}

public static class PageFileCollector
{
    public sealed record PageFile(string Name, long AllocatedMb, long CurrentUsageMb, long PeakUsageMb);

    public static List<PageFile> Collect() =>
        Wmi.Query("SELECT Name, AllocatedBaseSize, CurrentUsage, PeakUsage FROM Win32_PageFileUsage")
            .Select(r => new PageFile(r.Str("Name") ?? "", r.Long("AllocatedBaseSize") ?? 0, r.Long("CurrentUsage") ?? 0, r.Long("PeakUsage") ?? 0)).ToList();

    public static bool? AutomaticManaged() => Wmi.First("SELECT AutomaticManagedPagefile FROM Win32_ComputerSystem")?.Bool("AutomaticManagedPagefile");
}

public static class RegistryUtil
{
    public static string? ReadString(RegistryKey root, string path, string name)
    {
        try { using var k = root.OpenSubKey(path); return k?.GetValue(name)?.ToString(); } catch { return null; }
    }

    public static int? ReadInt(RegistryKey root, string path, string name)
    {
        try { using var k = root.OpenSubKey(path); return k?.GetValue(name) is int i ? i : null; } catch { return null; }
    }

    public static bool PendingReboot(out List<string> reasons)
    {
        reasons = new List<string>();
        if (Exists(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")) reasons.Add("Manutenção de componentes do Windows (CBS) aguardando reinicialização");
        if (Exists(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")) reasons.Add("Windows Update aguardando reinicialização");
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            if (k?.GetValue("PendingFileRenameOperations") is string[] { Length: > 0 }) reasons.Add("Operações de arquivo pendentes para a próxima inicialização");
        }
        catch { }
        return reasons.Count > 0;
    }

    private static bool Exists(RegistryKey root, string path) { try { using var k = root.OpenSubKey(path); return k != null; } catch { return false; } }

    public static DateTime? LastHotfixDate()
    {
        DateTime? best = null;
        foreach (var r in Wmi.Query("SELECT InstalledOn FROM Win32_QuickFixEngineering"))
        {
            var s = r.Str("InstalledOn");
            if (string.IsNullOrWhiteSpace(s)) continue;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) || DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.None, out d))
                if (best == null || d > best) best = d;
        }
        return best;
    }
}
