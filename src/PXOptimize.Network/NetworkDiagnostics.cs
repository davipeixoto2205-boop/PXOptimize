using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PXOptimize.Core;

namespace PXOptimize.Network;

public sealed class PingStats
{
    public string Target { get; init; } = "";
    public int Sent { get; set; }
    public int Received { get; set; }
    public double LossPercent => Sent == 0 ? 0 : (Sent - Received) * 100.0 / Sent;
    public double? Min { get; set; }
    public double? Max { get; set; }
    public double? Avg { get; set; }
    public double? Jitter { get; set; }
    public string Summary => Received == 0 ? $"{Target}: sem resposta ({Sent} tentativas)"
        : $"{Target}: média {Avg:0.#} ms, mín {Min:0} ms, máx {Max:0} ms, jitter {Jitter:0.#} ms, perda {LossPercent:0.#}%";
}

public sealed class ConnectionEntry
{
    public string Protocol { get; init; } = "TCP";
    public string Local { get; init; } = "";
    public int LocalPort { get; init; }
    public string Remote { get; init; } = "";
    public int RemotePort { get; init; }
    public string State { get; init; } = "";
    public int Pid { get; init; }
    public string ProcessName { get; set; } = "";
}

/// <summary>Diagnóstico de rede com ferramentas e APIs oficiais. Nada é alterado sem ação explícita do usuário.</summary>
public static class NetworkDiagnostics
{
    public static async Task<PingStats> PingAsync(string target, int count, int timeoutMs = 2000, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var st = new PingStats { Target = target };
        var times = new List<double>();
        using var ping = new Ping();
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            st.Sent++;
            try
            {
                var r = await ping.SendPingAsync(target, timeoutMs);
                if (r.Status == IPStatus.Success) { st.Received++; times.Add(r.RoundtripTime); }
            }
            catch { }
            progress?.Report($"{target}: {i + 1}/{count}");
            await Task.Delay(200, ct);
        }
        if (times.Count > 0)
        {
            st.Min = times.Min(); st.Max = times.Max(); st.Avg = times.Average();
            st.Jitter = times.Count > 1 ? times.Zip(times.Skip(1), (a, b) => Math.Abs(b - a)).Average() : 0;
        }
        return st;
    }

    public static string? DefaultGateway() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses)
            .Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))?.ToString();

    public static async Task<(bool ok, double ms, string detail)> DnsTestAsync(string host, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host, ct);
            sw.Stop();
            return (addrs.Length > 0, sw.Elapsed.TotalMilliseconds, string.Join(", ", addrs.Take(4).Select(a => a.ToString())));
        }
        catch (Exception ex) { return (false, sw.Elapsed.TotalMilliseconds, ex.Message); }
    }

    public static async Task<(bool ok, string output)> FlushDnsAsync()
    {
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemExe("ipconfig.exe"), new[] { "/flushdns" }, TimeSpan.FromSeconds(20));
        return (r.ExitCode == 0, (r.Output + r.Error).Trim());
    }

    /// <summary>Intensidade do sinal Wi-Fi a partir de "netsh wlan show interfaces" (independe do idioma: procura o valor em %).</summary>
    public static async Task<(string ssid, int? signal, string raw)> WifiAsync()
    {
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemExe("netsh.exe"), new[] { "wlan", "show", "interfaces" }, TimeSpan.FromSeconds(10));
        int? signal = null; var ssid = "";
        foreach (var line in r.Output.Split('\n'))
        {
            var t = line.Trim();
            var m = Regex.Match(t, @"^(Sinal|Signal)\s*:\s*(\d+)\s*%");
            if (m.Success) signal = int.Parse(m.Groups[2].Value);
            var s = Regex.Match(t, @"^SSID\s*:\s*(.+)$");
            if (s.Success && ssid.Length == 0) ssid = s.Groups[1].Value.Trim();
        }
        return (ssid, signal, r.Output);
    }

    /// <summary>
    /// Teste de velocidade: baixa e envia dados de teste do serviço público speed.cloudflare.com.
    /// Só deve ser chamado com consentimento explícito (consome dados e envia requisições a terceiros).
    /// </summary>
    public static async Task<(double downMbps, double upMbps, string detail)> SpeedTestAsync(IProgress<string>? progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PXOptimize/0.1");
        progress?.Report("Medindo download (25 MB)…");
        var sw = Stopwatch.StartNew();
        long total = 0;
        using (var resp = await http.GetAsync("https://speed.cloudflare.com/__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var s = await resp.Content.ReadAsStreamAsync(ct);
            var buf = new byte[81920];
            int n;
            while ((n = await s.ReadAsync(buf, ct)) > 0) total += n;
        }
        sw.Stop();
        var down = total * 8 / sw.Elapsed.TotalSeconds / 1e6;
        progress?.Report("Medindo upload (10 MB)…");
        var payload = new byte[10_000_000];
        sw.Restart();
        using (var content = new ByteArrayContent(payload))
        {
            var resp = await http.PostAsync("https://speed.cloudflare.com/__up", content, ct);
            resp.EnsureSuccessStatusCode();
        }
        sw.Stop();
        var up = payload.Length * 8 / sw.Elapsed.TotalSeconds / 1e6;
        return (down, up, $"Download: {Fmt.Bytes(total)} em {sw.Elapsed.TotalSeconds:0.0} s. Servidor: speed.cloudflare.com. Resultado de uma única medição; varia com horário, Wi-Fi e uso da rede.");
    }

    // ---- Conexões TCP/UDP com PID (GetExtendedTcpTable / GetExtendedUdpTable) ----
    [DllImport("iphlpapi.dll", SetLastError = true)] private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll", SetLastError = true)] private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);
    private const int AF_INET = 2;

    public static List<ConnectionEntry> Connections()
    {
        var list = new List<ConnectionEntry>();
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, true, AF_INET, 5, 0);
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, true, AF_INET, 5, 0) == 0)
            {
                var count = Marshal.ReadInt32(buf);
                var row = buf + 4;
                for (var i = 0; i < count; i++)
                {
                    var state = Marshal.ReadInt32(row);
                    var la = (uint)Marshal.ReadInt32(row + 4);
                    var lp = Marshal.ReadInt32(row + 8);
                    var ra = (uint)Marshal.ReadInt32(row + 12);
                    var rp = Marshal.ReadInt32(row + 16);
                    var pid = Marshal.ReadInt32(row + 20);
                    list.Add(new ConnectionEntry { Protocol = "TCP", Local = new IPAddress(la).ToString(), LocalPort = Port(lp), Remote = new IPAddress(ra).ToString(), RemotePort = Port(rp), State = TcpState(state), Pid = pid });
                    row += 24;
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }

        size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, true, AF_INET, 1, 0);
        buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buf, ref size, true, AF_INET, 1, 0) == 0)
            {
                var count = Marshal.ReadInt32(buf);
                var row = buf + 4;
                for (var i = 0; i < count; i++)
                {
                    var la = (uint)Marshal.ReadInt32(row);
                    var lp = Marshal.ReadInt32(row + 4);
                    var pid = Marshal.ReadInt32(row + 8);
                    list.Add(new ConnectionEntry { Protocol = "UDP", Local = new IPAddress(la).ToString(), LocalPort = Port(lp), Remote = "*", State = "Escutando", Pid = pid });
                    row += 12;
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }

        var names = new Dictionary<int, string>();
        foreach (var c in list)
        {
            if (!names.TryGetValue(c.Pid, out var n))
            {
                try { using var p = Process.GetProcessById(c.Pid); n = p.ProcessName; } catch { n = c.Pid == 4 ? "System" : "?"; }
                names[c.Pid] = n;
            }
            c.ProcessName = n;
        }
        return list;
    }

    private static int Port(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    private static string TcpState(int s) => s switch
    {
        1 => "Fechado", 2 => "Escutando", 3 => "SYN enviado", 4 => "SYN recebido", 5 => "Estabelecida", 6 => "FIN_WAIT1", 7 => "FIN_WAIT2",
        8 => "CLOSE_WAIT", 9 => "Fechando", 10 => "LAST_ACK", 11 => "TIME_WAIT", 12 => "Removendo", _ => s.ToString()
    };
}
