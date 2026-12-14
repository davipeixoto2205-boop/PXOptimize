using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PXOptimize.Core;
using PXOptimize.Domain;

namespace PXOptimize.Monitoring;

/// <summary>
/// Enumeração de processos via NtQuerySystemInformation(SystemProcessInformation): uma única chamada fornece
/// PID, processo pai, tempos de CPU, memória e E/S de todos os processos, sem abrir cada processo.
/// </summary>
public sealed class ProcessMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_PROCESS_INFORMATION
    {
        public uint NextEntryOffset;
        public uint NumberOfThreads;
        public long WorkingSetPrivateSize;
        public uint HardFaultCount;
        public uint NumberOfThreadsHighWatermark;
        public ulong CycleTime;
        public long CreateTime;
        public long UserTime;
        public long KernelTime;
        public UNICODE_STRING ImageName;
        public int BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
        public uint HandleCount;
        public uint SessionId;
        public UIntPtr UniqueProcessKey;
        public UIntPtr PeakVirtualSize;
        public UIntPtr VirtualSize;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivatePageCount;
        public long ReadOperationCount;
        public long WriteOperationCount;
        public long OtherOperationCount;
        public long ReadTransferCount;
        public long WriteTransferCount;
        public long OtherTransferCount;
    }

    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

    private const int SystemProcessInformation = 5;
    private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private readonly Dictionary<(int, long), (long cpu, long io, DateTime t)> _prev = new();
    private readonly Dictionary<(int, long), string> _pathCache = new();
    private readonly Dictionary<string, (string company, string desc)> _versionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _cpuCount = Environment.ProcessorCount;
    private int _bufferSize = 1 << 20;

    public List<ProcessEntry> Snapshot(bool resolveDetails = true)
    {
        var list = new List<ProcessEntry>();
        var now = DateTime.UtcNow;
        IntPtr buf = IntPtr.Zero;
        try
        {
            int status;
            while (true)
            {
                buf = Marshal.AllocHGlobal(_bufferSize);
                status = NtQuerySystemInformation(SystemProcessInformation, buf, _bufferSize, out var needed);
                if (status != STATUS_INFO_LENGTH_MISMATCH) break;
                Marshal.FreeHGlobal(buf); buf = IntPtr.Zero;
                _bufferSize = Math.Max(_bufferSize * 2, needed + 65536);
            }
            if (status != 0) return list;

            var seen = new HashSet<(int, long)>();
            var offset = 0;
            while (true)
            {
                var ptr = buf + offset;
                var spi = Marshal.PtrToStructure<SYSTEM_PROCESS_INFORMATION>(ptr);
                var pid = (int)spi.UniqueProcessId;
                var name = pid == 0 ? "Processo Ocioso do Sistema" : spi.ImageName.Buffer != IntPtr.Zero ? Marshal.PtrToStringUni(spi.ImageName.Buffer, spi.ImageName.Length / 2) : "System";
                var key = (pid, spi.CreateTime);
                seen.Add(key);
                var cpuTime = spi.UserTime + spi.KernelTime;
                var io = spi.ReadTransferCount + spi.WriteTransferCount;
                var e = new ProcessEntry
                {
                    Pid = pid,
                    ParentPid = (int)spi.InheritedFromUniqueProcessId,
                    Name = name,
                    WorkingSetBytes = (long)(ulong)spi.WorkingSetSize,
                    PrivateBytes = (long)(ulong)spi.PrivatePageCount,
                    Threads = (int)spi.NumberOfThreads,
                    Handles = (int)spi.HandleCount,
                    SessionId = (int)spi.SessionId,
                    BasePriority = spi.BasePriority,
                    StartTime = spi.CreateTime > 0 ? DateTime.FromFileTime(spi.CreateTime) : null,
                    IsCritical = ProcessGuard.IsCritical(name, pid),
                };
                if (_prev.TryGetValue(key, out var p))
                {
                    var dt = (now - p.t).TotalSeconds;
                    if (dt > 0)
                    {
                        e.CpuPercent = pid == 0 ? 0 : Math.Clamp((cpuTime - p.cpu) / 1e7 / dt / _cpuCount * 100.0, 0, 100);
                        e.IoBps = Math.Max(0, (io - p.io) / dt);
                    }
                }
                _prev[key] = (cpuTime, io, now);
                if (resolveDetails && pid > 4) ResolveDetails(e, key);
                list.Add(e);
                if (spi.NextEntryOffset == 0) break;
                offset += (int)spi.NextEntryOffset;
            }
            foreach (var k in _prev.Keys.Where(k => !seen.Contains(k)).ToList()) { _prev.Remove(k); _pathCache.Remove(k); }
        }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        return list;
    }

    private void ResolveDetails(ProcessEntry e, (int, long) key)
    {
        if (!_pathCache.TryGetValue(key, out var path))
        {
            path = GetPath(e.Pid) ?? "";
            _pathCache[key] = path;
        }
        e.Path = path;
        if (path.Length == 0) return;
        if (!_versionCache.TryGetValue(path, out var v))
        {
            try { var fvi = FileVersionInfo.GetVersionInfo(path); v = (fvi.CompanyName ?? "", fvi.FileDescription ?? ""); }
            catch { v = ("", ""); }
            _versionCache[path] = v;
        }
        e.Company = v.company;
        e.Description = v.desc;
    }

    public static string? GetPath(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Encerra um processo após verificar que é o mesmo (PID + hora de início) e que não é crítico.</summary>
    public static (bool ok, string message) Kill(ProcessEntry e)
    {
        if (ProcessGuard.IsCritical(e.Name, e.Pid)) return (false, ProcessGuard.Reason(e.Name));
        try
        {
            using var p = Process.GetProcessById(e.Pid);
            if (e.StartTime.HasValue)
            {
                try { if (Math.Abs((p.StartTime - e.StartTime.Value).TotalSeconds) > 2) return (false, "O processo mudou desde a última atualização (PID reutilizado). Atualize a lista."); } catch { }
            }
            p.Kill(entireProcessTree: false);
            return (true, $"Processo {e.Name} (PID {e.Pid}) encerrado.");
        }
        catch (ArgumentException) { return (false, "O processo já foi encerrado."); }
        catch (System.ComponentModel.Win32Exception ex) { return (false, $"Acesso negado: {ex.Message}. Processos de outros usuários ou do sistema exigem privilégios."); }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static (bool ok, string message) SetPriority(ProcessEntry e, ProcessPriorityClass priority)
    {
        if (priority == ProcessPriorityClass.RealTime) return (false, "Prioridade Tempo real não é permitida: pode congelar o sistema.");
        if (ProcessGuard.IsCritical(e.Name, e.Pid)) return (false, ProcessGuard.Reason(e.Name));
        try
        {
            using var p = Process.GetProcessById(e.Pid);
            var old = p.PriorityClass;
            p.PriorityClass = priority;
            return (true, $"Prioridade de {e.Name} alterada de {old} para {priority}. A alteração vale até o processo ser encerrado.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }
}
