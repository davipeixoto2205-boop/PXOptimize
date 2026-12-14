using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace PXOptimize.Core;

/// <summary>Identificador anônimo do computador, usado em atendimentos e relatórios para diferenciar máquinas.</summary>
public static class MachineIdentity
{
    /// <summary>Hash SHA-256 do MachineGuid do Windows (o GUID original nunca é exibido nem gravado).</summary>
    public static string Id()
    {
        string raw;
        try { raw = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", null) as string ?? Environment.MachineName; }
        catch { raw = Environment.MachineName; }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("PXOptimize|" + raw)))[..20];
        return string.Join("-", Enumerable.Range(0, 5).Select(i => hash.Substring(i * 4, 4)));
    }
}

public static class Base64Url
{
    public static string Encode(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
