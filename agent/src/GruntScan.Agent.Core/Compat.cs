using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace GruntScan.Agent;

/// <summary>
/// The few runtime calls that differ between .NET Framework 4.8 (shipped) and newer .NET
/// (development) — one place, so the rest of the code has no <c>#if</c>.
/// </summary>
internal static class Compat
{
    public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public static bool IsMacOS => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

    public static byte[] RandomBytes(int count)
    {
#if NET
        return RandomNumberGenerator.GetBytes(count);
#else
        var bytes = new byte[count];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return bytes;
#endif
    }

    /// <summary>Uniform in [0, <paramref name="max"/>).</summary>
    public static int RandomInt(int max)
    {
#if NET
        return RandomNumberGenerator.GetInt32(max);
#else
        // Rejection sampling: no modulo bias.
        var limit = uint.MaxValue - uint.MaxValue % (uint)max;
        uint value;
        do
            value = BitConverter.ToUInt32(RandomBytes(4), 0);
        while (value >= limit);
        return (int)(value % (uint)max);
#endif
    }

    public static string RandomHex(int bytes) => Hex(RandomBytes(bytes));

    /// <summary>URL-safe Base64 without padding.</summary>
    public static string RandomToken(int bytes) =>
        Convert.ToBase64String(RandomBytes(bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Sha256Hex(string text)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Compares without leaking where the first difference is.</summary>
    public static bool FixedTimeEquals(string a, string b)
    {
        var x = Encoding.UTF8.GetBytes(a);
        var y = Encoding.UTF8.GetBytes(b);
#if NET
        return CryptographicOperations.FixedTimeEquals(x, y);
#else
        if (x.Length != y.Length)
            return false;
        var diff = 0;
        for (var i = 0; i < x.Length; i++)
            diff |= x[i] ^ y[i];
        return diff == 0;
#endif
    }

    /// <summary>Moves <paramref name="from"/> over <paramref name="to"/>, replacing it if it is there.</summary>
    public static void MoveOverwrite(string from, string to)
    {
#if NET
        File.Move(from, to, overwrite: true);
#else
        if (File.Exists(to))
            File.Replace(from, to, destinationBackupFileName: null);
        else
            File.Move(from, to);
#endif
    }

    private static string Hex(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
            sb.Append(b.ToString("x2"));
        return sb.ToString();
    }
}
