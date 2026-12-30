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

    /// <summary>Copies of the mod files edited in a modlist's mods folder that are deployed at an installation, by content.</summary>
    public string EditsPath(string installationUid) => Path.Combine(StoreRoot, "edits", installationUid);

    public string EditedFile(string installationUid, string xxh128Hex) => Path.Combine(EditsPath(installationUid), xxh128Hex);

    /// <summary>
    /// The overwrite folder of the modlist deployed at an installation (its Games\&lt;Game&gt;\&lt;Modlist&gt;\overwrite), when it
    /// has one; null: ModIt's shared one. Set by the core.
    /// </summary>
    public Func<string, string?>? OverwriteFolderFor { get; set; }

    /// <summary>Where a deployed file someone changed is kept when ModIt takes it out (never deleted).</summary>
    public string QuarantinePath(string installationUid, string txnUid, string rootId, string relPath) =>
        OverwriteFolderFor?.Invoke(installationUid) is { } modlist
            ? Path.Combine(modlist, txnUid, rootId, ToOs(relPath))
            : Path.Combine(OverwriteDir, installationUid, txnUid, rootId, ToOs(relPath));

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
