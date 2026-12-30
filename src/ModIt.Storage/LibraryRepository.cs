using Microsoft.Data.Sqlite;

namespace ModIt.Storage;

/// <summary>Explicit-SQL access to the library database (modit.db).</summary>
public sealed class LibraryRepository(SqliteDatabase db)
{
    public SqliteDatabase Database { get; } = db;

    // ---------------------------------------------------------------- stores

    public StoreRow EnsureStore(string rootPath, string volumeId)
    {
        using var c = Database.Open();
        c.Execute(
            "INSERT INTO stores(root_path, volume_id, created_at) VALUES ($p, $v, $t) ON CONFLICT(root_path) DO NOTHING;",
            ("$p", rootPath), ("$v", volumeId), ("$t", Clock.NowMs()));
        return c.Query("SELECT id, root_path, volume_id FROM stores WHERE root_path = $p;", MapStore, ("$p", rootPath)).Single();
    }

    public StoreRow GetStore(long id)
    {
        using var c = Database.Open();
        return c.Query("SELECT id, root_path, volume_id FROM stores WHERE id = $id;", MapStore, ("$id", id)).Single();
    }

    private static StoreRow MapStore(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2));

    // ---------------------------------------------------------------- games & installations

    public GameRow InsertGame(string gameId, string pluginId, string displayName, string definitionJson)
    {
        using var c = Database.Open();
        c.Execute(
            "INSERT INTO games(game_id, plugin_id, display_name, definition_json, added_at) VALUES ($g, $p, $d, $j, $t);",
            ("$g", gameId), ("$p", pluginId), ("$d", displayName), ("$j", definitionJson), ("$t", Clock.NowMs()));
        return FindGame(c, gameId)!;
    }

    /// <summary>A notable thing that happened, for activity feeds: Kind is "game", "mod", "deploy", "modlist-authored" or "modlist-imported".</summary>
    public sealed record ActivityRow(string Kind, string GameName, string Subject, long At);

    /// <summary>Most recent first: games added, mod versions installed, profiles deployed, modlists saved or imported.</summary>
    public List<ActivityRow> RecentActivity(int limit)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT kind, game, subject, at FROM (" +
            " SELECT 'game' AS kind, display_name AS game, '' AS subject, added_at AS at FROM games" +
            " UNION ALL SELECT 'mod', g.display_name, m.name || ' ' || v.version, v.created_at FROM mod_versions v" +
            "   JOIN mods m ON m.id = v.mod_id JOIN games g ON g.id = m.game_id WHERE m.name NOT LIKE '[%'" +
            " UNION ALL SELECT 'deploy', g.display_name, p.name, p.last_deployed_at FROM profiles p" +
            "   JOIN game_installations i ON i.id = p.installation_id JOIN games g ON g.id = i.game_id WHERE p.last_deployed_at IS NOT NULL" +
            " UNION ALL SELECT 'modlist-' || l.origin, l.game_key, l.name, r.added_at FROM modlist_revisions r JOIN modlists l ON l.id = r.modlist_id" +
            ") ORDER BY at DESC LIMIT $n;",
            r => new ActivityRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3)), ("$n", limit));
    }

    /// <summary>When each game was last touched (added, a mod installed, or a profile deployed), keyed by game row id.</summary>
    public Dictionary<long, long> LastActivityByGame()
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT game_id, MAX(at) FROM (" +
            " SELECT id AS game_id, added_at AS at FROM games" +
            " UNION ALL SELECT m.game_id, v.created_at FROM mod_versions v JOIN mods m ON m.id = v.mod_id" +
            " UNION ALL SELECT i.game_id, p.last_deployed_at FROM profiles p JOIN game_installations i ON i.id = p.installation_id WHERE p.last_deployed_at IS NOT NULL" +
            ") GROUP BY game_id;",
            r => (r.GetInt64(0), r.GetInt64(1))).ToDictionary(x => x.Item1, x => x.Item2);
    }

    /// <summary>Staged mods in a profile that place any file under a folder (path key prefix, e.g. "resourcepacks/").</summary>
    public HashSet<long> StagingsWithPathPrefix(long profileId, string pathKeyPrefix)
    {
        using var c = Database.Open();
        var like = pathKeyPrefix.ToLowerInvariant().Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
        return c.Query(
            "SELECT DISTINCT f.staging_id FROM staging_files f JOIN profile_mods pm ON pm.staging_id = f.staging_id " +
            "WHERE pm.profile_id = $p AND f.path_key LIKE $like ESCAPE '\\';",
            r => r.GetInt64(0), ("$p", profileId), ("$like", like)).ToHashSet();
    }

    /// <summary>Whether a stored mod version has this file.</summary>
    public bool HasStagingFile(long stagingId, string rootId, string relPath)
    {
        using var c = Database.Open();
        return c.Query("SELECT 1 FROM staging_files WHERE staging_id = $s AND root_id = $r AND path_key = $k;", r => r.GetInt64(0),
            ("$s", stagingId), ("$r", rootId), ("$k", relPath.ToLowerInvariant())).Count > 0;
    }

    /// <summary>The newest stored mod version of a game that has this file (e.g. a program), if any.</summary>
    public (string Name, string Version)? FindModWithFile(long gameId, string rootId, string relPath)
    {
        using var c = Database.Open();
        var found = c.Query(
            "SELECT m.name, v.version FROM staging_files f JOIN stagings s ON s.id = f.staging_id JOIN mod_versions v ON v.id = s.mod_version_id " +
            "JOIN mods m ON m.id = v.mod_id WHERE m.game_id = $g AND f.root_id = $r AND f.path_key = $k AND s.state = 'ready' ORDER BY s.created_at DESC, s.id DESC LIMIT 1;",
            r => (r.GetString(0), r.GetString(1)), ("$g", gameId), ("$r", rootId), ("$k", relPath.ToLowerInvariant()));
        return found.Count > 0 ? found[0] : null;
    }

    public void UpdateGameDefinition(long gameDbId, string definitionJson)
    {
        using var c = Database.Open();
        c.Execute("UPDATE games SET definition_json = $j WHERE id = $id;", ("$j", definitionJson), ("$id", gameDbId));
    }

    public GameRow? FindGame(string gameId)
    {
        using var c = Database.Open();
        return FindGame(c, gameId);
    }

    public GameRow GetGame(long id)
    {
        using var c = Database.Open();
        return c.Query(GameSelect + " WHERE id = $id;", MapGame, ("$id", id)).Single();
    }

    public List<GameRow> ListGames()
    {
        using var c = Database.Open();
        return c.Query(GameSelect + " ORDER BY display_name;", MapGame);
    }

    private const string GameSelect = "SELECT id, game_id, plugin_id, display_name, definition_json, added_at FROM games";

    private static GameRow? FindGame(SqliteConnection c, string gameId) =>
        c.Query(GameSelect + " WHERE game_id = $g;", MapGame, ("$g", gameId)).SingleOrDefault();

    private static GameRow MapGame(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5));

    public InstallationRow InsertInstallation(long gameId, string rootPath, string rootsJson, string? store, string? storeRef, string? gameVersion)
    {
        using var c = Database.Open();
        var uid = Ids.New();
        c.Execute(
            "INSERT INTO game_installations(uid, game_id, root_path, roots_json, store, store_ref, game_version, detected_at) " +
            "VALUES ($u, $g, $r, $j, $s, $sr, $v, $t);",
            ("$u", uid), ("$g", gameId), ("$r", rootPath), ("$j", rootsJson), ("$s", store), ("$sr", storeRef), ("$v", gameVersion), ("$t", Clock.NowMs()));
        return c.Query(InstallationSelect + " WHERE uid = $u;", MapInstallation, ("$u", uid)).Single();
    }

    /// <summary>An installation's folder and roots after its folder moved (e.g. into ModIt's Games layout).</summary>
    public void UpdateInstallationPaths(long id, string rootPath, string rootsJson)
    {
        using var c = Database.Open();
        c.Execute("UPDATE game_installations SET root_path = $r, roots_json = $j WHERE id = $id;", ("$r", rootPath), ("$j", rootsJson), ("$id", id));
    }

    /// <summary>Points an installation's deploy roots somewhere else (e.g. a modlist's own copy of the game folder).</summary>
    public void UpdateInstallationRoots(long id, string rootsJson)
    {
        using var c = Database.Open();
        c.Execute("UPDATE game_installations SET roots_json = $j WHERE id = $id;", ("$j", rootsJson), ("$id", id));
    }

    public List<InstallationRow> ListInstallations(long gameId)
    {
        using var c = Database.Open();
        return c.Query(InstallationSelect + " WHERE game_id = $g ORDER BY id;", MapInstallation, ("$g", gameId));
    }

    public InstallationRow GetInstallation(long id)
    {
        using var c = Database.Open();
        return c.Query(InstallationSelect + " WHERE id = $id;", MapInstallation, ("$id", id)).Single();
    }

    public InstallationRow? FindInstallationByUid(string uid)
    {
        using var c = Database.Open();
        return c.Query(InstallationSelect + " WHERE uid = $u;", MapInstallation, ("$u", uid)).SingleOrDefault();
    }

    private const string InstallationSelect =
        "SELECT id, uid, game_id, root_path, roots_json, store, store_ref, game_version, detected_at FROM game_installations";

    private static InstallationRow MapInstallation(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetString(4),
        r.GetStringOrNull(5), r.GetStringOrNull(6), r.GetStringOrNull(7), r.GetInt64(8));

    // ---------------------------------------------------------------- archives

    /// <summary>The newest archive's id (0 when there are none), to tell later which archives a job added.</summary>
    public long LatestArchiveId()
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        return c.Scalar<long?>("SELECT MAX(id) FROM archives;", tx) ?? 0;
    }

    /// <summary>
    /// Removes the records of archives added after <paramref name="afterId"/> that nothing uses any more (no mod version
    /// or staged copy), e.g. what a cancelled import downloaded. Returns their SHA-256 hashes, for deleting the files.
    /// </summary>
    public List<byte[]> DeleteUnusedArchivesAfter(long afterId)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        const string unused = "id > $a AND id NOT IN (SELECT archive_id FROM stagings) AND id NOT IN (SELECT archive_id FROM mod_version_archives)";
        var hashes = c.Query($"SELECT sha256 FROM archives WHERE {unused};", r => (byte[])r.GetValue(0), tx, ("$a", afterId));
        c.Execute($"DELETE FROM archive_provenance WHERE archive_id IN (SELECT id FROM archives WHERE {unused});", tx, ("$a", afterId));
        c.Execute($"DELETE FROM archives WHERE {unused};", tx, ("$a", afterId));
        tx.Commit();
        return hashes;
    }

    public ArchiveRow? FindArchive(byte[] sha256)
    {
        using var c = Database.Open();
        return c.Query(ArchiveSelect + " WHERE sha256 = $h;", MapArchive, ("$h", sha256)).SingleOrDefault();
    }

    public ArchiveRow GetArchive(long id)
    {
        using var c = Database.Open();
        return c.Query(ArchiveSelect + " WHERE id = $id;", MapArchive, ("$id", id)).Single();
    }

    public ArchiveRow InsertArchive(byte[] sha256, long size, string fileName, long storeId, string source, string sourceRef, string method)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        c.Execute(
            "INSERT INTO archives(sha256, size, file_name, store_id, added_at) VALUES ($h, $s, $n, $st, $t) ON CONFLICT(sha256) DO NOTHING;",
            tx, ("$h", sha256), ("$s", size), ("$n", fileName), ("$st", storeId), ("$t", Clock.NowMs()));
        var row = c.Query(ArchiveSelect + " WHERE sha256 = $h;", MapArchive, tx, ("$h", sha256)).Single();
        c.Execute(
            "INSERT INTO archive_provenance(archive_id, source, source_ref, method, obtained_at) VALUES ($a, $s, $r, $m, $t);",
            tx, ("$a", row.Id), ("$s", source), ("$r", sourceRef), ("$m", method), ("$t", Clock.NowMs()));
        tx.Commit();
        return row;
    }

    private const string ArchiveSelect = "SELECT id, sha256, size, file_name, store_id, quarantined FROM archives";

    private static ArchiveRow MapArchive(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetBytes(1), r.GetInt64(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5) != 0);

    // ---------------------------------------------------------------- mods

    public ModRow GetOrCreateMod(long gameId, string name, string? author)
    {
        using var c = Database.Open();
        c.Execute(
            "INSERT INTO mods(uid, game_id, name, author, created_at) VALUES ($u, $g, $n, $a, $t) ON CONFLICT(game_id, name) DO NOTHING;",
            ("$u", Ids.New()), ("$g", gameId), ("$n", name), ("$a", author), ("$t", Clock.NowMs()));
        return c.Query(ModSelect + " WHERE game_id = $g AND name = $n;", MapMod, ("$g", gameId), ("$n", name)).Single();
    }

    public ModRow? FindMod(long gameId, string nameOrUid)
    {
        using var c = Database.Open();
        return c.Query(ModSelect + " WHERE game_id = $g AND (name = $n OR uid = $n);", MapMod, ("$g", gameId), ("$n", nameOrUid)).SingleOrDefault();
    }

    public List<ModRow> ListMods(long gameId)
    {
        using var c = Database.Open();
        return c.Query(ModSelect + " WHERE game_id = $g ORDER BY name;", MapMod, ("$g", gameId));
    }

    private const string ModSelect = "SELECT id, uid, game_id, name, author, created_at FROM mods";

    private static ModRow MapMod(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetStringOrNull(4), r.GetInt64(5));

    public ModVersionRow GetOrCreateModVersion(long modId, string version, long archiveId)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        c.Execute(
            "INSERT INTO mod_versions(mod_id, version, created_at) VALUES ($m, $v, $t) ON CONFLICT(mod_id, version) DO NOTHING;",
            tx, ("$m", modId), ("$v", version), ("$t", Clock.NowMs()));
        var row = c.Query(
            "SELECT id, mod_id, version, metadata FROM mod_versions WHERE mod_id = $m AND version = $v;",
            r => new ModVersionRow(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetStringOrNull(3)),
            tx, ("$m", modId), ("$v", version)).Single();
        c.Execute(
            "INSERT INTO mod_version_archives(mod_version_id, archive_id) VALUES ($mv, $a) ON CONFLICT DO NOTHING;",
            tx, ("$mv", row.Id), ("$a", archiveId));
        tx.Commit();
        return row;
    }

    /// <summary>Stores a mod version's metadata (a JSON object, e.g. what it requires).</summary>
    public void SetModVersionMetadata(long modId, string version, string? metadataJson)
    {
        using var c = Database.Open();
        c.Execute("UPDATE mod_versions SET metadata = $md WHERE mod_id = $m AND version = $v;", ("$md", (object?)metadataJson ?? DBNull.Value), ("$m", modId), ("$v", version));
    }

    public List<ModVersionRow> ListModVersions(long modId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT id, mod_id, version, metadata FROM mod_versions WHERE mod_id = $m ORDER BY id;",
            r => new ModVersionRow(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetStringOrNull(3)),
            ("$m", modId));
    }

    // ---------------------------------------------------------------- stagings

    public StagingRow? FindStaging(long modVersionId, byte[] planHash, long storeId)
    {
        using var c = Database.Open();
        return c.Query(
            StagingSelect + " WHERE mod_version_id = $mv AND plan_hash = $p AND store_id = $s;",
            MapStaging, ("$mv", modVersionId), ("$p", planHash), ("$s", storeId)).SingleOrDefault();
    }

    public StagingRow GetStaging(long id)
    {
        using var c = Database.Open();
        return c.Query(StagingSelect + " WHERE id = $id;", MapStaging, ("$id", id)).Single();
    }

    public List<StagingRow> ListStagings()
    {
        using var c = Database.Open();
        return c.Query(StagingSelect + " ORDER BY id;", MapStaging);
    }

    public List<StagingRow> ListStagingsForMod(long modId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT s.id, s.uid, s.mod_version_id, s.archive_id, s.store_id, s.plan_hash, s.plan_json, s.file_count, s.total_size, s.state " +
            "FROM stagings s JOIN mod_versions v ON v.id = s.mod_version_id WHERE v.mod_id = $m ORDER BY s.id;",
            MapStaging, ("$m", modId));
    }

    public StagingRow InsertStaging(string uid, long modVersionId, long archiveId, long storeId, byte[] planHash, string planJson, IReadOnlyList<StagingFileRow> files)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        c.Execute(
            "INSERT INTO stagings(uid, mod_version_id, archive_id, store_id, plan_hash, plan_json, file_count, total_size, created_at) " +
            "VALUES ($u, $mv, $a, $s, $p, $j, $fc, $ts, $t);",
            tx, ("$u", uid), ("$mv", modVersionId), ("$a", archiveId), ("$s", storeId), ("$p", planHash), ("$j", planJson),
            ("$fc", files.Count), ("$ts", files.Sum(f => f.Size)), ("$t", Clock.NowMs()));
        var id = c.Scalar<long>("SELECT id FROM stagings WHERE uid = $u;", tx, ("$u", uid));
        InsertStagingFiles(c, tx, id, files);
        tx.Commit();
        return GetStaging(id);
    }

    public void SetStagingState(long stagingId, string state)
    {
        using var c = Database.Open();
        c.Execute("UPDATE stagings SET state = $s WHERE id = $id;", ("$s", state), ("$id", stagingId));
    }

    public List<StagingFileRow> GetStagingFiles(long stagingId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT staging_id, root_id, path_key, rel_path, size, xxh128 FROM staging_files WHERE staging_id = $s ORDER BY root_id, path_key;",
            MapStagingFile, ("$s", stagingId));
    }

    private static void InsertStagingFiles(SqliteConnection c, SqliteTransaction tx, long stagingId, IReadOnlyList<StagingFileRow> files)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO staging_files(staging_id, root_id, path_key, rel_path, size, xxh128) VALUES ($s, $r, $k, $p, $z, $h);";
        var ps = cmd.Parameters;
        var pS = ps.Add("$s", SqliteType.Integer);
        var pR = ps.Add("$r", SqliteType.Text);
        var pK = ps.Add("$k", SqliteType.Text);
        var pP = ps.Add("$p", SqliteType.Text);
        var pZ = ps.Add("$z", SqliteType.Integer);
        var pH = ps.Add("$h", SqliteType.Blob);
        cmd.Prepare();
        foreach (var f in files)
        {
            pS.Value = stagingId;
            pR.Value = f.RootId;
            pK.Value = f.PathKey;
            pP.Value = f.RelPath;
            pZ.Value = f.Size;
            pH.Value = f.Xxh128;
            cmd.ExecuteNonQuery();
        }
    }

    private const string StagingSelect =
        "SELECT id, uid, mod_version_id, archive_id, store_id, plan_hash, plan_json, file_count, total_size, state FROM stagings";

    private static StagingRow MapStaging(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetBytes(5), r.GetString(6),
        r.GetInt64(7), r.GetInt64(8), r.GetString(9));

    private static StagingFileRow MapStagingFile(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetBytes(5));

    // ---------------------------------------------------------------- profiles

    public ProfileRow InsertProfile(long installationId, string name, string strategy)
    {
        using var c = Database.Open();
        var uid = Ids.New();
        c.Execute(
            "INSERT INTO profiles(uid, installation_id, name, strategy, created_at) VALUES ($u, $i, $n, $s, $t);",
            ("$u", uid), ("$i", installationId), ("$n", name), ("$s", strategy), ("$t", Clock.NowMs()));
        return c.Query(ProfileSelect + " WHERE uid = $u;", MapProfile, ("$u", uid)).Single();
    }

    public ProfileRow? FindProfile(long installationId, string nameOrUid)
    {
        using var c = Database.Open();
        return c.Query(ProfileSelect + " WHERE installation_id = $i AND (name = $n OR uid = $n);", MapProfile, ("$i", installationId), ("$n", nameOrUid)).SingleOrDefault();
    }

    public ProfileRow? FindProfileByUid(string uid)
    {
        using var c = Database.Open();
        return c.Query(ProfileSelect + " WHERE uid = $u;", MapProfile, ("$u", uid)).SingleOrDefault();
    }

    public ProfileRow GetProfile(long id)
    {
        using var c = Database.Open();
        return c.Query(ProfileSelect + " WHERE id = $id;", MapProfile, ("$id", id)).Single();
    }

    public List<ProfileRow> ListProfiles(long installationId)
    {
        using var c = Database.Open();
        return c.Query(ProfileSelect + " WHERE installation_id = $i ORDER BY name;", MapProfile, ("$i", installationId));
    }

    public void RenameProfile(long profileId, string name)
    {
        using var c = Database.Open();
        c.Execute("UPDATE profiles SET name = $n WHERE id = $id;", ("$n", name), ("$id", profileId));
    }

    /// <summary>Removes a profile and its mod list (the mods stay installed). A deployment that still names it forgets it.</summary>
    public void DeleteProfile(long profileId)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        c.Execute("UPDATE deployments SET profile_id = NULL WHERE profile_id = $id;", tx, ("$id", profileId));
        c.Execute("DELETE FROM profile_mods WHERE profile_id = $id;", tx, ("$id", profileId));
        c.Execute("DELETE FROM profiles WHERE id = $id;", tx, ("$id", profileId));
        tx.Commit();
    }

    public void MarkProfileDeployed(long profileId)
    {
        using var c = Database.Open();
        c.Execute("UPDATE profiles SET last_deployed_at = $t WHERE id = $id;", ("$t", Clock.NowMs()), ("$id", profileId));
    }

    private const string ProfileSelect = "SELECT id, uid, installation_id, name, strategy, created_at, last_deployed_at FROM profiles";

    private static ProfileRow MapProfile(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetInt64(5), r.GetInt64OrNull(6));

    /// <summary>Adds (or re-pins) a mod in a profile. New mods go to the top priority (they win conflicts).</summary>
    public void UpsertProfileMod(long profileId, long modId, long stagingId, bool enabled)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        var exists = c.Scalar<long>("SELECT COUNT(*) FROM profile_mods WHERE profile_id = $p AND mod_id = $m;", tx, ("$p", profileId), ("$m", modId)) > 0;
        if (exists)
        {
            c.Execute(
                "UPDATE profile_mods SET staging_id = $s, enabled = $e WHERE profile_id = $p AND mod_id = $m;",
                tx, ("$s", stagingId), ("$e", enabled ? 1 : 0), ("$p", profileId), ("$m", modId));
        }
        else
        {
            var next = (c.Scalar<long?>("SELECT MAX(priority) FROM profile_mods WHERE profile_id = $p;", tx, ("$p", profileId)) ?? -1) + 1;
            c.Execute(
                "INSERT INTO profile_mods(profile_id, mod_id, staging_id, enabled, priority, added_at) VALUES ($p, $m, $s, $e, $pr, $t);",
                tx, ("$p", profileId), ("$m", modId), ("$s", stagingId), ("$e", enabled ? 1 : 0), ("$pr", next), ("$t", Clock.NowMs()));
        }

        tx.Commit();
    }

    public void RemoveProfileMod(long profileId, long modId)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        c.Execute("DELETE FROM profile_mods WHERE profile_id = $p AND mod_id = $m;", tx, ("$p", profileId), ("$m", modId));
        var remaining = c.Query("SELECT mod_id FROM profile_mods WHERE profile_id = $p ORDER BY priority;", r => r.GetInt64(0), tx, ("$p", profileId));
        WritePriorities(c, tx, profileId, remaining);
        tx.Commit();
    }

    public void SetProfileModEnabled(long profileId, long modId, bool enabled)
    {
        using var c = Database.Open();
        var n = c.Execute(
            "UPDATE profile_mods SET enabled = $e WHERE profile_id = $p AND mod_id = $m;",
            ("$e", enabled ? 1 : 0), ("$p", profileId), ("$m", modId));
        if (n == 0)
        {
            throw new InvalidOperationException("That mod is not part of the profile.");
        }
    }

    /// <summary>Rewrites priorities to match <paramref name="orderedModIds"/> (lowest priority first).</summary>
    public void SetProfileModOrder(long profileId, IReadOnlyList<long> orderedModIds)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        var existing = c.Query("SELECT mod_id FROM profile_mods WHERE profile_id = $p;", r => r.GetInt64(0), tx, ("$p", profileId)).ToHashSet();
        if (existing.Count != orderedModIds.Count || !existing.SetEquals(orderedModIds))
        {
            throw new InvalidOperationException("The new order must contain exactly the mods already in the profile.");
        }

        WritePriorities(c, tx, profileId, orderedModIds);
        tx.Commit();
    }

    private static void WritePriorities(SqliteConnection c, SqliteTransaction tx, long profileId, IReadOnlyList<long> orderedModIds)
    {
        // Two passes to keep the (profile_id, priority) unique index satisfied at every step.
        for (var i = 0; i < orderedModIds.Count; i++)
        {
            c.Execute("UPDATE profile_mods SET priority = $pr WHERE profile_id = $p AND mod_id = $m;", tx, ("$pr", -(i + 1)), ("$p", profileId), ("$m", orderedModIds[i]));
        }

        for (var i = 0; i < orderedModIds.Count; i++)
        {
            c.Execute("UPDATE profile_mods SET priority = $pr WHERE profile_id = $p AND mod_id = $m;", tx, ("$pr", i), ("$p", profileId), ("$m", orderedModIds[i]));
        }
    }

    public List<ProfileModRow> ListProfileMods(long profileId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT pm.profile_id, pm.mod_id, m.name, pm.staging_id, s.uid, v.version, pm.enabled, pm.priority " +
            "FROM profile_mods pm JOIN mods m ON m.id = pm.mod_id JOIN stagings s ON s.id = pm.staging_id " +
            "JOIN mod_versions v ON v.id = s.mod_version_id WHERE pm.profile_id = $p ORDER BY pm.priority;",
            r => new ProfileModRow(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt64(3), r.GetString(4), r.GetString(5), r.GetInt64(6) != 0, r.GetInt64(7)),
            ("$p", profileId));
    }

    /// <summary>
    /// All files of all enabled mods in a profile, lowest priority first. The deployment planner lets
    /// later rows win, which implements "higher priority wins file conflicts".
    /// </summary>
    public List<(long Priority, string StagingUid, StagingFileRow File)> GetProfileFiles(long profileId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT pm.priority, s.uid, f.staging_id, f.root_id, f.path_key, f.rel_path, f.size, f.xxh128 " +
            "FROM profile_mods pm JOIN stagings s ON s.id = pm.staging_id JOIN staging_files f ON f.staging_id = s.id " +
            "WHERE pm.profile_id = $p AND pm.enabled = 1 ORDER BY pm.priority, f.root_id, f.path_key;",
            r => (r.GetInt64(0), r.GetString(1), new StagingFileRow(r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt64(6), r.GetBytes(7))),
            ("$p", profileId));
    }

    /// <summary>The files with this ending (e.g. ".ini") of every mod in a profile, turned on or not.</summary>
    public List<StagingFileRow> ListProfileFilesEnding(long profileId, string ending)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT f.staging_id, f.root_id, f.path_key, f.rel_path, f.size, f.xxh128 FROM profile_mods pm JOIN staging_files f ON f.staging_id = pm.staging_id " +
            "WHERE pm.profile_id = $p AND substr(f.path_key, -length($e)) = $e ORDER BY f.path_key;",
            r => new StagingFileRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetBytes(5)),
            ("$p", profileId), ("$e", ending));
    }

    // ---------------------------------------------------------------- deployment manifest

    public DeploymentRow? FindDeployment(long installationId)
    {
        using var c = Database.Open();
        return FindDeployment(c, null, installationId);
    }

    private static DeploymentRow? FindDeployment(SqliteConnection c, SqliteTransaction? tx, long installationId) =>
        c.Query(
            "SELECT id, installation_id, profile_id, strategy, journal_txn_uid, deployed_at FROM deployments WHERE installation_id = $i;",
            r => new DeploymentRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64OrNull(2), r.GetString(3), r.GetString(4), r.GetInt64(5)),
            tx, ("$i", installationId)).SingleOrDefault();

    public List<DeployedFileRow> GetDeployedFiles(long installationId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT f.root_id, f.path_key, f.rel_path, f.method, f.staging_id, f.xxh128, f.size FROM deployed_files f " +
            "JOIN deployments d ON d.id = f.deployment_id WHERE d.installation_id = $i ORDER BY f.root_id, f.path_key;",
            r => new DeployedFileRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetBytes(5), r.GetInt64(6)),
            ("$i", installationId));
    }

    public List<DeployedDirRow> GetDeployedDirs(long installationId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT f.root_id, f.path_key, f.rel_path FROM deployed_dirs f JOIN deployments d ON d.id = f.deployment_id " +
            "WHERE d.installation_id = $i ORDER BY f.root_id, f.path_key;",
            r => new DeployedDirRow(r.GetString(0), r.GetString(1), r.GetString(2)),
            ("$i", installationId));
    }

    public List<BaselineRow> GetBaselines(long installationId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT root_id, path_key, rel_path, sha256, size FROM baseline_files WHERE installation_id = $i ORDER BY root_id, path_key;",
            r => new BaselineRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetBytes(3), r.GetInt64(4)),
            ("$i", installationId));
    }

    /// <summary>
    /// Atomically applies a committed journal transaction's effects to the manifest. The deployment row's
    /// journal_txn_uid is how crash recovery knows whether this step happened.
    /// </summary>
    public void CommitManifest(long installationId, long? profileId, string strategy, string txnUid, ManifestDelta delta)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();

        var deployment = FindDeployment(c, tx, installationId);
        long deploymentId;
        if (deployment is null)
        {
            c.Execute(
                "INSERT INTO deployments(installation_id, profile_id, strategy, journal_txn_uid, deployed_at) VALUES ($i, $p, $s, $u, $t);",
                tx, ("$i", installationId), ("$p", profileId), ("$s", strategy), ("$u", txnUid), ("$t", Clock.NowMs()));
            deploymentId = c.Scalar<long>("SELECT id FROM deployments WHERE installation_id = $i;", tx, ("$i", installationId));
        }
        else
        {
            deploymentId = deployment.Id;
            c.Execute(
                "UPDATE deployments SET profile_id = $p, strategy = $s, journal_txn_uid = $u, deployed_at = $t WHERE id = $id;",
                tx, ("$p", profileId), ("$s", strategy), ("$u", txnUid), ("$t", Clock.NowMs()), ("$id", deploymentId));
        }

        using (var del = Prepared(c, tx, "DELETE FROM deployed_files WHERE deployment_id = $d AND root_id = $r AND path_key = $k;", "$d", "$r", "$k"))
        {
            foreach (var (root, key) in delta.RemovedFiles)
            {
                Run(del, deploymentId, root, key);
            }
        }

        using (var ins = Prepared(c, tx,
                   "INSERT OR REPLACE INTO deployed_files(deployment_id, root_id, path_key, rel_path, method, staging_id, xxh128, size) " +
                   "VALUES ($d, $r, $k, $p, $m, $s, $h, $z);",
                   "$d", "$r", "$k", "$p", "$m", "$s", "$h", "$z"))
        {
            foreach (var f in delta.AddedFiles)
            {
                Run(ins, deploymentId, f.RootId, f.PathKey, f.RelPath, f.Method, f.StagingId, f.Xxh128, f.Size);
            }
        }

        foreach (var (root, key) in delta.RemovedDirs)
        {
            c.Execute("DELETE FROM deployed_dirs WHERE deployment_id = $d AND root_id = $r AND path_key = $k;", tx, ("$d", deploymentId), ("$r", root), ("$k", key));
        }

        foreach (var d in delta.AddedDirs)
        {
            c.Execute(
                "INSERT OR REPLACE INTO deployed_dirs(deployment_id, root_id, path_key, rel_path) VALUES ($d, $r, $k, $p);",
                tx, ("$d", deploymentId), ("$r", d.RootId), ("$k", d.PathKey), ("$p", d.RelPath));
        }

        foreach (var (root, key) in delta.RemovedBaselines)
        {
            c.Execute("DELETE FROM baseline_files WHERE installation_id = $i AND root_id = $r AND path_key = $k;", tx, ("$i", installationId), ("$r", root), ("$k", key));
        }

        foreach (var b in delta.AddedBaselines)
        {
            c.Execute(
                "INSERT OR REPLACE INTO baseline_files(installation_id, root_id, path_key, rel_path, sha256, size, captured_at) VALUES ($i, $r, $k, $p, $h, $z, $t);",
                tx, ("$i", installationId), ("$r", b.RootId), ("$k", b.PathKey), ("$p", b.RelPath), ("$h", b.Sha256), ("$z", b.Size), ("$t", Clock.NowMs()));
        }

        if (profileId is not null)
        {
            c.Execute("UPDATE profiles SET last_deployed_at = $t WHERE id = $id;", tx, ("$t", Clock.NowMs()), ("$id", profileId));
        }

        tx.Commit();
    }

    // ---------------------------------------------------------------- provenance & modlists

    /// <summary>Most recent recorded origin of an archive (source plugin id, JSON source ref, method).</summary>
    public (string Source, string SourceRef, string Method)? GetLatestProvenance(long archiveId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT source, source_ref, method FROM archive_provenance WHERE archive_id = $a ORDER BY id DESC LIMIT 1;",
            r => ((string, string, string)?)(r.GetString(0), r.GetString(1), r.GetString(2)), ("$a", archiveId)).SingleOrDefault();
    }

    /// <summary>Records the choices made in a mod's installer for one staged install (replacing any earlier record).</summary>
    public void SetStagingChoices(long stagingId, string installer, string choicesJson)
    {
        using var c = Database.Open();
        c.Execute(
            "INSERT INTO staging_choices(staging_id, installer, choices_json) VALUES ($s, $i, $j) " +
            "ON CONFLICT(staging_id) DO UPDATE SET installer = excluded.installer, choices_json = excluded.choices_json;",
            ("$s", stagingId), ("$i", installer), ("$j", choicesJson));
    }

    /// <summary>The installer choices recorded for a staged install, if any.</summary>
    public (string Installer, string ChoicesJson)? GetStagingChoices(long stagingId)
    {
        using var c = Database.Open();
        return c.Query("SELECT installer, choices_json FROM staging_choices WHERE staging_id = $s;",
            r => ((string, string)?)(r.GetString(0), r.GetString(1)), ("$s", stagingId)).SingleOrDefault();
    }

    /// <summary>Records another origin for an archive already stored (e.g. the mod site page a file was linked to).</summary>
    public void AddProvenance(long archiveId, string source, string sourceRef, string method)
    {
        using var c = Database.Open();
        c.Execute(
            "INSERT INTO archive_provenance(archive_id, source, source_ref, method, obtained_at) VALUES ($a, $s, $r, $m, $t);",
            ("$a", archiveId), ("$s", source), ("$r", sourceRef), ("$m", method), ("$t", Clock.NowMs()));
    }

    public sealed record ModlistRevisionRow(string ListUid, string Name, string GameKey, string Origin, int Revision, string DocHash, string? PrevHash, string Document, long AddedAt);

    /// <summary>Stores a revision (idempotent for the same uid + revision).</summary>
    public void SaveModlistRevision(string listUid, string name, string gameKey, string origin, int revision, string docHash, string? prevHash, string document)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        c.Execute(
            "INSERT INTO modlists(list_uid, name, game_key, origin, created_at) VALUES ($u, $n, $g, $o, $t) " +
            "ON CONFLICT(list_uid) DO UPDATE SET name = excluded.name;",
            tx, ("$u", listUid), ("$n", name), ("$g", gameKey), ("$o", origin), ("$t", Clock.NowMs()));
        var id = c.Scalar<long>("SELECT id FROM modlists WHERE list_uid = $u;", tx, ("$u", listUid));
        c.Execute(
            "INSERT OR IGNORE INTO modlist_revisions(modlist_id, revision, doc_hash, prev_hash, document, added_at) VALUES ($m, $r, $h, $p, $d, $t);",
            tx, ("$m", id), ("$r", revision), ("$h", docHash), ("$p", prevHash), ("$d", document), ("$t", Clock.NowMs()));
        tx.Commit();
    }

    public List<ModlistRevisionRow> ListModlistRevisions(string? listUid = null)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT m.list_uid, m.name, m.game_key, m.origin, r.revision, r.doc_hash, r.prev_hash, r.document, r.added_at " +
            "FROM modlist_revisions r JOIN modlists m ON m.id = r.modlist_id WHERE ($u IS NULL OR m.list_uid = $u) ORDER BY m.name, r.revision;",
            r => new ModlistRevisionRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetString(5), r.GetStringOrNull(6), r.GetString(7), r.GetInt64(8)),
            ("$u", listUid));
    }

    /// <summary>
    /// Removes a game and everything ModIt recorded for it: installations, profiles, deployment records, its mods and
    /// their staged copies' records. Shared archives stay (other games may use them). Returns the staging uids whose
    /// folders the caller should delete.
    /// </summary>
    public List<string> DeleteGame(long gameId)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        var stagings = c.Query(
            "SELECT s.uid FROM stagings s JOIN mod_versions v ON v.id = s.mod_version_id JOIN mods m ON m.id = v.mod_id WHERE m.game_id = $g;",
            r => r.GetString(0), tx, ("$g", gameId));
        const string installations = "(SELECT id FROM game_installations WHERE game_id = $g)";
        c.Execute($"DELETE FROM deployments WHERE installation_id IN {installations};", tx, ("$g", gameId));
        c.Execute($"DELETE FROM baseline_files WHERE installation_id IN {installations};", tx, ("$g", gameId));
        c.Execute($"DELETE FROM profiles WHERE installation_id IN {installations};", tx, ("$g", gameId));
        c.Execute(
            "DELETE FROM stagings WHERE mod_version_id IN (SELECT v.id FROM mod_versions v JOIN mods m ON m.id = v.mod_id WHERE m.game_id = $g);",
            tx, ("$g", gameId));
        c.Execute("DELETE FROM mods WHERE game_id = $g;", tx, ("$g", gameId));
        c.Execute("DELETE FROM game_installations WHERE game_id = $g;", tx, ("$g", gameId));
        c.Execute("DELETE FROM games WHERE id = $g;", tx, ("$g", gameId));
        tx.Commit();
        return stagings;
    }

    /// <summary>
    /// Removes a modlist and all its revisions from the library, and unlinks profiles made from it. The profiles, their
    /// mods and any .mwlist files on disk are not touched. Returns whether the modlist existed.
    /// </summary>
    public bool DeleteModlist(string listUid)
    {
        using var c = Database.Open();
        using var tx = c.BeginTransaction();
        var id = c.Scalar<long?>("SELECT id FROM modlists WHERE list_uid = $u;", tx, ("$u", listUid));
        if (id is null)
        {
            return false;
        }

        c.Execute("UPDATE profiles SET linked_modlist_uid = NULL, linked_modlist_revision = NULL WHERE linked_modlist_uid = $u;", tx, ("$u", listUid));
        c.Execute("DELETE FROM modlist_revisions WHERE modlist_id = $id;", tx, ("$id", id.Value));
        c.Execute("DELETE FROM modlists WHERE id = $id;", tx, ("$id", id.Value));
        tx.Commit();
        return true;
    }

    public void LinkProfileToModlist(long profileId, string listUid, int revision)
    {
        using var c = Database.Open();
        c.Execute("UPDATE profiles SET linked_modlist_uid = $u, linked_modlist_revision = $r WHERE id = $id;", ("$u", listUid), ("$r", revision), ("$id", profileId));
    }

    public (string ListUid, int Revision)? GetProfileModlistLink(long profileId)
    {
        using var c = Database.Open();
        return c.Query(
            "SELECT linked_modlist_uid, linked_modlist_revision FROM profiles WHERE id = $id AND linked_modlist_uid IS NOT NULL;",
            r => ((string, int)?)(r.GetString(0), r.GetInt32(1)), ("$id", profileId)).SingleOrDefault();
    }

    private static SqliteCommand Prepared(SqliteConnection c, SqliteTransaction tx, string sql, params string[] parameterNames)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var name in parameterNames)
        {
            cmd.Parameters.Add(new SqliteParameter { ParameterName = name });
        }

        cmd.Prepare();
        return cmd;
    }

    private static void Run(SqliteCommand cmd, params object?[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            cmd.Parameters[i].Value = values[i] ?? DBNull.Value;
        }

        cmd.ExecuteNonQuery();
    }
}

public static class Ids
{
    public static string New() => Guid.CreateVersion7().ToString("N");
}
