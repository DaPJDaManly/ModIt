using System.Reflection;
using Microsoft.Data.Sqlite;

namespace ModIt.Storage;

public enum DatabaseKind
{
    Library,
    Journal,
}

/// <summary>
/// One SQLite database file. Opens pooled connections with ModIt's pragmas and applies embedded
/// migrations on first use.
/// </summary>
public sealed class SqliteDatabase
{
    private readonly string _connectionString;
    private readonly bool _fullSync;

    public SqliteDatabase(string path, DatabaseKind kind)
    {
        Path = System.IO.Path.GetFullPath(path);
        Kind = kind;
        _fullSync = kind == DatabaseKind.Journal;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    public string Path { get; }

    public DatabaseKind Kind { get; }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        connection.Execute(
            "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; " +
            (_fullSync ? "PRAGMA synchronous=FULL;" : "PRAGMA synchronous=NORMAL;"));
        return connection;
    }

    /// <summary>Applies pending migrations. Returns the number applied.</summary>
    public int Migrate(string appVersion) => MigrationRunner.Apply(this, appVersion);

    /// <summary>Releases pooled connections (needed before copying/deleting the file, and in tests).</summary>
    public static void ClearAllPools() => SqliteConnection.ClearAllPools();
}

internal static class MigrationRunner
{
    public static int Apply(SqliteDatabase db, string appVersion)
    {
        var migrations = LoadMigrations(db.Kind);
        using var connection = db.Open();
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER PRIMARY KEY, applied_at INTEGER NOT NULL, app_version TEXT NOT NULL);");

        var current = connection.Scalar<long?>("SELECT MAX(version) FROM schema_migrations;") ?? 0;
        var latest = migrations.Count == 0 ? 0 : migrations[^1].Version;

        if (current > latest)
        {
            throw new InvalidOperationException(
                $"Database '{db.Path}' has schema version {current}, newer than this ModIt build supports ({latest}). " +
                "Refusing to open it to avoid data loss; please update ModIt.");
        }

        var pending = migrations.Where(m => m.Version > current).ToList();
        if (pending.Count == 0)
        {
            return 0;
        }

        if (current > 0)
        {
            // Back up before upgrading an existing database (SQLite online backup API, consistent under WAL).
            var backupPath = $"{db.Path}.bak-v{current}";
            using var backup = new SqliteConnection($"Data Source={backupPath};Pooling=False");
            backup.Open();
            connection.BackupDatabase(backup);
        }

        using var tx = connection.BeginTransaction();
        foreach (var migration in pending)
        {
            connection.Execute(migration.Sql, transaction: tx);
            connection.Execute(
                "INSERT INTO schema_migrations(version, applied_at, app_version) VALUES ($v, $t, $a);",
                tx,
                ("$v", migration.Version),
                ("$t", Clock.NowMs()),
                ("$a", appVersion));
        }

        tx.Commit();
        return pending.Count;
    }

    private static List<(long Version, string Sql)> LoadMigrations(DatabaseKind kind)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var prefix = $"ModIt.Storage.Migrations.{kind}";
        var result = new List<(long, string)>();

        foreach (var name in assembly.GetManifestResourceNames())
        {
            // Resource names look like "ModIt.Storage.Migrations.Library\0001_initial.sql" or with '/' or '.'.
            var normalized = name.Replace('\\', '.').Replace('/', '.');
            if (!normalized.StartsWith(prefix + ".", StringComparison.Ordinal) || !normalized.EndsWith(".sql", StringComparison.Ordinal))
            {
                continue;
            }

            var file = normalized[(prefix.Length + 1)..];
            var digits = new string(file.TakeWhile(char.IsDigit).ToArray());
            if (digits.Length == 0)
            {
                throw new InvalidOperationException($"Migration resource '{name}' must start with a version number.");
            }

            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            result.Add((long.Parse(digits, System.Globalization.CultureInfo.InvariantCulture), reader.ReadToEnd()));
        }

        result.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        for (var i = 1; i < result.Count; i++)
        {
            if (result[i].Item1 == result[i - 1].Item1)
            {
                throw new InvalidOperationException($"Duplicate migration version {result[i].Item1} for {kind}.");
            }
        }

        return result;
    }
}

public static class Clock
{
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
