using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ModIt.Desktop.Services;

/// <summary>
/// A repository code: which sharing plugin and which of its repositories, packed into one string a friend pastes into
/// ModIt so nobody types names. It isn't a password and grants nothing: it only says where to look (the repository's
/// own settings decide who may upload). A checksum makes a cut-off or altered code fail instead of adding something else.
/// </summary>
public static partial class RepositoryCode
{
    public const string Prefix = "MODIT-R1-";

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // Crockford base32: no I, L, O or U to misread
    private const int ChecksumBytes = 4;

    /// <summary>The code for <paramref name="target"/> (e.g. "owner/name") of the sharing plugin <paramref name="pluginId"/>.</summary>
    public static string Encode(string pluginId, string target)
    {
        var payload = Encoding.UTF8.GetBytes($"{pluginId}\n{target}");
        var bytes = payload.Concat(SHA256.HashData(payload).Take(ChecksumBytes)).ToArray();
        return Prefix + ToBase32(bytes);
    }

    /// <summary>
    /// The first valid code anywhere in <paramref name="text"/> (so the whole message a friend sent can be pasted), or
    /// null when there's none or it was altered.
    /// </summary>
    public static (string PluginId, string Target)? Find(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 20_000)
        {
            return null;
        }

        foreach (Match match in CodePattern().Matches(text))
        {
            if (Decode(match.Value) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static (string PluginId, string Target)? Decode(string code)
    {
        var bytes = FromBase32(code[Prefix.Length..].ToUpperInvariant());
        if (bytes is null || bytes.Length <= ChecksumBytes)
        {
            return null;
        }

        var payload = bytes[..^ChecksumBytes];
        if (!SHA256.HashData(payload).AsSpan(0, ChecksumBytes).SequenceEqual(bytes.AsSpan(bytes.Length - ChecksumBytes)))
        {
            return null;
        }

        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        var parts = text.Split('\n');
        return parts.Length == 2 && PluginIdPattern().IsMatch(parts[0]) && parts[1].Length is > 0 and <= 200 && !parts[1].Any(char.IsControl)
            ? (parts[0], parts[1])
            : null;
    }

    private static string ToBase32(byte[] bytes)
    {
        var result = new StringBuilder((bytes.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                result.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            result.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return result.ToString();
    }

    private static byte[]? FromBase32(string text)
    {
        var result = new List<byte>(text.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in text)
        {
            var value = Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (value < 0)
            {
                return null;
            }

            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                result.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }

            buffer &= (1 << bits) - 1;
        }

        return result.ToArray();
    }

    [GeneratedRegex(@"MODIT-R1-[0-9A-Za-z]{10,400}")]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"^[a-z0-9]+(\.[a-z0-9-]+){1,4}$")]
    private static partial Regex PluginIdPattern();
}
