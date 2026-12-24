namespace ModIt.Platform;

/// <summary>
/// Operating-system services the core needs. Every OS-specific API lives behind this
/// interface; implementations live in ModIt.Platform.Windows (and, later, ModIt.Platform.Linux).
/// </summary>
public interface IPlatform
{
    /// <summary>Short identifier, e.g. "windows".</summary>
    string Name { get; }

    /// <summary>
    /// Creates a hard link at <paramref name="linkPath"/> pointing at the existing file
    /// <paramref name="existingPath"/>. Returns false (with a reason) instead of throwing when
    /// the link cannot be created (e.g. different volumes, unsupported file system), so callers
    /// can fall back to copying.
    /// </summary>
    bool TryCreateHardLink(string linkPath, string existingPath, out string? failureReason);

    /// <summary>
    /// A stable identifier for the volume containing <paramref name="path"/>; two paths with the
    /// same identifier can be hard-linked to each other (subject to file-system support).
    /// </summary>
    string GetVolumeId(string path);

    /// <summary>Whether paths on the volume containing <paramref name="path"/> compare case-insensitively.</summary>
    bool IsCaseInsensitive(string path);

    /// <summary>Number of hard links pointing at a file (1 for an ordinary file).</summary>
    int GetHardLinkCount(string path);

    /// <summary>
    /// Makes <paramref name="linkPath"/> a folder that shows <paramref name="targetDirectory"/>'s contents (a directory
    /// junction on Windows): nothing is copied. False, with a reason, when it can't (the default here).
    /// </summary>
    bool TryCreateJunction(string linkPath, string targetDirectory, out string? failureReason)
    {
        failureReason = "folder links aren't available on this platform";
        return false;
    }
}
