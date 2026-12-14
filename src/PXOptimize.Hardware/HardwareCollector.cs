using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32;
using PXOptimize.Domain;

namespace PXOptimize.Hardware;

/// <summary>Coleta informações reais de hardware e sistema operacional (WMI, Registro, APIs do Windows).</summary>
public sealed class HardwareCollector
{
    private SystemSnapshot? _cache;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Retorna o snapshot em cache (informações estáticas) ou coleta um novo.</summary>
    public async Task<SystemSnapshot> GetSnapshotAsync(bool refresh = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_cache != null && !refresh)
            {
                _cache.Volumes = CollectVolumes();
                _cache.Battery = BatteryCollector.Collect();
                return _cache;
            }
            _cache = await Task.Run(Collect, ct);
            return _cache;
        }
        finally { _gate.Release(); }
    }

    public SystemSnapshot? Cached => _cache;

    public SystemSnapshot Collect()
    {
        var s = new SystemSnapshot { CollectedAt = DateTime.Now };
        void Try(string what, Action a) { try { a(); } catch (Exception ex) { s.CollectionErrors.Add($"{what}: {ex.Message}"); } }
        Try("Sistema operacional", () => s.Os = CollectOs());
        Try("Processador", () => s.Cpu = CollectCpu());
        Try("Placa de vídeo", () => s.Gpus = CollectGpus());
        Try("Memória", () => s.Memory = CollectMemory());
        Try("Placa-mãe", () => s.Board = CollectBoard());
        Try("Discos", () => s.Disks = StorageCollector.CollectPhysicalDisks());
        Try("Volumes", () => s.Volumes = CollectVolumes());
        Try("Bateria", () => s.Battery = BatteryCollector.Collect());
        Try("Rede", () => s.Adapters = CollectAdapters());
        Try("Monitores", () => s.Monitors = CollectMonitors());
        return s;
    }

    public static OsInfo CollectOs()
    {
        var o = new OsInfo { ComputerName = Environment.MachineName, Architecture = RuntimeInformation.OSArchitecture.ToString() };
        var os = Wmi.First("SELECT Caption, Version, BuildNumber, InstallDate, LastBootUpTime FROM Win32_OperatingSystem");
        if (os != null)
        {
            o.Caption = NA.Or(os.Str("Caption"));
            o.Version = NA.Or(os.Str("Version"));
            o.Build = NA.Or(os.Str("BuildNumber"));
            o.InstallDate = Wmi.ParseCimDate(os.Str("InstallDate"));
            o.LastBoot = Wmi.ParseCimDate(os.Str("LastBootUpTime"));
        }
        if (o.LastBoot == null) o.LastBoot = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
        {
            o.DisplayVersion = NA.Or(k?.GetValue("DisplayVersion") as string);
            if (k?.GetValue("UBR") is int ubr && o.Build != NA.Text) o.Build = $"{o.Build}.{ubr}";
        }
        var cs = Wmi.First("SELECT Manufacturer, Model, PCSystemType, HypervisorPresent FROM Win32_ComputerSystem");
        if (cs != null)
        {
            o.Manufacturer = NA.Or(cs.Str("Manufacturer"));
            o.Model = NA.Or(cs.Str("Model"));
            o.HypervisorPresent = cs.Bool("HypervisorPresent");
            var t = cs.Int("PCSystemType");
            o.IsLaptop = t switch { 2 => true, 1 or 3 or 4 or 5 or 6 or 7 => false, _ => null };
        }
        return o;
    }

    public static CpuInfo CollectCpu()
    {
        var c = new CpuInfo();
        var rows = Wmi.Query("SELECT Manufacturer, Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize, SocketDesignation, VirtualizationFirmwareEnabled, VMMonitorModeExtensions, Architecture FROM Win32_Processor");
        if (rows.Count > 0)
        {
            var r = rows[0];
            c.Manufacturer = NA.Or(r.Str("Manufacturer"));
            c.Name = NA.Or(r.Str("Name"));
            c.Cores = rows.Sum(x => x.Int("NumberOfCores") ?? 0) is int cores and > 0 ? cores : null;
            c.Threads = rows.Sum(x => x.Int("NumberOfLogicalProcessors") ?? 0) is int th and > 0 ? th : null;
            c.MaxClockMhz = r.Int("MaxClockSpeed");
            c.L2CacheKb = r.Int("L2CacheSize");
            c.L3CacheKb = r.Int("L3CacheSize");
            c.Socket = NA.Or(r.Str("SocketDesignation"));
            var virt = r.Bool("VirtualizationFirmwareEnabled");
            c.Virtualization = virt switch
            {
                true => "Habilitada no firmware",
                false => OsHypervisor() ? "Hypervisor do Windows ativo (o firmware reporta o recurso como em uso)" : "Desabilitada no firmware",
                _ => NA.Text
            };
            c.Architecture = r.Int("Architecture") switch { 0 => "x86", 9 => "x64", 12 => "ARM64", 5 => "ARM", _ => RuntimeInformation.ProcessArchitecture.ToString() };
        }
        using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            if (k?.GetValue("~MHz") is int mhz) c.BaseClockMhz = mhz;
        c.InstructionSets = DetectInstructionSets();
        return c;
    }

    private static bool OsHypervisor() => Wmi.First("SELECT HypervisorPresent FROM Win32_ComputerSystem")?.Bool("HypervisorPresent") == true;

    public static List<string> DetectInstructionSets()
    {
        var l = new List<string>();
        if (RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.X86)
        {
            void A(bool ok, string n) { if (ok) l.Add(n); }
            A(Sse.IsSupported, "SSE"); A(Sse2.IsSupported, "SSE2"); A(Sse3.IsSupported, "SSE3"); A(Ssse3.IsSupported, "SSSE3");
            A(Sse41.IsSupported, "SSE4.1"); A(Sse42.IsSupported, "SSE4.2"); A(Avx.IsSupported, "AVX"); A(Avx2.IsSupported, "AVX2");
            A(Fma.IsSupported, "FMA3"); A(Bmi1.IsSupported, "BMI1"); A(Bmi2.IsSupported, "BMI2"); A(Popcnt.IsSupported, "POPCNT");
            A(Lzcnt.IsSupported, "LZCNT"); A(System.Runtime.Intrinsics.X86.Aes.IsSupported, "AES-NI"); A(Pclmulqdq.IsSupported, "PCLMULQDQ");
            A(Avx512F.IsSupported, "AVX-512F"); A(Avx512BW.IsSupported, "AVX-512BW"); A(AvxVnni.IsSupported, "AVX-VNNI");
        }
        else if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            if (System.Runtime.Intrinsics.Arm.AdvSimd.IsSupported) l.Add("NEON (AdvSIMD)");
            if (System.Runtime.Intrinsics.Arm.Aes.IsSupported) l.Add("AES");
            if (System.Runtime.Intrinsics.Arm.Crc32.IsSupported) l.Add("CRC32");
            if (System.Runtime.Intrinsics.Arm.Dp.IsSupported) l.Add("DotProd");
        }
        return l;
    }

    public static List<GpuInfo> CollectGpus()
    {
        var list = new List<GpuInfo>();
        var vram = ReadVramFromRegistry();
        foreach (var r in Wmi.Query("SELECT Name, AdapterCompatibility, AdapterRAM, DriverVersion, DriverDate, VideoProcessor, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate, PNPDeviceID FROM Win32_VideoController"))
        {
            var name = NA.Or(r.Str("Name"));
            if (name.Contains("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase) && list.Count > 0) continue;
            var g = new GpuInfo
            {
                Name = name,
                Manufacturer = NA.Or(r.Str("AdapterCompatibility")),
                DriverVersion = NA.Or(r.Str("DriverVersion")),
                DriverDate = Wmi.ParseCimDate(r.Str("DriverDate"))?.ToString("dd/MM/yyyy") ?? NA.Text,
                VideoProcessor = NA.Or(r.Str("VideoProcessor")),
                PnpDeviceId = NA.Or(r.Str("PNPDeviceID")),
            };
            var h = r.Long("CurrentHorizontalResolution"); var v = r.Long("CurrentVerticalResolution"); var hz = r.Long("CurrentRefreshRate");
            if (h > 0 && v > 0) g.CurrentMode = $"{h} x {v}" + (hz > 0 ? $" @ {hz} Hz" : "");
            g.VramBytes = vram.TryGetValue(name, out var vb) ? vb : (r.Long("AdapterRAM") is long ar and > 0 ? ar : null);
            g.Kind = ClassifyGpu(g);
            list.Add(g);
        }
        return list;
    }

    private static string ClassifyGpu(GpuInfo g)
    {
        var n = g.Name.ToLowerInvariant();
        if (n.Contains("microsoft basic")) return "Adaptador genérico (sem driver do fabricante)";
        if (n.Contains("intel") && !n.Contains("arc")) return "Integrada (provável)";
        if (n.Contains("radeon") && !System.Text.RegularExpressions.Regex.IsMatch(n, @"\b(rx|pro|vii|hd \d{4})")) return "Integrada (provável)";
        if (n.Contains("nvidia") || n.Contains("geforce") || n.Contains("quadro") || n.Contains("rtx") || n.Contains(" rx ") || n.Contains("arc")) return "Dedicada (provável)";
        if (g.VramBytes is > 0 and <= 536870912) return "Integrada (provável)";
        return NA.Text;
    }

    /// <summary>Lê a VRAM de 64 bits do Registro (Win32_VideoController.AdapterRAM é limitado a 4 GB).</summary>
    private static Dictionary<string, long> ReadVramFromRegistry()
    {
        var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return d;
            foreach (var sub in cls.GetSubKeyNames().Where(n => n.All(char.IsDigit)))
            {
                try
                {
                    using var k = cls.OpenSubKey(sub);
                    var desc = k?.GetValue("DriverDesc") as string;
                    if (desc == null) continue;
                    var q = k!.GetValue("HardwareInformation.qwMemorySize");
                    long? size = q switch { long l => l, byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0), _ => null };
                    if (size == null && k.GetValue("HardwareInformation.MemorySize") is object m)
                        size = m switch { int i => (uint)i, byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0), _ => null };
                    if (size is > 0) d[desc] = size.Value;
                }
                catch { }
            }
        }
        catch { }
        return d;
    }

    public static MemoryInfo CollectMemory()
    {
        var m = new MemoryInfo { TotalBytes = Native.TotalPhysicalMemory() };
        foreach (var r in Wmi.Query("SELECT BankLabel, DeviceLocator, Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, FormFactor FROM Win32_PhysicalMemory"))
        {
            m.Modules.Add(new MemoryModule
            {
                Slot = NA.Or(r.Str("DeviceLocator")),
                Manufacturer = NA.Or(r.Str("Manufacturer")),
                PartNumber = NA.Or(r.Str("PartNumber")),
                CapacityBytes = r.Long("Capacity") ?? 0,
                SpeedMhz = r.Int("Speed") is > 0 ? r.Int("Speed") : null,
                ConfiguredSpeedMhz = r.Int("ConfiguredClockSpeed") is > 0 ? r.Int("ConfiguredClockSpeed") : null,
                MemoryType = r.Int("SMBIOSMemoryType") switch
                {
                    20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5",
                    _ => NA.Text
                },
                FormFactor = r.Int("FormFactor") switch { 8 => "DIMM", 12 => "SO-DIMM", 0 => NA.Text, _ => "Outro" },
            });
        }
        var arr = Wmi.Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray WHERE Use = 3");
        var slots = arr.Sum(a => a.Int("MemoryDevices") ?? 0);
        m.SlotsTotal = slots > 0 ? slots : null;
        return m;
    }

    public static BoardInfo CollectBoard()
    {
        var b = new BoardInfo();
        var bb = Wmi.First("SELECT Manufacturer, Product, Version FROM Win32_BaseBoard");
        if (bb != null) { b.Manufacturer = NA.Or(bb.Str("Manufacturer")); b.Product = NA.Or(bb.Str("Product")); b.Version = NA.Or(bb.Str("Version")); }
        var bios = Wmi.First("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
        if (bios != null)
        {
            b.BiosVendor = NA.Or(bios.Str("Manufacturer"));
            b.BiosVersion = NA.Or(bios.Str("SMBIOSBIOSVersion"));
            b.BiosDate = Wmi.ParseCimDate(bios.Str("ReleaseDate"))?.ToString("dd/MM/yyyy") ?? NA.Text;
        }
        b.FirmwareType = Native.FirmwareType();
        b.SecureBoot = SecurityFlags.SecureBootText();
        b.Tpm = TpmText();
        var lpc = Wmi.Query("SELECT Name FROM Win32_PnPEntity WHERE PNPClass = 'System' AND (Name LIKE '%LPC%' OR Name LIKE '%eSPI%' OR Name LIKE '%Chipset%' OR Name LIKE '%SMBus%')")
            .Select(r => r.Str("Name")).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        b.Chipset = lpc != null ? $"{lpc} (identificado por dispositivo PCI)" : NA.Text;
        return b;
    }

    public static string TpmText()
    {
        var tpm = Wmi.First("SELECT IsEnabled_InitialValue, IsActivated_InitialValue, SpecVersion, ManufacturerIdTxt FROM Win32_Tpm", @"root\cimv2\security\microsofttpm");
        if (tpm != null)
        {
            var spec = tpm.Str("SpecVersion")?.Split(',').FirstOrDefault()?.Trim();
            return $"Presente — versão {NA.Or(spec)}, {(tpm.Bool("IsEnabled_InitialValue") == true ? "habilitado" : "desabilitado")}";
        }
        // Sem privilégios o namespace do TPM é negado; o registro indica presença do serviço.
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\TPM\WMI");
        return k != null ? "Presença provável (detalhes exigem administrador)" : NA.Text;
    }

    public static List<VolumeInfo> CollectVolumes()
    {
        var sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var list = new List<VolumeInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is DriveType.CDRom or DriveType.NoRootDirectory or DriveType.Unknown) continue;
                list.Add(new VolumeInfo
                {
                    Letter = d.Name.TrimEnd('\\'),
                    Label = d.VolumeLabel,
                    FileSystem = d.DriveFormat,
                    DriveType = d.DriveType switch { DriveType.Fixed => "Local", DriveType.Removable => "Removível", DriveType.Network => "Rede", DriveType.Ram => "RAM", _ => d.DriveType.ToString() },
                    TotalBytes = d.TotalSize,
                    FreeBytes = d.AvailableFreeSpace,
                    IsSystem = d.Name.Equals(sysDrive, StringComparison.OrdinalIgnoreCase),
                });
            }
            catch { }
        }
        return list;
    }

    public static List<NetAdapterInfo> CollectAdapters()
    {
        var list = new List<NetAdapterInfo>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = n.GetIPProperties();
            var a = new NetAdapterInfo
            {
                Name = n.Name,
                Description = n.Description,
                Type = n.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "Ethernet",
                    NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                    NetworkInterfaceType.Ppp => "PPP",
                    _ => n.NetworkInterfaceType.ToString()
                },
                Status = n.OperationalStatus == OperationalStatus.Up ? "Conectado" : n.OperationalStatus == OperationalStatus.Down ? "Desconectado" : n.OperationalStatus.ToString(),
                SpeedMbps = n.Speed > 0 ? n.Speed / 1_000_000 : 0,
                Mac = string.Join(":", n.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2"))),
            };
            if (string.IsNullOrEmpty(a.Mac)) a.Mac = NA.Text;
            foreach (var u in props.UnicastAddresses)
            {
                if (u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) a.IPv4.Add($"{u.Address}/{u.PrefixLength}");
                else if (u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) a.IPv6.Add(u.Address.ToString());
            }
            a.Gateways = props.GatewayAddresses.Select(g => g.Address.ToString()).Where(s => s != "0.0.0.0").ToList();
            a.Dns = props.DnsAddresses.Select(d => d.ToString()).ToList();
            try { a.Dhcp = props.GetIPv4Properties()?.IsDhcpEnabled; } catch { }
            list.Add(a);
        }
        return list.OrderByDescending(a => a.Status == "Conectado").ThenBy(a => a.Name).ToList();
    }

    public static List<MonitorInfo> CollectMonitors()
    {
        var list = new List<MonitorInfo>();
        foreach (var r in Wmi.Query("SELECT UserFriendlyName, ManufacturerName, ProductCodeID, YearOfManufacture FROM WmiMonitorID", @"root\wmi"))
        {
            list.Add(new MonitorInfo
            {
                Name = NA.Or(Wmi.DecodeUShortString(r.UShorts("UserFriendlyName"))),
                Manufacturer = NA.Or(Wmi.DecodeUShortString(r.UShorts("ManufacturerName"))),
                ProductCode = NA.Or(Wmi.DecodeUShortString(r.UShorts("ProductCodeID"))),
                Year = r.Int("YearOfManufacture") is > 0 and var y ? y.ToString()! : NA.Text,
            });
        }
        if (list.Count == 0)
            foreach (var r in Wmi.Query("SELECT Name, MonitorManufacturer FROM Win32_DesktopMonitor"))
                list.Add(new MonitorInfo { Name = NA.Or(r.Str("Name")), Manufacturer = NA.Or(r.Str("MonitorManufacturer")) });
        return list;
    }
}

public static class SecurityFlags
{
    public static bool? SecureBootEnabled()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (k?.GetValue("UEFISecureBootEnabled") is int v) return v == 1;
        }
        catch { }
        return null;
    }

    public static string SecureBootText() => SecureBootEnabled() switch { true => "Ativado", false => "Desativado", _ => Native.FirmwareType() == "Legacy (BIOS)" ? "Não suportado (modo Legacy)" : NA.Text };

    public static bool? UacEnabled()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
            if (k?.GetValue("EnableLUA") is int v) return v == 1;
        }
        catch { }
        return null;
    }
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX { public uint dwLength; public uint dwMemoryLoad; public ulong ullTotalPhys; public ulong ullAvailPhys; public ulong ullTotalPageFile; public ulong ullAvailPageFile; public ulong ullTotalVirtual; public ulong ullAvailVirtual; public ulong ullAvailExtendedVirtual; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFirmwareType(out int type);

    public static long TotalPhysicalMemory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) ? (long)m.ullTotalPhys : 0;
    }

    public static string FirmwareType()
    {
        try { if (GetFirmwareType(out var t)) return t switch { 1 => "Legacy (BIOS)", 2 => "UEFI", _ => NA.Text }; } catch { }
        return NA.Text;
    }
}
