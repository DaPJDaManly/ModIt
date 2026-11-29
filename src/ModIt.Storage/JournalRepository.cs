using Microsoft.Data.Sqlite;

namespace ModIt.Storage;

public static class TxnStates
{
    public const string Running = "running";
    public const string Committed = "committed";
    public const string RollingBack = "rolling-back";
    public const string RolledBack = "rolled-back";
}

public static class OpStates
{
    public const string Pending = "pending";
    public const string Started = "started";
    public const string Done = "done";
    public const string Skipped = "skipped";
    public const string Undone = "undone";
}

public sealed record TxnRow(string Uid, string InstallationUid, string? ProfileUid, string Kind, string State, string Strategy, long CreatedAt, long? FinishedAt);

/// <summary>One journaled file-system operation. Mutable fields are updated as execution learns facts (e.g. a backup's hash).</summary>
public sealed class OpRow
{
    public required string TxnUid { get; init; }

    public required int Seq { get; init; }

    public required string Kind { get; set; }

    public required string Target { get; init; }

    public string? Source { get; set; }

    public required string RootId { get; init; }

    public required string RelPath { get; init; }

    public long? StagingId { get; init; }

    public byte[]? Hash { get; set; }

    public long? Size { get; set; }

    public string State { get; set; } = OpStates.Pending;

    public string? Error { get; set; }
}

/// <summary>Write-ahead journal (journal.db, synchronous=FULL). Every state change is durable before the next file operation.</summary>
public sealed class JournalRepository(SqliteDatabase db)
{
    public SqliteDatabase Database { get; } = db;

