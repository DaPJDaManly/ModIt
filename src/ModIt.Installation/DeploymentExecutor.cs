using ModIt.Platform;
using ModIt.Storage;

namespace ModIt.Installation;

/// <summary>
/// Executes deployment plans as journaled transactions and rolls them back or resumes them.
/// Every operation is idempotent (safe to redo) and every undo is tolerant (safe to repeat), which is what
/// allows group-committing journal state in batches and recovering from a crash at any instant.
/// </summary>
public sealed class DeploymentExecutor(
    JournalRepository journal,
    LibraryRepository library,
    IPlatform platform,
    ModItPaths paths,
    string appVersion,
    ICrashInjector? crash = null)
{
    private const int BatchSize = 256;
    private const string TempSuffix = ".modit-tmp";
    private readonly ICrashInjector _crash = crash ?? NoCrashInjector.Instance;

    public DeploymentReport Execute(TxnRow txn, long installationId, long? profileId, DeploymentPlan plan, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var report = new DeploymentReport { TxnUid = txn.Uid, Unchanged = plan.UnchangedFiles };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        journal.BeginTxn(txn, plan.Ops, appVersion);
        report.Timings["journal"] = sw.Elapsed;
        try
        {
            sw.Restart();
            RunOps(txn, plan.Ops, report, progress, cancellationToken);
            report.Timings["operations"] = sw.Elapsed;
            sw.Restart();
            Commit(txn, installationId, profileId, plan.Ops);
            report.Timings["commit"] = sw.Elapsed;
            return report;
        }
        catch (SimulatedCrashException)
        {
            throw; // behave like a crash: no cleanup
        }
        catch (Exception ex)
        {
            try
            {
                Rollback(txn.Uid, progress);
            }
            catch (Exception rollbackError)
            {
                throw new DeploymentFailedException(
                    $"Deployment failed ({ex.Message}) and automatic rollback also failed ({rollbackError.Message}). " +
                    "Run recovery before making further changes; the journal still holds everything needed.",
                    new AggregateException(ex, rollbackError));
            }

            throw new DeploymentFailedException($"Deployment failed and was rolled back: {ex.Message}", ex);
        }
    }

    /// <summary>Completes an interrupted transaction (redoing any operation that may not have finished) and commits it.</summary>
    public DeploymentReport Resume(TxnRow txn, long installationId, long? profileId, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var ops = journal.GetOps(txn.Uid);
        var report = new DeploymentReport { TxnUid = txn.Uid };
        RunOps(txn, ops, report, progress, cancellationToken);
        Commit(txn, installationId, profileId, ops);
        return report;
    }

    /// <summary>Undoes every operation of a transaction that started, newest first.</summary>
    public void Rollback(string txnUid, IProgress<JobProgress>? progress = null)
    {
        journal.SetTxnState(txnUid, TxnStates.RollingBack);
        var ops = journal.GetOps(txnUid);
        var toUndo = ops.Where(o => o.State is OpStates.Started or OpStates.Done).OrderByDescending(o => o.Seq).ToList();

        // For each target path, the backup/quarantine op (if any) that had to move an existing file away
        // before a link/copy could be placed there.
        var displacements = ops
            .Where(o => o.Kind is OpKinds.Backup or OpKinds.Quarantine)
            .GroupBy(o => o.Target, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var batch = new List<OpRow>(BatchSize);
        var count = 0;
        foreach (var op in toUndo)
        {
            Undo(op, displacements);
            op.State = OpStates.Undone;
            batch.Add(op);
            count++;
            if (batch.Count >= BatchSize)
            {
                journal.UpdateOps(batch);
                batch.Clear();
                progress?.Report(new JobProgress("rollback", count, toUndo.Count));
            }
        }

        journal.UpdateOps(batch);
        journal.SetTxnState(txnUid, TxnStates.RolledBack);
    }

    private void RunOps(TxnRow txn, IReadOnlyList<OpRow> ops, DeploymentReport report, IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        var pending = ops.Where(o => o.State is OpStates.Pending or OpStates.Started).OrderBy(o => o.Seq).ToList();
        var possiblyPerformed = ops.Where(o => o.State == OpStates.Started).Select(o => o.Seq).ToHashSet(); // non-empty only on resume

        // Per target path the planner emits a short chain (e.g. backup → link, remove → restore). Because
        // "done" is group-committed, a resumed transaction may redo an op whose successor already ran;
        // the last op per path lets Perform recognise that case.
        var lastFileOp = ops
            .Where(o => o.Kind is not (OpKinds.Mkdir or OpKinds.Rmdir))
            .GroupBy(o => o.Target, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.MaxBy(o => o.Seq)!, StringComparer.OrdinalIgnoreCase);

        // Told as files are placed (not only per batch, or a small deploy with large files would seem stuck), about 200 times.
        var stage = txn.Kind == "purge" ? "purge" : "deploy";
        var done = 0;
        var step = Math.Max(1, pending.Count / 200);
        var gate = new Lock();
        if (pending.Count > 0)
        {
            progress?.Report(new JobProgress(stage, 0, pending.Count));
        }

        for (var start = 0; start < pending.Count; start += BatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = pending.Skip(start).Take(BatchSize).ToList();
            foreach (var op in batch)
            {
                op.State = OpStates.Started;
            }

            journal.UpdateOps(batch); // durable "may have happened" marker before touching the disk

            void Execute1(OpRow op)
            {
                _crash.Checkpoint("op-started", op.Seq);
                var skipped = !(possiblyPerformed.Contains(op.Seq) && SuccessorAlreadyApplied(op, lastFileOp)) && Perform(txn, op, report);
                op.State = skipped ? OpStates.Skipped : OpStates.Done;
                _crash.Checkpoint("op-performed", op.Seq);
                lock (gate) // in order, though files are placed in parallel
                {
                    if (++done % step == 0 || done == pending.Count)
                    {
                        progress?.Report(new JobProgress(stage, done, pending.Count));
                    }
                }
            }

            var i = 0;
            while (i < batch.Count)
            {
                if (!IsParallelSafe(batch[i]))
                {
                    Execute1(batch[i++]);
                    continue;
                }

                // A run of independent file ops (distinct targets, no ordering-sensitive kinds in between).
                var run = new List<OpRow>();
                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (i < batch.Count && IsParallelSafe(batch[i]) && targets.Add(batch[i].Target))
                {
                    run.Add(batch[i++]);
                }

                RunParallel(run, Execute1, cancellationToken);
            }

            journal.UpdateOps(batch);
        }
    }

    private static bool IsParallelSafe(OpRow op) => op.Kind is OpKinds.Link or OpKinds.Copy or OpKinds.Remove;

    private static readonly int Parallelism = Math.Clamp(Environment.ProcessorCount, 1, 8);

    private static void RunParallel(List<OpRow> run, Action<OpRow> execute, CancellationToken cancellationToken)
    {
        if (run.Count < 8 || Parallelism == 1)
        {
            foreach (var op in run)
            {
                execute(op);
            }

            return;
        }

        try
        {
            Parallel.ForEach(run, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken }, execute);
        }
        catch (AggregateException ex)
        {
            // Preserve crash semantics and surface the first real error unwrapped.
            var crash = ex.Flatten().InnerExceptions.OfType<SimulatedCrashException>().FirstOrDefault();
            if (crash is not null)
            {
                throw crash;
            }

            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.Flatten().InnerExceptions[0]).Throw();
        }
    }

    private void Commit(TxnRow txn, long installationId, long? profileId, IReadOnlyList<OpRow> ops)
    {
        _crash.Checkpoint("before-commit", -1);
        var delta = new ManifestDelta();
        foreach (var op in ops.Where(o => o.State == OpStates.Done))
        {
            switch (op.Kind)
            {
                case OpKinds.Link:
                case OpKinds.Copy:
                    delta.AddedFiles.Add(new DeployedFileRow(op.RootId, PathKeys.For(op.RelPath), op.RelPath,
                        op.Kind == OpKinds.Link ? Strategies.Hardlink : Strategies.Copy, op.StagingId!.Value, op.Hash!, op.Size ?? 0));
                    break;
                case OpKinds.Remove:
                case OpKinds.Quarantine when op.StagingId is not null:
                    delta.RemovedFiles.Add((op.RootId, PathKeys.For(op.RelPath)));
                    break;
                case OpKinds.Mkdir:
                    delta.AddedDirs.Add(new DeployedDirRow(op.RootId, PathKeys.For(op.RelPath), op.RelPath));
                    break;
                case OpKinds.Rmdir:
                    delta.RemovedDirs.Add((op.RootId, PathKeys.For(op.RelPath)));
                    break;
                case OpKinds.Backup:
                    delta.AddedBaselines.Add(new BaselineRow(op.RootId, PathKeys.For(op.RelPath), op.RelPath, op.Hash!, op.Size ?? 0));
                    break;
                case OpKinds.Restore:
                    delta.RemovedBaselines.Add((op.RootId, PathKeys.For(op.RelPath)));
                    break;
            }
        }

        library.CommitManifest(installationId, profileId, txn.Strategy, txn.Uid, delta);
        _crash.Checkpoint("after-library-commit", -1);
        journal.SetTxnState(txn.Uid, TxnStates.Committed);
    }

    /// <summary>
    /// True when <paramref name="op"/> (a remove/quarantine/backup) is followed in this transaction by another
    /// op on the same path whose result is already on disk, and everything <paramref name="op"/> had to preserve
    /// is durably preserved. Redoing <paramref name="op"/> would then act on the successor's file, so it is complete.
    /// </summary>
    private bool SuccessorAlreadyApplied(OpRow op, IReadOnlyDictionary<string, OpRow> lastFileOp)
    {
        if (op.Kind is not (OpKinds.Remove or OpKinds.Quarantine or OpKinds.Backup) ||
            !lastFileOp.TryGetValue(op.Target, out var last) || last.Seq <= op.Seq || !File.Exists(op.Target))
        {
            return false;
        }

        var preserved = op.Kind switch
        {
            OpKinds.Remove => true, // the removed content still lives in staging
            _ => op.Source is not null && File.Exists(op.Source), // backup blob / quarantined copy exists
        };
        if (!preserved)
        {
            return false;
        }

        // Content alone can't tell "successor ran" from "identical content was already there", so for
        // link/copy also require the matching link shape (hard link to staging vs. independent copy).
        return last.Kind switch
        {
            OpKinds.Link => platform.GetHardLinkCount(op.Target) >= 2 && Hashing.Equal(Hashing.Xxh128File(op.Target), last.Hash),
            OpKinds.Copy => platform.GetHardLinkCount(op.Target) == 1 && Hashing.Equal(Hashing.Xxh128File(op.Target), last.Hash),
            OpKinds.Restore => Hashing.Equal(Hashing.Sha256File(op.Target), last.Hash),
            _ => false,
        };
    }

    // ------------------------------------------------------------------ perform (idempotent)

    /// <returns>true if the operation was skipped (nothing to do by design).</returns>
    private bool Perform(TxnRow txn, OpRow op, DeploymentReport report)
    {
        switch (op.Kind)
        {
            case OpKinds.Mkdir:
                if (File.Exists(op.Target))
                {
                    throw new IOException($"Cannot create folder '{op.Target}': a file is in the way.");
                }

                Directory.CreateDirectory(op.Target);
                report.DirsCreated++;
                return false;

            case OpKinds.Rmdir:
                if (!Directory.Exists(op.Target))
                {
                    return false;
                }

                if (Directory.EnumerateFileSystemEntries(op.Target).Any())
                {
                    report.DirsKeptNotEmpty.Add(op.Target);
                    return true; // not ours to empty; stays tracked
                }

                Directory.Delete(op.Target);
                report.DirsRemoved++;
                return false;

            case OpKinds.Link:
            case OpKinds.Copy:
                PerformAdd(op, report);
                return false;

            case OpKinds.Remove:
                return PerformRemove(txn, op, report);

            case OpKinds.Quarantine:
                PerformQuarantine(op, report);
                return false;

            case OpKinds.Backup:
                return PerformBackup(txn, op, report);

            case OpKinds.Restore:
                PerformRestore(op, report);
                return false;

            default:
                throw new InvalidOperationException($"Unknown journal operation '{op.Kind}'.");
        }
    }

    private void PerformAdd(OpRow op, DeploymentReport report)
    {
        DeleteIfExists(op.Target + TempSuffix);
        if (File.Exists(op.Target))
        {
            if (Hashing.Equal(Hashing.Xxh128File(op.Target), op.Hash))
            {
                return; // already done (redo after crash)
            }

            throw new IOException($"Cannot deploy '{op.Target}': an unexpected file appeared there.");
        }

        var source = op.Source ?? throw new InvalidOperationException($"Operation {op.Seq} has no staging source.");
        if (!File.Exists(source))
        {
            throw new FileNotFoundException($"Staged file is missing: '{source}'. Run 'verify' to repair the staging store.", source);
        }

        if (op.Kind == OpKinds.Link)
        {
            if (platform.TryCreateHardLink(op.Target, source, out var reason))
            {
                lock (report)
                {
                    report.Linked++;
                }

                return;
            }

            // Record the fallback durably so the manifest reflects what is actually on disk.
            op.Kind = OpKinds.Copy;
            journal.UpdateOp(op);
            lock (report)
            {
                report.HardlinkFallbacks.Add($"{op.RootId}/{op.RelPath}: {reason}");
            }
        }

        CopyAtomically(source, op.Target);
        lock (report)
        {
            report.Copied++;
        }
    }

    private bool PerformRemove(TxnRow txn, OpRow op, DeploymentReport report)
    {
        if (!File.Exists(op.Target) || Hashing.Equal(Hashing.Xxh128File(op.Target), op.Hash))
        {
            if (File.Exists(op.Target))
            {
                DeleteFile(op.Target);
            }

            // (A missing file means a redo, or the user deleted it: nothing to do.)
            lock (report)
            {
                report.Removed++;
            }

            return false;
        }

        // Modified since deployment (by the game or the user): keep it, out of the way.
        op.Kind = OpKinds.Quarantine;
        op.Source = paths.QuarantinePath(txn.InstallationUid, txn.Uid, op.RootId, op.RelPath);
        journal.UpdateOp(op);
        PerformQuarantine(op, report);
        return false;
    }

    private static void PerformQuarantine(OpRow op, DeploymentReport report)
    {
        var destination = op.Source ?? throw new InvalidOperationException("Quarantine destination missing.");
        if (File.Exists(op.Target))
        {
            if (File.Exists(destination))
            {
                // Never overwrite a file we already preserved.
                throw new IOException($"Cannot move '{op.Target}' aside: '{destination}' already exists.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(op.Target, destination);
        }

        lock (report)
        {
            report.Quarantined.Add($"{op.RootId}/{op.RelPath} -> {destination}");
        }
    }

    private bool PerformBackup(TxnRow txn, OpRow op, DeploymentReport report)
    {
        if (!File.Exists(op.Target))
        {
            // Redo after the original was already moved, or it vanished before we got to it.
            return op.Source is null || !File.Exists(op.Source);
        }

        if (op.Source is not null && File.Exists(op.Source))
        {
            // Redo after the backup location was recorded: only the original itself may be deleted.
            if (!Hashing.Equal(Hashing.Sha256File(op.Target), op.Hash))
            {
                throw new IOException($"Cannot finish backing up '{op.Target}': the file there is not the recorded original.");
            }

            DeleteFile(op.Target);
            report.BackedUp++;
            return false;
        }

        var sha = Hashing.Sha256File(op.Target);
        var blob = paths.BaselineBlob(txn.InstallationUid, Hashing.Hex(sha));
        if (!File.Exists(blob))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
            CopyAtomically(op.Target, blob);
        }

        op.Hash = sha;
        op.Source = blob;
        op.Size = new FileInfo(op.Target).Length;
        journal.UpdateOp(op); // the backup location must be durable before the original is deleted
        DeleteFile(op.Target);
        report.BackedUp++;
        return false;
    }

    private void PerformRestore(OpRow op, DeploymentReport report)
    {
        DeleteIfExists(op.Target + TempSuffix);
        if (File.Exists(op.Target))
        {
            if (Hashing.Equal(Hashing.Sha256File(op.Target), op.Hash))
            {
                return;
            }

            throw new IOException($"Cannot restore original '{op.Target}': an unexpected file is there.");
        }

        var blob = op.Source ?? throw new InvalidOperationException("Restore source missing.");
        if (!File.Exists(blob))
        {
            throw new FileNotFoundException($"Backed-up original is missing: '{blob}'.", blob);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(op.Target)!);
        CopyAtomically(blob, op.Target);
        report.Restored++;
    }

    // ------------------------------------------------------------------ undo (tolerant)

    private void Undo(OpRow op, IReadOnlyDictionary<string, OpRow> displacements)
    {
        switch (op.Kind)
        {
            case OpKinds.Mkdir:
                if (Directory.Exists(op.Target) && !Directory.EnumerateFileSystemEntries(op.Target).Any())
                {
                    Directory.Delete(op.Target);
                }

                break;

            case OpKinds.Rmdir:
                Directory.CreateDirectory(op.Target);
                break;

            case OpKinds.Link:
            case OpKinds.Copy:
                DeleteIfExists(op.Target + TempSuffix);
                if (displacements.TryGetValue(op.Target, out var displaced) && displaced.Seq < op.Seq &&
                    !(displaced.Source is not null && File.Exists(displaced.Source)))
                {
                    // The file in the way was never moved out, so whatever is at the target is that file
                    // (even if its content happens to equal ours). Never delete it.
                    break;
                }

                if (File.Exists(op.Target) && Hashing.Equal(Hashing.Xxh128File(op.Target), op.Hash))
                {
                    DeleteFile(op.Target);
                }

                break;

            case OpKinds.Remove:
                if (!File.Exists(op.Target) && op.Source is not null && File.Exists(op.Source))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(op.Target)!);
                    // Stored copies are read-only; a writable source is a kept edit, which the game's own copy mustn't share.
                    if ((File.GetAttributes(op.Source) & FileAttributes.ReadOnly) == 0 || !platform.TryCreateHardLink(op.Target, op.Source, out _))
                    {
                        CopyAtomically(op.Source, op.Target);
                    }
                }

                break;

            case OpKinds.Quarantine:
                if (!File.Exists(op.Target) && op.Source is not null && File.Exists(op.Source))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(op.Target)!);
                    File.Move(op.Source, op.Target);
                }

                break;

            case OpKinds.Backup:
                if (!File.Exists(op.Target) && op.Source is not null && File.Exists(op.Source))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(op.Target)!);
                    CopyAtomically(op.Source, op.Target);
                }

                break;

            case OpKinds.Restore:
                DeleteIfExists(op.Target + TempSuffix);
                if (File.Exists(op.Target) && Hashing.Equal(Hashing.Sha256File(op.Target), op.Hash))
                {
                    DeleteFile(op.Target);
                }

                break;
        }
    }

    // ------------------------------------------------------------------ helpers

    private void CopyAtomically(string source, string target)
    {
        var temp = target + TempSuffix;
        DeleteIfExists(temp);
        File.Copy(source, temp);
        var attributes = File.GetAttributes(temp);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(temp, attributes & ~FileAttributes.ReadOnly);
        }

        File.Move(temp, target);
    }

    /// <summary>Deletes a deployed file; a hard link's removal leaves the read-only flag of ModIt's stored copy as it is.</summary>
    private void DeleteFile(string path) => platform.DeleteFileKeepingLinks(path);

    private void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            DeleteFile(path);
        }
    }
}
