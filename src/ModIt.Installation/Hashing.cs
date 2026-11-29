using System.IO.Hashing;
using System.Security.Cryptography;

namespace ModIt.Installation;

public static class Hashing
{
    private const int BufferSize = 1024 * 256;

    /// <summary>XxHash128: fast change detection for staged and deployed files.</summary>
    public static byte[] Xxh128File(string path)
    {
        using var stream = OpenRead(path);
        var hash = new XxHash128();
        hash.Append(stream);
        return hash.GetHashAndReset();
    }

    /// <summary>SHA-256: identity and integrity for archives and backed-up originals.</summary>
    public static byte[] Sha256File(string path)
    {
        using var stream = OpenRead(path);
        return SHA256.HashData(stream);
    }

    public static byte[] Sha256(ReadOnlySpan<byte> data) => SHA256.HashData(data);

    public static string Hex(byte[] hash) => Convert.ToHexStringLower(hash);

    public static byte[] FromHex(string hex) => Convert.FromHexString(hex);

    public static bool Equal(byte[]? a, byte[]? b) =>
        a is not null && b is not null && a.AsSpan().SequenceEqual(b);

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, BufferSize, FileOptions.SequentialScan);
}
