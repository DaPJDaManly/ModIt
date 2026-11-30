using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text;

namespace ModIt.Plugins.Host;

/// <summary>
/// Reads a few small named files out of a zip (e.g. a mod .jar) on the web without downloading all of it: HTTP range
/// requests fetch the end of the file (the zip's directory), then just the named entries. A server that ignores ranges
/// sends the whole file, which is read only if it's small. Every request goes through <see cref="ScopedHttp"/>, so the
/// caller's allowed hosts apply to each hop.
/// </summary>
public static class RemoteZip
{
    private const int EndRecordSearch = 22 + 65_535; // end-of-directory record plus the longest zip comment
    private const int MaxDirectoryBytes = 8 * 1024 * 1024;
    private const long MaxWholeFileBytes = 32L * 1024 * 1024;

    /// <summary>
    /// The named entries found (text), or null when the file can't be read this way (not a zip, too big without range
    /// support, zip64). Entries larger than <paramref name="maxEntryBytes"/> are skipped.
    /// </summary>
    /// <remarks>
    /// With <paramref name="nestedHint"/>, archives bundled under META-INF/jarjar/ or META-INF/jars/ whose file name
    /// contains it (e.g. "veil") are fetched too (at most 3, 16 MiB each) and their entries returned as
    /// "bundled/path.jar!/entry".
    /// </remarks>
    public static async Task<Dictionary<string, string>?> ReadEntriesAsync(ScopedHttp http, Uri url, IReadOnlyList<string> scope, IReadOnlyCollection<string> names,
        int maxEntryBytes, CancellationToken cancellationToken, string? nestedHint = null)
    {
        // One byte first: its Content-Range says how big the file is. (Some CDNs refuse
        // "the last N bytes" ranges but accept explicit ones.)
        var (status, first, total) = await RangeAsync(http, url, scope, "bytes=0-0", 1024, cancellationToken).ConfigureAwait(false);
        if (status == HttpStatusCode.OK)
        {
            return first is null ? null : FromWholeFile(first, names, maxEntryBytes); // ranges not supported: whole (small) file
        }

        if (status != HttpStatusCode.PartialContent || total is not > 22)
        {
            return null;
        }

        var tailFrom = Math.Max(0, total.Value - EndRecordSearch);
        (status, var tail, _) = await RangeAsync(http, url, scope, $"bytes={tailFrom}-{total.Value - 1}", EndRecordSearch + 1024, cancellationToken).ConfigureAwait(false);
        if (status != HttpStatusCode.PartialContent || tail is null)
        {
            return null;
        }

        var tailStart = total.Value - tail.Length;
        var end = FindEndRecord(tail);
        if (end < 0)
        {
            return null;
        }

        var directorySize = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 12));
        var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        if (directorySize == uint.MaxValue || directoryOffset == uint.MaxValue || directorySize > MaxDirectoryBytes)
        {
            return null; // zip64 or an unreasonably large directory
        }

        byte[] directory;
        if (directoryOffset >= tailStart)
        {
            directory = tail.AsSpan((int)(directoryOffset - tailStart), (int)directorySize).ToArray();
        }
        else
        {
            var (s, d, _) = await RangeAsync(http, url, scope, $"bytes={directoryOffset}-{directoryOffset + directorySize - 1}", (int)directorySize + 1024, cancellationToken).ConfigureAwait(false);
            if (s != HttpStatusCode.PartialContent || d is null || d.Length < directorySize)
            {
                return null;
            }

            directory = d;
        }

        var wanted = new HashSet<string>(names, StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var entries = ReadDirectory(directory).ToList();
        foreach (var e in entries.Where(e => wanted.Contains(e.Name) && e.Size <= maxEntryBytes && e.Method is 0 or 8 && e.CompressedSize <= maxEntryBytes * 4L))
        {
            if (await EntryAsync(http, url, scope, e, maxEntryBytes, cancellationToken).ConfigureAwait(false) is { } bytes)
            {
                result[e.Name] = Encoding.UTF8.GetString(bytes);
            }
        }

        if (nestedHint is { Length: >= 2 })
        {
            var hints = new[] { nestedHint, nestedHint.Replace('_', '-'), nestedHint.Replace('-', '_') }.Distinct().ToList();
            var bundled = entries.Where(e => (e.Name.StartsWith("META-INF/jarjar/", StringComparison.Ordinal) || e.Name.StartsWith("META-INF/jars/", StringComparison.Ordinal))
                                             && e.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && e.Method is 0 or 8
                                             && hints.Any(h => Path.GetFileName(e.Name).Contains(h, StringComparison.OrdinalIgnoreCase)))
                .Take(3);
            foreach (var e in bundled)
            {
                const int MaxBundled = 16 * 1024 * 1024;
                if (e.Size > MaxBundled || await EntryAsync(http, url, scope, e, MaxBundled, cancellationToken).ConfigureAwait(false) is not { } jar
                    || FromWholeFile(jar, names, maxEntryBytes) is not { } inner)
                {
                    continue;
                }

                foreach (var (name, text) in inner)
                {
                    result[e.Name + "!/" + name] = text;
                }
            }
        }

        return result;
    }

    /// <summary>One entry's bytes, fetched with its local header (which repeats the name and may have its own extra field).</summary>
    private static async Task<byte[]?> EntryAsync(ScopedHttp http, Uri url, IReadOnlyList<string> scope, DirectoryEntry e, int maxBytes, CancellationToken cancellationToken)
    {
        var span = 30 + e.NameLength + 1024 + e.CompressedSize;
        var (s, local, _) = await RangeAsync(http, url, scope, $"bytes={e.Offset}-{e.Offset + span - 1}", (int)span + 1024, cancellationToken).ConfigureAwait(false);
        if (s != HttpStatusCode.PartialContent || local is null || local.Length < 30 || BinaryPrimitives.ReadUInt32LittleEndian(local) != 0x04034b50)
        {
            return null;
        }

        var dataStart = 30 + BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(26)) + BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(28));
        if (dataStart + e.CompressedSize > local.Length)
        {
            return null;
        }

        return Inflate(local.AsSpan(dataStart, (int)e.CompressedSize).ToArray(), e.Method, maxBytes);
    }

    private sealed record DirectoryEntry(string Name, int Method, long CompressedSize, long Size, long Offset, int NameLength);

    private static int FindEndRecord(byte[] tail)
    {
        for (var i = tail.Length - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == 0x06054b50)
            {
                return i;
            }
        }

        return -1;
    }

    private static IEnumerable<DirectoryEntry> ReadDirectory(byte[] d)
    {
        var p = 0;
        while (p + 46 <= d.Length && BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p)) == 0x02014b50)
        {
            var method = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 10));
            var compressed = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 20));
            var size = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 24));
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 28));
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 30));
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 32));
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 42));
            if (p + 46 + nameLength > d.Length)
            {
                yield break;
            }

            var name = Encoding.UTF8.GetString(d, p + 46, nameLength);
            yield return new DirectoryEntry(name, method, compressed, size, offset, nameLength);
            p += 46 + nameLength + extraLength + commentLength;
        }
    }

    private static byte[]? Inflate(byte[] data, int method, int maxBytes)
    {
        if (method == 0)
        {
            return data.Length <= maxBytes ? data : null;
        }

        try
        {
            using var input = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                if (output.Length + read > maxBytes)
                {
                    return null; // bigger than it claimed
                }

                output.Write(buffer, 0, read);
            }

            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static Dictionary<string, string>? FromWholeFile(byte[] file, IReadOnlyCollection<string> names, int maxEntryBytes)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (zip.GetEntry(name) is { } entry && entry.Length <= maxEntryBytes)
                {
                    using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                    result[name] = reader.ReadToEnd();
                }
            }

            return result;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>One GET with a Range header: status, body (null if over the limit) and the file's total size from Content-Range.</summary>
    private static async Task<(HttpStatusCode Status, byte[]? Body, long? Total)> RangeAsync(ScopedHttp http, Uri url, IReadOnlyList<string> scope, string range,
        int maxPartial, CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(HttpMethod.Get, url, scope, new Dictionary<string, string> { ["Range"] = range }, null, null, cancellationToken).ConfigureAwait(false);
        var limit = response.StatusCode == HttpStatusCode.OK ? MaxWholeFileBytes : maxPartial;
        if (response.Content.Headers.ContentLength is long length && length > limit)
        {
            return (response.StatusCode, null, null);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return (response.StatusCode, null, null);
            }

            buffer.Write(chunk, 0, read);
        }

        return (response.StatusCode, buffer.ToArray(), response.Content.Headers.ContentRange?.Length);
    }
}
