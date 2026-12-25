using SharpCompress.Archives;
using SharpCompress.Common;

namespace ModIt.Archives;

/// <summary>Limits applied while extracting untrusted archives.</summary>
public sealed record ExtractionLimits
{
    public static ExtractionLimits Default { get; } = new();

    /// <summary>Maximum total bytes written (counted while writing, not trusted from headers).</summary>
    public long MaxTotalBytes { get; init; } = 64L * 1024 * 1024 * 1024;

    public int MaxEntries { get; init; } = 500_000;

    /// <summary>Maximum uncompressed/compressed ratio for any single entry larger than <see cref="RatioCheckMinBytes"/>.</summary>
    public double MaxCompressionRatio { get; init; } = 1000;

    public long RatioCheckMinBytes { get; init; } = 16L * 1024 * 1024;
}

public sealed record ExtractedFile(string RelativePath, long Size);

public sealed record ExtractionResult(IReadOnlyList<ExtractedFile> Files, long TotalBytes);

/// <summary>
/// Extracts zip / 7z / rar / tar(.gz/.xz/.bz2) archives with strict entry validation.
/// Milestone 1 runs in-process; Milestone 3 moves this behind the same API into a sandboxed worker process.
/// </summary>
public static class SafeArchiveExtractor
{
    /// <summary>
    /// The most memory an archive's dictionary may take. The library stops at 64 MB, but mods are often packed with more
    /// (7-Zip offers up to 1.5 GB); without a limit, a malicious archive could ask for any amount.
    /// </summary>
    private const long MaxDictionaryBytes = 1536L * 1024 * 1024;

    static SafeArchiveExtractor()
    {
        DictionarySizeLimits.Lzma = MaxDictionaryBytes;
        DictionarySizeLimits.Lzma2 = MaxDictionaryBytes;
        DictionarySizeLimits.Rar5 = MaxDictionaryBytes;
        DictionarySizeLimits.Ppmd = MaxDictionaryBytes;
    }

    public static ExtractionResult Extract(string archivePath, string destinationDirectory, ExtractionLimits? limits = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return ExtractCore(archivePath, destinationDirectory, limits, cancellationToken);
        }
        catch (Exception ex) when (ex is SharpCompressException or EndOfStreamException or NotSupportedException or IndexOutOfRangeException or ArgumentException or InvalidDataException or OverflowException)
        {
            // Corrupt or truncated archives surface from the decoder in many forms; report them as one kind of problem.
            throw new UnsafeArchiveException($"'{Path.GetFileName(archivePath)}' is damaged or not a valid archive: {ex.Message}");
        }
        catch (OutOfMemoryException)
        {
            throw new UnsafeArchiveException($"'{Path.GetFileName(archivePath)}' needs more memory to unpack than is free. Close some programs and try again.");
        }
    }

    private static ExtractionResult ExtractCore(string archivePath, string destinationDirectory, ExtractionLimits? limits, CancellationToken cancellationToken)
    {
        limits ??= ExtractionLimits.Default;
        if (Directory.Exists(destinationDirectory) && Directory.EnumerateFileSystemEntries(destinationDirectory).Any())
        {
            throw new InvalidOperationException($"Extraction destination '{destinationDirectory}' must be empty.");
        }

        Directory.CreateDirectory(destinationDirectory);

        using var archive = OpenArchive(archivePath);

        // Validate everything up front so a malicious archive writes nothing at all.
        var entries = archive.Entries.ToList();
        if (entries.Count > limits.MaxEntries)
        {
            throw new UnsafeArchiveException($"Archive has {entries.Count} entries; the limit is {limits.MaxEntries}.");
        }

        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var plannedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var key = entry.Key ?? throw new UnsafeArchiveException("Archive entry has no name.");
            if (!string.IsNullOrEmpty(entry.LinkTarget))
            {
                throw new UnsafeArchiveException($"Archive entry '{key}' is a symbolic or hard link; links are not allowed.");
            }

            var normalized = ArchivePathValidator.Normalize(key);
            ArchivePathValidator.ResolveInside(destinationDirectory, normalized);
            if (entry.IsDirectory)
            {
                continue;
            }

            if (seen.TryGetValue(normalized, out var previous))
            {
                throw new UnsafeArchiveException($"Archive contains duplicate entries '{previous}' and '{key}' (case-insensitive).");
            }

            seen[normalized] = key;
            plannedFiles.Add(normalized);

            if (entry.Size > limits.RatioCheckMinBytes && entry.CompressedSize > 0 &&
                (double)entry.Size / entry.CompressedSize > limits.MaxCompressionRatio)
            {
                throw new UnsafeArchiveException($"Archive entry '{key}' has a suspicious compression ratio (possible archive bomb).");
            }
        }

        // A file must not also be used as a directory ("a" and "a/b").
        foreach (var file in plannedFiles)
        {
            var slash = file.LastIndexOf('/');
            while (slash > 0)
            {
                var parent = file[..slash];
                if (plannedFiles.Contains(parent))
                {
                    throw new UnsafeArchiveException($"Archive uses '{parent}' as both a file and a folder.");
                }

                slash = parent.LastIndexOf('/');
            }
        }

        var results = new List<ExtractedFile>(plannedFiles.Count);
        long total = 0;
        var buffer = new byte[1024 * 128];

        foreach (var (entry, open) in EnumerateEntryStreams(archive))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
            {
                continue;
            }

            var normalized = ArchivePathValidator.Normalize(entry.Key!);
            var target = ArchivePathValidator.ResolveInside(destinationDirectory, normalized);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            long written = 0;
            using (var input = open())
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.SequentialScan))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += read;
                    total += read;
                    if (total > limits.MaxTotalBytes)
                    {
                        throw new UnsafeArchiveException($"Archive expands beyond the {limits.MaxTotalBytes:N0}-byte limit (possible archive bomb).");
                    }

                    if (written > limits.RatioCheckMinBytes && entry.CompressedSize > 0 &&
                        (double)written / entry.CompressedSize > limits.MaxCompressionRatio)
                    {
                        throw new UnsafeArchiveException($"Archive entry '{entry.Key}' expands with a suspicious ratio (possible archive bomb).");
                    }

                    output.Write(buffer, 0, read);
                }
            }

            results.Add(new ExtractedFile(normalized, written));
        }

        return new ExtractionResult(results, total);
    }

    /// <summary>
    /// Solid archives (and 7z) must be read sequentially through the reader API; others support random access per entry.
    /// </summary>
    private static IEnumerable<(IEntry Entry, Func<Stream> Open)> EnumerateEntryStreams(IArchive archive)
    {
        if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
        {
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                yield return (reader.Entry, reader.OpenEntryStream);
            }

            yield break;
        }

        foreach (var entry in archive.Entries)
        {
            yield return (entry, entry.OpenEntryStream);
        }
    }

    private static IArchive OpenArchive(string archivePath)
    {
        try
        {
            return ArchiveFactory.OpenArchive(archivePath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or SharpCompressException or NotSupportedException)
        {
            throw new UnsafeArchiveException($"'{Path.GetFileName(archivePath)}' is not a supported or valid archive: {ex.Message}");
        }
    }
}
