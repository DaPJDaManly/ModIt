using ModIt.Storage;

namespace ModIt.Storage.Tests;

public sealed class MigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modit-tests", "storage-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(DatabaseKind.Library, "profiles")]
    [InlineData(DatabaseKind.Journal, "ops")]
    public void FreshDatabase_IsMigrated_AndSecondRunIsNoOp(DatabaseKind kind, string expectedTable)
    {
        var db = new SqliteDatabase(Path.Combine(_dir, $"{kind}.db"), kind);

        Assert.True(db.Migrate("test") >= 1);
        Assert.Equal(0, db.Migrate("test"));

        using var c = db.Open();
        Assert.Equal(1L, c.Scalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$n;", ("$n", expectedTable)));
        Assert.Equal("wal", c.Scalar<string>("PRAGMA journal_mode;"));
        Assert.Equal(1L, c.Scalar<long>("PRAGMA foreign_keys;"));
    }

    [Fact]
    public void JournalDatabase_UsesFullSynchronous()
    {
        var db = new SqliteDatabase(Path.Combine(_dir, "journal.db"), DatabaseKind.Journal);
        db.Migrate("test");
        using var c = db.Open();
        Assert.Equal(2L, c.Scalar<long>("PRAGMA synchronous;")); // 2 = FULL
    }

    [Fact]
    public void DatabaseFromNewerVersion_IsRefused()
    {
        var db = new SqliteDatabase(Path.Combine(_dir, "lib.db"), DatabaseKind.Library);
        db.Migrate("test");
        using (var c = db.Open())
        {
            c.Execute("INSERT INTO schema_migrations(version, applied_at, app_version) VALUES (9999, 0, 'future');");
        }

        var ex = Assert.Throws<InvalidOperationException>(() => db.Migrate("test"));
        Assert.Contains("newer", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProfileOrder_RewriteKeepsPrioritiesUniqueAndDense()
    {
        var db = new SqliteDatabase(Path.Combine(_dir, "lib.db"), DatabaseKind.Library);
        db.Migrate("test");
        var repo = new LibraryRepository(db);
        var store = repo.EnsureStore(_dir, "VOL");
        var game = repo.InsertGame("g", "test", "G", "{}");
        var inst = repo.InsertInstallation(game.Id, _dir, "{}", null, null, null);
        var profile = repo.InsertProfile(inst.Id, "p", "copy");
        var archive = repo.InsertArchive([1, 2, 3], 3, "a.zip", store.Id, "local", "{}", "import");

        var modIds = new List<long>();
        for (var i = 0; i < 4; i++)
        {
            var mod = repo.GetOrCreateMod(game.Id, $"m{i}", null);
            var version = repo.GetOrCreateModVersion(mod.Id, "1", archive.Id);
            var staging = repo.InsertStaging(Ids.New(), version.Id, archive.Id, store.Id, [(byte)i], "{}", []);
            repo.UpsertProfileMod(profile.Id, mod.Id, staging.Id, true);
            modIds.Add(mod.Id);
        }

        var reversed = Enumerable.Reverse(modIds).ToList();
        repo.SetProfileModOrder(profile.Id, reversed);

        var rows = repo.ListProfileMods(profile.Id);
        Assert.Equal(reversed, rows.Select(r => r.ModId));
        Assert.Equal([0L, 1L, 2L, 3L], rows.Select(r => r.Priority));

        repo.RemoveProfileMod(profile.Id, reversed[1]);
        Assert.Equal([0L, 1L, 2L], repo.ListProfileMods(profile.Id).Select(r => r.Priority));
    }
}
