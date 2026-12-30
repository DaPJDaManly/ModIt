using ModIt.Storage;

namespace ModIt.Installation;

public static class OpKinds
{
    public const string Mkdir = "mkdir";
    public const string Rmdir = "rmdir";
    public const string Link = "link";
    public const string Copy = "copy";
    public const string Remove = "remove";
    public const string Quarantine = "quarantine";
    public const string Backup = "backup";
    public const string Restore = "restore";
}

public static class Strategies
{
    public const string Hardlink = "hardlink";
    public const string Copy = "copy";

    public static void Validate(string strategy)
    {
        if (strategy is not (Hardlink or Copy))
        {
            throw new ArgumentException($"Unknown deployment strategy '{strategy}'. Supported: hardlink, copy.", nameof(strategy));
        }
    }
}

/// <summary>A file the profile wants deployed (after conflict resolution).</summary>
public sealed record DesiredFile(string RootId, string PathKey, string RelPath, long StagingId, string StagingUid, byte[] Xxh128, long Size)
{
    /// <summary>Always copied, never hard-linked (files the game itself rewrites, such as generated load-order files).</summary>
    public bool ForceCopy { get; init; }

    /// <summary>Where its content is when that isn't the mod's stored copy (a file edited in the modlist's mods folder).</summary>
    public string? Source { get; init; }
}

/// <summary>A path provided by more than one enabled mod.</summary>
public sealed record FileConflict(string RootId, string RelPath, string WinnerStagingUid, IReadOnlyList<string> LoserStagingUids);

public sealed record ConflictResolution(IReadOnlyList<DesiredFile> Desired, IReadOnlyList<FileConflict> Conflicts);

public static class ConflictResolver
{
    /// <summary>Input must be ordered lowest priority first; later entries win.</summary>
    public static ConflictResolution Resolve(IEnumerable<(long Priority, string StagingUid, StagingFileRow File)> filesLowToHigh)
    {
        var winners = new Dictionary<(string, string), DesiredFile>();
        var losers = new Dictionary<(string, string), List<string>>();
        foreach (var (_, uid, f) in filesLowToHigh)
        {
            var key = (f.RootId, f.PathKey);
            if (winners.TryGetValue(key, out var previous))
            {
                if (!losers.TryGetValue(key, out var list))
                {
                    losers[key] = list = [];
                }

                list.Add(previous.StagingUid);
            }

            winners[key] = new DesiredFile(f.RootId, f.PathKey, f.RelPath, f.StagingId, uid, f.Xxh128, f.Size);
        }

        var conflicts = losers
            .Select(kv => new FileConflict(kv.Key.Item1, winners[kv.Key].RelPath, winners[kv.Key].StagingUid, kv.Value))
            .OrderBy(c => c.RootId, StringComparer.Ordinal).ThenBy(c => c.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ConflictResolution(
            winners.Values.OrderBy(d => d.RootId, StringComparer.Ordinal).ThenBy(d => d.PathKey, StringComparer.Ordinal).ToList(),
            conflicts);
    }
}

/// <summary>Read-only view of the disk used during planning (abstracted for tests).</summary>
public interface IFileProbe
{
    bool FileExists(string path);

    bool DirectoryExists(string path);
}

public sealed class DiskProbe : IFileProbe
{
    public static DiskProbe Instance { get; } = new();

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);
}

public sealed class DeploymentConflictException(string message) : Exception(message);

public sealed record DeploymentPlanInput(
    string InstallationUid,
    string TxnUid,
    IReadOnlyDictionary<string, string> Roots,
    IReadOnlyList<DesiredFile> Desired,
    IReadOnlyList<DeployedFileRow> CurrentFiles,
    IReadOnlyList<DeployedDirRow> CurrentDirs,
    IReadOnlyList<BaselineRow> Baselines,
    IReadOnlyDictionary<long, string> StagingUids,
    string Strategy)
{
    /// <summary>Deployed paths to redeploy even if the manifest says they are current (repair of drift/missing files).</summary>
    public IReadOnlySet<(string RootId, string PathKey)>? ForceRedeploy { get; init; }
}

