using System.Security.Cryptography;
using ModIt.Archives;
using ModIt.Storage;

namespace ModIt.Installation;

public sealed record ImportedArchive(byte[] Sha256, long Size, string StoredPath, bool AlreadyPresent);

public sealed record StagedContent(string StagingUid, IReadOnlyList<StagingFileRow> Files, IReadOnlyList<string> Unmapped);

/// <summary>
/// Content-addressed archive store plus immutable staging trees (store/staging/&lt;uid&gt;/&lt;root&gt;/&lt;path&gt;).
/// </summary>
public sealed class ContentStore(ModItPaths paths)
{
    public ModItPaths Paths { get; } = paths;

    /// <summary>Copies a file into the store, hashing while copying. Identical content is stored once.</summary>
    public ImportedArchive ImportArchive(string sourcePath, CancellationToken cancellationToken = default)
    {
        var source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source))
        {
            throw new FileNotFoundException($"Archive '{source}' does not exist.", source);
        }

        Directory.CreateDirectory(Paths.TempDir);
        var temp = Path.Combine(Paths.TempDir, $"import-{Ids.New()}.part");
        byte[] sha;
        long size;
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 256, FileOptions.SequentialScan))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 256))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1024 * 256];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                }

                output.Flush(flushToDisk: true);
                sha = hash.GetHashAndReset();
                size = output.Length;
            }

            var final = Paths.ArchivePath(Hashing.Hex(sha));
            if (File.Exists(final))
            {
                return new ImportedArchive(sha, size, final, AlreadyPresent: true);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(final)!);
            File.Move(temp, final);
            File.SetAttributes(final, FileAttributes.ReadOnly);
            return new ImportedArchive(sha, size, final, AlreadyPresent: false);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>
    /// Extracts an archive (with validation and limits) and lays its files out according to the plan.
    /// The staging folder appears atomically (directory rename) only when complete.
    /// </summary>
    public StagedContent Stage(string archivePath, InstallPlan plan, ExtractionLimits? limits = null, CancellationToken cancellationToken = default) =>
        Stage(archivePath, (_, _) => plan, limits, cancellationToken).Content;

    /// <summary>
    /// Extracts, then asks <paramref name="planFor"/> (given the extraction folder and the file list) how to map the
    /// files. Used when a game plugin decides the plan after looking inside the archive.
    /// </summary>
    public (StagedContent Content, InstallPlan Plan) Stage(string archivePath, Func<string, IReadOnlyList<string>, InstallPlan> planFor,
        ExtractionLimits? limits = null, CancellationToken cancellationToken = default)
    {
        var uid = Ids.New();
        var work = Path.Combine(Paths.StagingDir, $".tmp-{uid}");
        var raw = Path.Combine(work, "raw");
        var output = Path.Combine(work, "out");
        try
        {
            var extracted = SafeArchiveExtractor.Extract(archivePath, raw, limits, cancellationToken);
            var plan = planFor(raw, extracted.Files.Select(f => f.RelativePath).ToList());
            if (plan.KeepArchive is { } keep)
            {
                // Extracted only so the plan could look inside; the archive itself is what gets deployed.
                var target = ArchivePathValidator.Normalize(keep.Path);
                var to = Path.Combine(output, keep.Root, ModItPaths.ToOs(target));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(archivePath, to);
                File.SetAttributes(to, FileAttributes.Normal);
                var row = new StagingFileRow(0, keep.Root, PathKeys.For(target), target, new FileInfo(to).Length, Hashing.Xxh128File(to));
                MakeImmutable(output);
                Directory.Move(output, Paths.StagingPath(uid));
                return (new StagedContent(uid, [row], []), plan);
            }

            var result = plan.Apply(extracted.Files.Select(f => f.RelativePath));
            if (result.Mappings.Count == 0)
            {
                throw new InvalidDataException("The install plan selected no files from this archive.");
            }

            var files = new List<StagingFileRow>(result.Mappings.Count);
            foreach (var mapping in result.Mappings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var from = Path.Combine(raw, ModItPaths.ToOs(mapping.SourceRelPath));
                var to = Path.Combine(output, mapping.RootId, ModItPaths.ToOs(mapping.TargetRelPath));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(from, to);
                var info = new FileInfo(to);
                files.Add(new StagingFileRow(0, mapping.RootId, PathKeys.For(mapping.TargetRelPath), mapping.TargetRelPath, info.Length, Hashing.Xxh128File(to)));
            }

            Directory.CreateDirectory(output);
            MakeImmutable(output);
            Directory.Move(output, Paths.StagingPath(uid));
            return (new StagedContent(uid, files, result.Unmapped), plan);
        }
        finally
        {
            DeleteDirectory(work);
        }
    }

    /// <summary>Checks a staging tree against its recorded hashes. Returns paths that are missing or modified.</summary>
    public List<string> VerifyStaging(string stagingUid, IEnumerable<StagingFileRow> files)
    {
        var problems = new List<string>();
        foreach (var f in files)
        {
            var path = Paths.StagingFile(stagingUid, f.RootId, f.RelPath);
            if (!File.Exists(path))
            {
                problems.Add($"{f.RootId}/{f.RelPath} (missing)");
            }
            else if (!Hashing.Equal(Hashing.Xxh128File(path), f.Xxh128))
            {
                problems.Add($"{f.RootId}/{f.RelPath} (modified)");
            }
        }

        return problems;
    }

    /// <summary>
    /// Rebuilds a corrupted staging tree in place from its immutable archive and recorded plan.
    /// Hard-linked deployments share file content with staging, so in-place edits to deployed files
    /// corrupt staging; this is the repair path. Callers must redeploy afterwards.
    /// </summary>
    /// <summary>
    /// A mod version's stored files are the authoritative copy every modlist links to: read-only, so a program that tries
    /// to change one in place is refused instead of changing it for every modlist (Verify repairs any that change anyway).
    /// </summary>
    public static void MakeImmutable(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) == 0)
            {
                File.SetAttributes(file, attributes | FileAttributes.ReadOnly);
            }
        }
    }

    public void RebuildStaging(string stagingUid, string archivePath, InstallPlan plan, IReadOnlyList<StagingFileRow> expected, CancellationToken cancellationToken = default)
    {
        var rebuilt = Stage(archivePath, plan, null, cancellationToken);
        var rebuiltPath = Paths.StagingPath(rebuilt.StagingUid);
        var expectedByKey = expected.ToDictionary(f => (f.RootId, f.PathKey));
        foreach (var f in rebuilt.Files)
        {
            if (!expectedByKey.TryGetValue((f.RootId, f.PathKey), out var e) || !Hashing.Equal(e.Xxh128, f.Xxh128))
            {
                DeleteDirectory(rebuiltPath);
                throw new InvalidDataException("Re-extracting the archive did not reproduce the recorded staging; refusing to replace it.");
            }
        }

        var oldPath = Paths.StagingPath(stagingUid);
        var trash = Path.Combine(Paths.StagingDir, $".trash-{Ids.New()}");
        if (Directory.Exists(oldPath))
        {
            Directory.Move(oldPath, trash);
        }

        Directory.Move(rebuiltPath, oldPath);
        DeleteDirectory(trash);
    }

    /// <summary>Removes a staging folder that was created but turned out to be redundant.</summary>
    public void DiscardStaging(string stagingUid) => DeleteDirectory(Paths.StagingPath(stagingUid));

    /// <summary>Deletes a folder tree, clearing read-only attributes first (no error if missing).</summary>
    public static void DeleteDirectoryPublic(string path) => DeleteDirectory(path);

    internal static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
        }

        Directory.Delete(path, recursive: true);
    }
}