    public void BeginTxn(TxnRow txn, IReadOnlyList<OpRow> ops, string appVersion)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        c.Execute(
            "INSERT INTO txns(uid, installation_uid, profile_uid, kind, state, strategy, created_at, app_version) VALUES ($u, $i, $p, $k, $s, $st, $t, $a);",
            tx, ("$u", txn.Uid), ("$i", txn.InstallationUid), ("$p", txn.ProfileUid), ("$k", txn.Kind), ("$s", txn.State), ("$st", txn.Strategy), ("$t", txn.CreatedAt), ("$a", appVersion));

        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "INSERT INTO ops(txn_uid, seq, kind, target, source, root_id, rel_path, staging_id, hash, size, state) " +
            "VALUES ($u, $q, $k, $t, $s, $r, $p, $sid, $h, $z, $st);";
        var pU = cmd.Parameters.Add("$u", SqliteType.Text);
        var pQ = cmd.Parameters.Add("$q", SqliteType.Integer);
        var pK = cmd.Parameters.Add("$k", SqliteType.Text);
        var pT = cmd.Parameters.Add("$t", SqliteType.Text);
        var pS = cmd.Parameters.Add("$s", SqliteType.Text);
        var pR = cmd.Parameters.Add("$r", SqliteType.Text);
        var pP = cmd.Parameters.Add("$p", SqliteType.Text);
        var pSid = cmd.Parameters.Add("$sid", SqliteType.Integer);
        var pH = cmd.Parameters.Add("$h", SqliteType.Blob);
        var pZ = cmd.Parameters.Add("$z", SqliteType.Integer);
        var pSt = cmd.Parameters.Add("$st", SqliteType.Text);
        cmd.Prepare();
        foreach (var op in ops)
        {
            pU.Value = txn.Uid;
            pQ.Value = op.Seq;
            pK.Value = op.Kind;
            pT.Value = op.Target;
            pS.Value = (object?)op.Source ?? DBNull.Value;
            pR.Value = op.RootId;
            pP.Value = op.RelPath;
            pSid.Value = (object?)op.StagingId ?? DBNull.Value;
            pH.Value = (object?)op.Hash ?? DBNull.Value;
            pZ.Value = (object?)op.Size ?? DBNull.Value;
            pSt.Value = op.State;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public void UpdateOp(OpRow op)
    {
        using var c = Database.Open();
        c.Execute(
            "UPDATE ops SET kind = $k, source = $s, hash = $h, size = $z, state = $st, error = $e WHERE txn_uid = $u AND seq = $q;",
            ("$k", op.Kind), ("$s", op.Source), ("$h", op.Hash), ("$z", op.Size), ("$st", op.State), ("$e", op.Error), ("$u", op.TxnUid), ("$q", op.Seq));
    }

    /// <summary>Durably updates several ops in one transaction (group commit: one fsync for the batch).</summary>
    public void UpdateOps(IReadOnlyList<OpRow> ops)
    {
        if (ops.Count == 0)
        {
            return;
        }

        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE ops SET kind = $k, source = $s, hash = $h, size = $z, state = $st, error = $e WHERE txn_uid = $u AND seq = $q;";
        var pK = cmd.Parameters.Add("$k", SqliteType.Text);
        var pS = cmd.Parameters.Add("$s", SqliteType.Text);
        var pH = cmd.Parameters.Add("$h", SqliteType.Blob);
        var pZ = cmd.Parameters.Add("$z", SqliteType.Integer);
        var pSt = cmd.Parameters.Add("$st", SqliteType.Text);
        var pE = cmd.Parameters.Add("$e", SqliteType.Text);
        var pU = cmd.Parameters.Add("$u", SqliteType.Text);
        var pQ = cmd.Parameters.Add("$q", SqliteType.Integer);
        cmd.Prepare();
        foreach (var op in ops)
        {
            pK.Value = op.Kind;
            pS.Value = (object?)op.Source ?? DBNull.Value;
            pH.Value = (object?)op.Hash ?? DBNull.Value;
            pZ.Value = (object?)op.Size ?? DBNull.Value;
            pSt.Value = op.State;
            pE.Value = (object?)op.Error ?? DBNull.Value;
            pU.Value = op.TxnUid;
            pQ.Value = op.Seq;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public void SetTxnState(string txnUid, string state)
    {
        using var c = Database.Open();
        var finished = state is TxnStates.Committed or TxnStates.RolledBack ? (object)Clock.NowMs() : DBNull.Value;
        c.Execute("UPDATE txns SET state = $s, finished_at = $f WHERE uid = $u;", ("$s", state), ("$f", finished), ("$u", txnUid));
    }

    public List<TxnRow> ListUnfinished(string? installationUid = null)
    {
        using var c = Database.Open();
        return c.Query(
            TxnSelect + " WHERE state IN ('running','rolling-back') AND ($i IS NULL OR installation_uid = $i) ORDER BY created_at;",
            MapTxn, ("$i", installationUid));
    }

    public TxnRow? FindTxn(string uid)
    {
        using var c = Database.Open();
        return c.Query(TxnSelect + " WHERE uid = $u;", MapTxn, ("$u", uid)).SingleOrDefault();
    }

    public List<TxnRow> ListRecent(string installationUid, int limit)
    {
        using var c = Database.Open();
        return c.Query(TxnSelect + " WHERE installation_uid = $i ORDER BY created_at DESC LIMIT $l;", MapTxn, ("$i", installationUid), ("$l", limit));
    }

    public List<OpRow> GetOps(string txnUid)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT txn_uid, seq, kind, target, source, root_id, rel_path, staging_id, hash, size, state, error FROM ops WHERE txn_uid = $u ORDER BY seq;",
            r => new OpRow
            {
                TxnUid = r.GetString(0),
                Seq = r.GetInt32(1),
                Kind = r.GetString(2),
                Target = r.GetString(3),
                Source = r.GetStringOrNull(4),
                RootId = r.GetString(5),
                RelPath = r.GetString(6),
                StagingId = r.GetInt64OrNull(7),
                Hash = r.GetBytesOrNull(8),
                Size = r.GetInt64OrNull(9),
                State = r.GetString(10),
                Error = r.GetStringOrNull(11),
            },
            ("$u", txnUid));
    }

    private const string TxnSelect = "SELECT uid, installation_uid, profile_uid, kind, state, strategy, created_at, finished_at FROM txns";

    private static TxnRow MapTxn(SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetStringOrNull(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt64(6), r.GetInt64OrNull(7));
}