public sealed record DeploymentPlan(IReadOnlyList<OpRow> Ops, int UnchangedFiles);

/// <summary>
/// Computes the minimal, ordered list of journal operations that turns the current deployment into the
/// desired one. Ordering: (1) remove/restore, (2) remove ModIt-created folders no longer needed,
/// (3) create folders, (4) back up or quarantine untracked files in the way, then link/copy.
/// Untracked files are never overwritten: originals go to the baseline backup, unknown files to quarantine.
/// </summary>
public sealed class DeploymentPlanner(ModItPaths paths)
{
    public DeploymentPlan Plan(DeploymentPlanInput input, IFileProbe probe)
    {
        Strategies.Validate(input.Strategy);
        var current = input.CurrentFiles.ToDictionary(f => (f.RootId, f.PathKey));
        var desired = input.Desired.ToDictionary(f => (f.RootId, f.PathKey));
        var baselines = input.Baselines.ToDictionary(b => (b.RootId, b.PathKey));
        var currentDirs = input.CurrentDirs.ToDictionary(d => (d.RootId, d.PathKey));

        var ops = new List<OpRow>();
        var unchanged = new HashSet<(string, string)>();

        bool IsUnchanged(DeployedFileRow cur, DesiredFile d) =>
            !(input.ForceRedeploy?.Contains((cur.RootId, cur.PathKey)) ?? false) &&
            cur.StagingId == d.StagingId && Hashing.Equal(cur.Xxh128, d.Xxh128) &&
            (d.ForceCopy ? cur.Method == Strategies.Copy : cur.Method == input.Strategy || input.Strategy == Strategies.Hardlink);

        // Phase 1: remove deployed files that are no longer wanted or must change; restore originals.
        foreach (var cur in input.CurrentFiles.OrderBy(f => f.RootId, StringComparer.Ordinal).ThenBy(f => f.PathKey, StringComparer.Ordinal))
        {
            var key = (cur.RootId, cur.PathKey);
            if (desired.TryGetValue(key, out var d) && IsUnchanged(cur, d))
            {
                unchanged.Add(key);
                continue;
            }

            var target = Abs(input, cur.RootId, cur.RelPath);
            ops.Add(NewOp(input, ops.Count, OpKinds.Remove, target, cur.RootId, cur.RelPath,
                source: DeployedSourceOrNull(input, cur, probe), stagingId: cur.StagingId, hash: cur.Xxh128, size: cur.Size));

            if (!desired.ContainsKey(key) && baselines.TryGetValue(key, out var original))
            {
                ops.Add(NewOp(input, ops.Count, OpKinds.Restore, target, original.RootId, original.RelPath,
                    source: paths.BaselineBlob(input.InstallationUid, Hashing.Hex(original.Sha256)), stagingId: null, hash: original.Sha256, size: original.Size));
            }
        }

        // Folders the desired state needs (every ancestor of every desired file).
        var neededDirs = new Dictionary<(string, string), string>();
        foreach (var d in input.Desired)
        {
            foreach (var dir in Ancestors(d.RelPath))
            {
                neededDirs.TryAdd((d.RootId, PathKeys.For(dir)), dir);
            }
        }

        // Phase 2: remove folders ModIt created that are no longer needed (deepest first; skipped at runtime if not empty).
        foreach (var dir in input.CurrentDirs
                     .Where(d => !neededDirs.ContainsKey((d.RootId, d.PathKey)))
                     .OrderByDescending(d => d.RelPath.Count(c => c == '/'))
                     .ThenBy(d => d.PathKey, StringComparer.Ordinal))
        {
            ops.Add(NewOp(input, ops.Count, OpKinds.Rmdir, Abs(input, dir.RootId, dir.RelPath), dir.RootId, dir.RelPath, null, null, null, null));
        }

        // Phase 3: create missing folders (shallowest first).
        var toAdd = input.Desired.Where(d => !unchanged.Contains((d.RootId, d.PathKey))).ToList();
        var plannedDirs = new HashSet<(string, string)>();
        var mkdirs = new List<(string RootId, string RelPath)>();
        foreach (var d in toAdd)
        {
            foreach (var dir in Ancestors(d.RelPath))
            {
                var key = (d.RootId, PathKeys.For(dir));
                if (!plannedDirs.Add(key))
                {
                    continue;
                }

                var abs = Abs(input, d.RootId, dir);
                if (probe.FileExists(abs))
                {
                    throw new DeploymentConflictException($"Cannot create folder '{d.RootId}/{dir}': a file with that name exists.");
                }

                if (!probe.DirectoryExists(abs))
                {
                    mkdirs.Add((d.RootId, dir));
                }
            }
        }

        foreach (var (rootId, dir) in mkdirs.OrderBy(m => m.RelPath.Count(c => c == '/')).ThenBy(m => m.RelPath, StringComparer.OrdinalIgnoreCase))
        {
            ops.Add(NewOp(input, ops.Count, OpKinds.Mkdir, Abs(input, rootId, dir), rootId, dir, null, null, null, null));
        }

        // Phase 4: deploy files, first moving any untracked file out of the way.
        foreach (var d in toAdd)
        {
            var key = (d.RootId, d.PathKey);
            var target = Abs(input, d.RootId, d.RelPath);
            if (probe.DirectoryExists(target))
            {
                throw new DeploymentConflictException($"Cannot deploy '{d.RootId}/{d.RelPath}': a folder with that name exists.");
            }

            if (!current.ContainsKey(key) && probe.FileExists(target))
            {
                if (baselines.ContainsKey(key))
                {
                    // The original is already backed up; this is some other file. Keep it, but out of the way.
                    ops.Add(NewOp(input, ops.Count, OpKinds.Quarantine, target, d.RootId, d.RelPath,
                        paths.QuarantinePath(input.InstallationUid, input.TxnUid, d.RootId, d.RelPath), null, null, null));
                }
                else
                {
                    ops.Add(NewOp(input, ops.Count, OpKinds.Backup, target, d.RootId, d.RelPath, null, null, null, null));
                }
            }

            ops.Add(NewOp(input, ops.Count, input.Strategy == Strategies.Hardlink && !d.ForceCopy ? OpKinds.Link : OpKinds.Copy, target, d.RootId, d.RelPath,
                d.Source ?? paths.StagingFile(d.StagingUid, d.RootId, d.RelPath), d.StagingId, d.Xxh128, d.Size));
        }

        return new DeploymentPlan(ops, unchanged.Count);
    }

