namespace ModIt.Archives;

public sealed class UnsafeArchiveException(string message) : Exception(message);

/// <summary>
/// Validates and normalizes archive entry names. Archives are untrusted input: an entry name is only
/// accepted if it is a plain relative path that cannot escape the extraction root on any supported OS.
/// </summary>
public static class ArchivePathValidator
{
    public const int MaxSegmentLength = 255;
    public const int MaxRelativePathLength = 1024;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
    };

    private static readonly char[] ForbiddenChars = ['<', '>', ':', '"', '|', '?', '*'];

    /// <summary>
    /// Returns the normalized relative path (forward slashes, no leading/trailing separators) or throws
    /// <see cref="UnsafeArchiveException"/>. Directory entries may end with a separator; it is stripped.
    /// </summary>
    public static string Normalize(string entryName)
    {
        ArgumentNullException.ThrowIfNull(entryName);
        if (entryName.Length == 0)
        {
            throw new UnsafeArchiveException("Archive entry has an empty name.");
        }

        var path = entryName.Replace('\\', '/');

        if (path.StartsWith('/'))
        {
            throw new UnsafeArchiveException($"Archive entry '{entryName}' is an absolute path.");
        }

        if (path.Length >= 2 && path[1] == ':')
        {
            throw new UnsafeArchiveException($"Archive entry '{entryName}' contains a drive letter.");
        }

        path = path.TrimEnd('/');
        if (path.Length == 0)
        {
            throw new UnsafeArchiveException($"Archive entry '{entryName}' has no file name.");
        }

        var segments = path.Split('/');
        foreach (var segment in segments)
        {
            ValidateSegment(segment, entryName);
        }

        var normalized = string.Join('/', segments);
        if (normalized.Length > MaxRelativePathLength)
        {
            throw new UnsafeArchiveException($"Archive entry '{entryName[..Math.Min(80, entryName.Length)]}…' is longer than {MaxRelativePathLength} characters.");
        }

        return normalized;
    }

    private static void ValidateSegment(string segment, string entryName)
    {
        if (segment.Length == 0)
        {
            throw new UnsafeArchiveException($"Archive entry '{entryName}' contains an empty path segment.");
        }

        if (segment is "." or "..")
        {
            throw new UnsafeArchiveException($"Archive entry '{entryName}' contains a relative segment ('{segment}').");
        }

        if (segment.Length > MaxSegmentLength)
        {
            throw new UnsafeArchiveException($"Archive entry '{entryName}' has a path segment longer than {MaxSegmentLength} characters.");
        }

        foreach (var ch in segment)
        {
            if (ch < 0x20 || ch == 0x7F)
            {
                throw new UnsafeArchiveException($"Archive entry '{entryName}' contains a control character.");
            }
        }

        if (segment.IndexOfAny(ForbiddenChars) >= 0)
        {
            // ':' also blocks NTFS alternate data streams ("file.txt:stream").
            throw new UnsafeArchiveException($"Archive entry '{entryName}' contains a character that is not allowed in file names.");
        }

        if (segment.EndsWith('.') || segment.EndsWith(' '))
        {
            throw new UnsafeArchiveException($"Archive entry '{entryName}' has a segment ending in a dot or space.");
        }

        var stem = segment.Split('.')[0].TrimEnd(' ');
        if (ReservedNames.Contains(stem))
        {
            throw new UnsafeArchiveException($"Archive entry '{entryName}' uses a reserved device name ('{stem}').");
        }
    }

    /// <summary>Final containment check: the combined path must resolve inside <paramref name="root"/>.</summary>
    public static string ResolveInside(string root, string normalizedRelativePath)
    {
        var fullRoot = Path.GetFullPath(root);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullRoot += Path.DirectorySeparatorChar;
        }

        var full = Path.GetFullPath(Path.Combine(fullRoot, normalizedRelativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnsafeArchiveException($"Archive entry '{normalizedRelativePath}' resolves outside the extraction folder.");
        }

        return full;
    }
}
