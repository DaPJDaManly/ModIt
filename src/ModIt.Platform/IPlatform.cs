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
    /// Deletes a file even if it's read-only, without changing the read-only flag of other hard links to it (they share
    /// it: clearing it to delete one link would make ModIt's stored copy writable). The default clears the flag first.
    /// </summary>
    void DeleteFileKeepingLinks(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }

        File.Delete(path);
    }
}
