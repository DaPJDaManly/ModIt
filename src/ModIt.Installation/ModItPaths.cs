namespace ModIt.Installation;

/// <summary>Layout of ModIt's data directory (TECHNICAL_DESIGN.md §6.1).</summary>
public sealed class ModItPaths
{
    public ModItPaths(string home)
    {
        Home = Path.GetFullPath(home);
    }

    public string Home { get; }

    public string LibraryDb => Path.Combine(Home, "modit.db");

    public string JournalDb => Path.Combine(Home, "journal.db");

    /// <summary>
    /// Content store root. Milestone 1 uses a single store inside the data directory; per-volume stores
    /// (so hard links work for games on other drives) are planned — until then cross-volume deployments
    /// fall back to copying and the report says so.
    /// </summary>
    public string StoreRoot => Path.Combine(Home, "store");

    public string ArchivesDir => Path.Combine(StoreRoot, "archives");

    public string StagingDir => Path.Combine(StoreRoot, "staging");

    public string BackupsDir => Path.Combine(Home, "backups");

    public string OverwriteDir => Path.Combine(Home, "overwrite");

    public string LocksDir => Path.Combine(Home, "locks");

    public string TempDir => Path.Combine(Home, "tmp");

    public string ArchivePath(string sha256Hex) =>
        Path.Combine(ArchivesDir, sha256Hex[..2], sha256Hex[2..4], sha256Hex);

    public string StagingPath(string stagingUid) => Path.Combine(StagingDir, stagingUid);

    public string StagingFile(string stagingUid, string rootId, string relPath) =>
        Path.Combine(StagingPath(stagingUid), rootId, ToOs(relPath));

    public string BaselineBlob(string installationUid, string sha256Hex) =>
        Path.Combine(BackupsDir, installationUid, "baseline", sha256Hex);

    public string QuarantinePath(string installationUid, string txnUid, string rootId, string relPath) =>
        Path.Combine(OverwriteDir, installationUid, txnUid, rootId, ToOs(relPath));

    public void EnsureCreated()
    {
        foreach (var dir in new[] { Home, StoreRoot, ArchivesDir, StagingDir, BackupsDir, OverwriteDir, LocksDir, TempDir })
        {
            Directory.CreateDirectory(dir);
        }
    }

    public static string ToOs(string relPath) => relPath.Replace('/', Path.DirectorySeparatorChar);
}

public static class PathKeys
{
    /// <summary>
    /// Identity key for a relative path on a case-insensitive volume. Milestone 1 assumes
    /// case-insensitive targets (Windows); per-volume case sensitivity comes with Linux support.
    /// </summary>
    public static string For(string relPath) => relPath.Replace('\\', '/').ToLowerInvariant();
}
