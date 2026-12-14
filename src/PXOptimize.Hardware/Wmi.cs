using System.Globalization;
using System.Management;

namespace PXOptimize.Hardware;

/// <summary>Consultas WMI/CIM com tempo limite e tolerância a falhas (namespaces ausentes ou acesso negado).</summary>
public static class Wmi
{
    public sealed class Row
    {
        private readonly Dictionary<string, object?> _v;
        public Row(Dictionary<string, object?> v) => _v = v;
        public object? this[string key] => _v.TryGetValue(key, out var o) ? o : null;
        public string? Str(string key) { var o = this[key]; return o switch { null => null, string[] a => string.Join(", ", a), _ => o.ToString()?.Trim() }; }
        public long? Long(string key) { var o = this[key]; if (o == null) return null; try { return Convert.ToInt64(o, CultureInfo.InvariantCulture); } catch { return null; } }
        public int? Int(string key) { var l = Long(key); return l.HasValue ? (int)Math.Min(int.MaxValue, l.Value) : null; }
        public bool? Bool(string key) { var o = this[key]; if (o is bool b) return b; return null; }
        public ushort[]? UShorts(string key) => this[key] as ushort[];
    }

    public static List<Row> Query(string wql, string scope = @"root\cimv2", int timeoutSeconds = 15)
    {
        var list = new List<Row>();
        try
        {
            var ms = new ManagementScope(scope);
            ms.Options.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
            ms.Connect();
            using var searcher = new ManagementObjectSearcher(ms, new ObjectQuery(wql), new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(timeoutSeconds), ReturnImmediately = true, Rewindable = false });
            using var results = searcher.Get();
            foreach (ManagementBaseObject mo in results)
            {
                using (mo)
                {
                    var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in mo.Properties) d[p.Name] = p.Value;
                    list.Add(new Row(d));
                }
            }
        }
        catch (ManagementException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        return list;
    }

    public static Row? First(string wql, string scope = @"root\cimv2") => Query(wql, scope).FirstOrDefault();

    public static DateTime? ParseCimDate(string? cim)
    {
        if (string.IsNullOrWhiteSpace(cim)) return null;
        try { return ManagementDateTimeConverter.ToDateTime(cim); } catch { }
        if (DateTime.TryParseExact(cim, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        return null;
    }

    public static string DecodeUShortString(ushort[]? arr)
    {
        if (arr == null) return "";
        var chars = arr.TakeWhile(c => c != 0).Select(c => (char)c).ToArray();
        return new string(chars).Trim();
    }
}
