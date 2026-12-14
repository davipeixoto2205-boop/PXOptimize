using System.Runtime.InteropServices;

namespace PXOptimize.Monitoring;

/// <summary>Wrapper mínimo da Performance Data Helper (PDH) com nomes de contadores em inglês (independentes de idioma).</summary>
public sealed class PdhQuery : IDisposable
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_NOCAP100 = 0x00008000;
    private const uint PDH_MORE_DATA = 0x800007D2;

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public IntPtr szName;
        public PDH_FMT_COUNTERVALUE FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);

    private IntPtr _query;
    private readonly Dictionary<string, IntPtr> _counters = new();

    public PdhQuery()
    {
        if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) _query = IntPtr.Zero;
    }

    /// <summary>Adiciona um contador. Retorna false se o contador não existir neste sistema.</summary>
    public bool Add(string key, string englishPath)
    {
        if (_query == IntPtr.Zero) return false;
        if (PdhAddEnglishCounter(_query, englishPath, IntPtr.Zero, out var c) != 0) return false;
        _counters[key] = c;
        return true;
    }

    public bool Has(string key) => _counters.ContainsKey(key);

    public void Collect() { if (_query != IntPtr.Zero) PdhCollectQueryData(_query); }

    public double? Value(string key, bool noCap = false)
    {
        if (!_counters.TryGetValue(key, out var c)) return null;
        var fmt = PDH_FMT_DOUBLE | (noCap ? PDH_FMT_NOCAP100 : 0);
        if (PdhGetFormattedCounterValue(c, fmt, out _, out var v) != 0 || v.CStatus > 1) return null;
        return v.DoubleValue;
    }

    /// <summary>Valores de contador com curinga, por instância.</summary>
    public List<(string Instance, double Value)> Array(string key, bool noCap = true)
    {
        var list = new List<(string, double)>();
        if (!_counters.TryGetValue(key, out var c)) return list;
        var fmt = PDH_FMT_DOUBLE | (noCap ? PDH_FMT_NOCAP100 : 0);
        uint size = 0;
        var status = PdhGetFormattedCounterArray(c, fmt, ref size, out var count, IntPtr.Zero);
        if (status != PDH_MORE_DATA || size == 0) return list;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(c, fmt, ref size, out count, buf) != 0) return list;
            var itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + i * itemSize);
                if (item.FmtValue.CStatus > 1) continue;
                list.Add((Marshal.PtrToStringUni(item.szName) ?? "", item.FmtValue.DoubleValue));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
    }
}

internal static class MemNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX { public uint dwLength; public uint dwMemoryLoad; public ulong ullTotalPhys; public ulong ullAvailPhys; public ulong ullTotalPageFile; public ulong ullAvailPageFile; public ulong ullTotalVirtual; public ulong ullAvailVirtual; public ulong ullAvailExtendedVirtual; }

    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    [StructLayout(LayoutKind.Sequential)]
    public struct PERFORMANCE_INFORMATION
    {
        public uint cb; public UIntPtr CommitTotal; public UIntPtr CommitLimit; public UIntPtr CommitPeak; public UIntPtr PhysicalTotal; public UIntPtr PhysicalAvailable;
        public UIntPtr SystemCache; public UIntPtr KernelTotal; public UIntPtr KernelPaged; public UIntPtr KernelNonpaged; public UIntPtr PageSize;
        public uint HandleCount; public uint ProcessCount; public uint ThreadCount;
    }

    [DllImport("psapi.dll", SetLastError = true)] public static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION info, uint size);

    public static MEMORYSTATUSEX Status()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref m);
        return m;
    }

    public static PERFORMANCE_INFORMATION Perf()
    {
        GetPerformanceInfo(out var p, (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>());
        return p;
    }
}