    // Recorded so rollback can re-create a removed deployed file: from the kept copy of its edit, or from staging.
    private string? DeployedSourceOrNull(DeploymentPlanInput input, DeployedFileRow cur, IFileProbe probe) =>
        cur.Method == Strategies.Copy && paths.EditedFile(input.InstallationUid, Hashing.Hex(cur.Xxh128)) is var edited && probe.FileExists(edited) ? edited
        : input.StagingUids.TryGetValue(cur.StagingId, out var uid) ? paths.StagingFile(uid, cur.RootId, cur.RelPath) : null;

    private static IEnumerable<string> Ancestors(string relPath)
    {
        var index = relPath.IndexOf('/', StringComparison.Ordinal);
        while (index > 0)
        {
            yield return relPath[..index];
            index = relPath.IndexOf('/', index + 1);
        }
    }

    private static string Abs(DeploymentPlanInput input, string rootId, string relPath)
    {
        if (!input.Roots.TryGetValue(rootId, out var root))
        {
            throw new DeploymentConflictException($"Deploy root '{rootId}' is not defined for this installation.");
        }

        var fullRoot = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(fullRoot, ModItPaths.ToOs(relPath)));
        var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new DeploymentConflictException($"Path '{relPath}' escapes deploy root '{rootId}'.");
        }

        return full;
    }

    private static OpRow NewOp(DeploymentPlanInput input, int seq, string kind, string target, string rootId, string relPath,
        string? source, long? stagingId, byte[]? hash, long? size) => new()
    {
        TxnUid = input.TxnUid,
        Seq = seq,
        Kind = kind,
        Target = target,
        Source = source,
        RootId = rootId,
        RelPath = relPath,
        StagingId = stagingId,
        Hash = hash,
        Size = size,
    };
}
