using ModIt.Storage;

namespace ModIt.Installation;

public enum RecoveryMode
{
    /// <summary>Undo everything the interrupted transaction did (default, safest).</summary>
    Rollback,

    /// <summary>Finish the interrupted transaction.</summary>
    Resume,
}

public sealed record RecoveryOutcome(string TxnUid, string Action);

/// <summary>Finds transactions interrupted by a crash or power loss and brings the game back to a consistent state.</summary>
public sealed class RecoveryService(JournalRepository journal, LibraryRepository library, DeploymentExecutor executor)
{
    public IReadOnlyList<TxnRow> FindInterrupted(string? installationUid = null) => journal.ListUnfinished(installationUid);

    public RecoveryOutcome Recover(TxnRow txn, RecoveryMode mode, IProgress<JobProgress>? progress = null)
    {
        var installation = library.FindInstallationByUid(txn.InstallationUid)
            ?? throw new InvalidOperationException($"Transaction {txn.Uid} refers to an unknown installation {txn.InstallationUid}.");

        // If the manifest already points at this transaction, the crash happened after the library commit.
        var deployment = library.FindDeployment(installation.Id);
        if (deployment?.JournalTxnUid == txn.Uid)
        {
            journal.SetTxnState(txn.Uid, TxnStates.Committed);
            return new RecoveryOutcome(txn.Uid, "already committed; journal updated");
        }

        if (txn.State == TxnStates.RollingBack || mode == RecoveryMode.Rollback)
        {
            executor.Rollback(txn.Uid, progress);
            return new RecoveryOutcome(txn.Uid, "rolled back");
        }

        long? profileId = null;
        if (txn.ProfileUid is not null)
        {
            profileId = library.FindProfileByUid(txn.ProfileUid)?.Id;
        }

        try
        {
            executor.Resume(txn, installation.Id, profileId, progress);
        }
        catch (Exception ex) when (ex is not SimulatedCrashException)
        {
            executor.Rollback(txn.Uid, progress);
            throw new DeploymentFailedException($"Resuming failed ({ex.Message}); the transaction was rolled back instead.", ex);
        }

        return new RecoveryOutcome(txn.Uid, "resumed and committed");
    }
}
