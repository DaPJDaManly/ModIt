using System.Text.Json;
using ModIt.Archives;
using ModIt.Installation;
using ModIt.Platform;
using ModIt.Storage;

namespace ModIt.Core;

public sealed class ModItException(string message) : Exception(message);

public sealed class RecoveryRequiredException(IReadOnlyList<TxnRow> interrupted)
    : Exception($"{interrupted.Count} interrupted operation(s) must be recovered first (run 'modit recover').")
{
    public IReadOnlyList<TxnRow> Interrupted { get; } = interrupted;
}

public sealed record InstallResult(ModRow Mod, ModVersionRow Version, StagingRow Staging, bool ReusedExistingStaging, IReadOnlyList<string> UnmappedFiles, IReadOnlyList<string> Notes);

public sealed record DeploymentPreview(DeploymentPlan Plan, IReadOnlyList<FileConflict> Conflicts);

public sealed record VerifyReport(
    IReadOnlyList<TxnRow> InterruptedTransactions,
    IReadOnlyList<string> MissingDeployedFiles,
    IReadOnlyList<string> ModifiedDeployedFiles,
    IReadOnlyList<string> CorruptStagings,
    IReadOnlyList<string> RepairActions)
{
    public bool Healthy => InterruptedTransactions.Count == 0 && MissingDeployedFiles.Count == 0 && ModifiedDeployedFiles.Count == 0 && CorruptStagings.Count == 0;
}

/// <summary>
/// Application services façade over storage and the installation engine. UI and CLI talk to this, never to
/// repositories or the engine directly.
/// </summary>
public sealed class ModItApp
{
    public const string AppVersion = "0.1.0-dev";

    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(30);
    private readonly DeploymentPlanner _planner;
    private readonly DeploymentExecutor _executor;
    private readonly RecoveryService _recovery;
    private readonly StoreRow _store;

    private ModItApp(ModItPaths paths, IPlatform platform, ICrashInjector crash, IGameIntegrations integrations)
    {
        Paths = paths;
        Platform = platform;
        Integrations = integrations;
        paths.EnsureCreated();

        var libraryDb = new SqliteDatabase(paths.LibraryDb, DatabaseKind.Library);
        var journalDb = new SqliteDatabase(paths.JournalDb, DatabaseKind.Journal);
        libraryDb.Migrate(AppVersion);
        journalDb.Migrate(AppVersion);

        Library = new LibraryRepository(libraryDb);
        Journal = new JournalRepository(journalDb);
        Content = new ContentStore(paths);
        _store = Library.EnsureStore(paths.StoreRoot, platform.GetVolumeId(paths.StoreRoot));
        _planner = new DeploymentPlanner(paths);
        _executor = new DeploymentExecutor(Journal, Library, platform, paths, AppVersion, crash);
        _recovery = new RecoveryService(Journal, Library, _executor);
    }

    public ModItPaths Paths { get; }

    public IPlatform Platform { get; }

    public LibraryRepository Library { get; }

    public JournalRepository Journal { get; }

    public ContentStore Content { get; }

    public IGameIntegrations Integrations { get; }

    public static ModItApp Open(string home, IPlatform platform, ICrashInjector? crash = null, IGameIntegrations? integrations = null) =>
        new(new ModItPaths(home), platform, crash ?? NoCrashInjector.Instance, integrations ?? NoGameIntegrations.Instance);

    /// <summary>Adds a game through an integration's game type and registers its installation folder.</summary>
    public GameRow AddGame(GameTypeDescriptor type, string displayName, string installationRoot, string gameId)
    {
        var definition = new GameDefinition
        {
            Roots = new Dictionary<string, string>(type.Roots),
            DefaultInstallPlan = InstallPlan.Everything(type.Roots.Keys.First()),
            GameType = type.GameType,
        };
        var game = RegisterGame(gameId, displayName, type.PluginId, definition);
        AddInstallation(gameId, installationRoot);
        return game;
    }

    // ================================================================ games

    public GameRow RegisterGame(string gameId, string displayName, string pluginId, GameDefinition definition)
    {
        definition.Validate();
        if (Library.FindGame(gameId) is not null)
        {
            throw new ModItException($"A game with id '{gameId}' is already registered.");
        }

        return Library.InsertGame(gameId, pluginId, displayName, definition.ToJson());
    }

    public InstallationRow AddInstallation(string gameId, string installationRoot, string? store = null, string? storeRef = null, string? version = null)
    {
        var game = ResolveGame(gameId);
        var root = Path.GetFullPath(installationRoot);
        if (!Directory.Exists(root))
        {
            throw new ModItException($"Installation folder '{root}' does not exist.");
        }

        var roots = GameDefinition.FromJson(game.DefinitionJson).ResolveRoots(root);
        return Library.InsertInstallation(game.Id, root, JsonSerializer.Serialize(roots), store, storeRef, version);
    }

    public GameRow ResolveGame(string gameId) =>
        Library.FindGame(gameId) ?? throw new ModItException($"Unknown game '{gameId}'. Use 'modit games' to list registered games.");

    public InstallationRow ResolveInstallation(string gameId)
    {
        var game = ResolveGame(gameId);
        var installations = Library.ListInstallations(game.Id);
        return installations.Count switch
        {
            0 => throw new ModItException($"Game '{gameId}' has no installation registered."),
            1 => installations[0],
            _ => throw new ModItException($"Game '{gameId}' has several installations; multi-installation selection is not implemented yet."),
        };
    }

    public static IReadOnlyDictionary<string, string> RootsOf(InstallationRow installation) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(installation.RootsJson)!;

    // ================================================================ mods

    public InstallResult InstallMod(string gameId, string archivePath, string? modName = null, string? version = null, InstallPlan? plan = null, CancellationToken cancellationToken = default)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var fileName = Path.GetFileName(archivePath);
        var imported = Content.ImportArchive(archivePath, cancellationToken);
        var archive = Library.InsertArchive(imported.Sha256, imported.Size, fileName, _store.Id, "local",
            JsonSerializer.Serialize(new { file = fileName }), "import");

        // Who decides where files go: an explicit plan, else the game's integration, else the stored fallback.
        var useIntegration = plan is null && definition.GameType is not null && Integrations.IsAvailable(game.PluginId);
        InstallPlanProposal? proposal = null;
        var (staged, usedPlan) = Content.Stage(imported.StoredPath, (root, files) =>
        {
            InstallPlan chosen;
            if (plan is not null)
            {
                chosen = plan;
            }
            else if (useIntegration)
            {
                proposal = Integrations.PlanInstall(game.PluginId, definition.GameType!, root, files, fileName, cancellationToken);
                chosen = proposal.Plan;
            }
            else
            {
                chosen = definition.DefaultInstallPlan;
            }

            chosen.Validate(definition.Roots.Keys);
            return chosen;
        }, null, cancellationToken);

        var mod = Library.GetOrCreateMod(game.Id, modName ?? proposal?.ModName ?? Path.GetFileNameWithoutExtension(fileName), author: null);
        var modVersion = Library.GetOrCreateModVersion(mod.Id, version ?? proposal?.Version ?? Hashing.Hex(imported.Sha256)[..8], archive.Id);

        var planHash = usedPlan.ComputeHash();
        var existing = Library.FindStaging(modVersion.Id, planHash, _store.Id);
        if (existing is not null)
        {
            Content.DiscardStaging(staged.StagingUid);
            return new InstallResult(mod, modVersion, existing, true, [], proposal?.Notes ?? []);
        }

        var staging = Library.InsertStaging(staged.StagingUid, modVersion.Id, archive.Id, _store.Id, planHash, usedPlan.ToCanonicalJson(), staged.Files);
        return new InstallResult(mod, modVersion, staging, false, staged.Unmapped, proposal?.Notes ?? []);
    }

    public ModRow ResolveMod(string gameId, string modNameOrUid)
    {
        var game = ResolveGame(gameId);
        return Library.FindMod(game.Id, modNameOrUid) ?? throw new ModItException($"Mod '{modNameOrUid}' is not installed for '{gameId}'.");
    }

    // ================================================================ profiles

    public ProfileRow CreateProfile(string gameId, string name, string strategy = Strategies.Hardlink)
    {
        Strategies.Validate(strategy);
        var installation = ResolveInstallation(gameId);
        if (Library.FindProfile(installation.Id, name) is not null)
        {
            throw new ModItException($"Profile '{name}' already exists.");
        }

        return Library.InsertProfile(installation.Id, name, strategy);
    }

    public ProfileRow ResolveProfile(string gameId, string nameOrUid)
    {
        var installation = ResolveInstallation(gameId);
        return Library.FindProfile(installation.Id, nameOrUid) ?? throw new ModItException($"Profile '{nameOrUid}' does not exist for '{gameId}'.");
    }

    /// <summary>Adds a mod to a profile (top priority) or re-pins it to a version. Defaults to the newest installed version.</summary>
    public void AddModToProfile(string gameId, string profile, string mod, string? version = null, bool enabled = true)
    {
        var p = ResolveProfile(gameId, profile);
        var m = ResolveMod(gameId, mod);
        var stagings = Library.ListStagingsForMod(m.Id);
        StagingRow? staging;
        if (version is null)
        {
            staging = stagings.LastOrDefault();
        }
        else
        {
            var v = Library.ListModVersions(m.Id).FirstOrDefault(x => x.Version == version)
                ?? throw new ModItException($"Version '{version}' of '{m.Name}' is not installed.");
            staging = stagings.LastOrDefault(s => s.ModVersionId == v.Id);
        }

        if (staging is null)
        {
            throw new ModItException($"'{m.Name}' has no staged files.");
        }

        Library.UpsertProfileMod(p.Id, m.Id, staging.Id, enabled);
    }

    public void SetModEnabled(string gameId, string profile, string mod, bool enabled)
    {
        var p = ResolveProfile(gameId, profile);
        var m = ResolveMod(gameId, mod);
        Library.SetProfileModEnabled(p.Id, m.Id, enabled);
    }

    public void RemoveModFromProfile(string gameId, string profile, string mod)
    {
        var p = ResolveProfile(gameId, profile);
        var m = ResolveMod(gameId, mod);
        Library.RemoveProfileMod(p.Id, m.Id);
    }

    /// <summary>Moves a mod to a 0-based position in the priority order (0 = lowest priority; last = wins all conflicts).</summary>
    public void MoveMod(string gameId, string profile, string mod, int newIndex)
    {
        var p = ResolveProfile(gameId, profile);
        var m = ResolveMod(gameId, mod);
        var order = Library.ListProfileMods(p.Id).Select(x => x.ModId).ToList();
        if (!order.Remove(m.Id))
        {
            throw new ModItException($"'{m.Name}' is not part of profile '{p.Name}'.");
        }

        order.Insert(Math.Clamp(newIndex, 0, order.Count), m.Id);
        Library.SetProfileModOrder(p.Id, order);
    }

    // ================================================================ deployment

    public DeploymentPreview PreviewDeploy(string gameId, string profile)
    {
        var p = ResolveProfile(gameId, profile);
        var installation = Library.GetInstallation(p.InstallationId);
        var resolution = ConflictResolver.Resolve(Library.GetProfileFiles(p.Id));
        var plan = _planner.Plan(BuildInput(installation, "preview", resolution.Desired, p.Strategy), DiskProbe.Instance);
        return new DeploymentPreview(plan, resolution.Conflicts);
    }

    public DeploymentReport Deploy(string gameId, string profile, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var p = ResolveProfile(gameId, profile);
        var installation = Library.GetInstallation(p.InstallationId);
        using var _ = InstallationLock.Acquire(Paths, installation.Uid, LockTimeout);
        EnsureNoInterrupted(installation);

        var files = Library.GetProfileFiles(p.Id);
        var corrupt = files.Select(f => f.File.StagingId).Distinct().Select(Library.GetStaging).Where(s => s.State != "ready").ToList();
        if (corrupt.Count > 0)
        {
            throw new ModItException($"{corrupt.Count} staged mod(s) are marked corrupt; run 'modit verify --repair' first.");
        }

        var resolution = ConflictResolver.Resolve(files);
        return Run(installation, p, "deploy", resolution.Desired, p.Strategy, null, progress, cancellationToken);
    }

    /// <summary>Removes every deployed file and restores every displaced original: the game returns to its baseline.</summary>
    public DeploymentReport Purge(string gameId, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var installation = ResolveInstallation(gameId);
        using var _ = InstallationLock.Acquire(Paths, installation.Uid, LockTimeout);
        EnsureNoInterrupted(installation);
        var strategy = Library.FindDeployment(installation.Id)?.Strategy ?? Strategies.Copy;
        return Run(installation, null, "purge", [], strategy, null, progress, cancellationToken);
    }

    public VerifyReport Verify(string gameId, bool repair, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var installation = ResolveInstallation(gameId);
        var interrupted = _recovery.FindInterrupted(installation.Uid);
        var roots = RootsOf(installation);
        var missing = new List<string>();
        var modified = new List<string>();
        var force = new HashSet<(string, string)>();

        foreach (var f in Library.GetDeployedFiles(installation.Id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(roots[f.RootId], ModItPaths.ToOs(f.RelPath));
            if (!File.Exists(path))
            {
                missing.Add($"{f.RootId}/{f.RelPath}");
                force.Add((f.RootId, f.PathKey));
            }
            else if (!Hashing.Equal(Hashing.Xxh128File(path), f.Xxh128))
            {
                modified.Add($"{f.RootId}/{f.RelPath}");
                force.Add((f.RootId, f.PathKey));
            }
        }

        var corrupt = new List<string>();
        var actions = new List<string>();
        foreach (var staging in Library.ListStagings())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stagingFiles = Library.GetStagingFiles(staging.Id);
            var problems = Content.VerifyStaging(staging.Uid, stagingFiles);
            if (problems.Count == 0)
            {
                continue;
            }

            corrupt.Add($"{staging.Uid}: {string.Join(", ", problems.Take(5))}{(problems.Count > 5 ? ", …" : "")}");
            if (repair)
            {
                var archive = Library.GetArchive(staging.ArchiveId);
                Content.RebuildStaging(staging.Uid, Paths.ArchivePath(Hashing.Hex(archive.Sha256)), InstallPlan.FromJson(staging.PlanJson), stagingFiles, cancellationToken);
                Library.SetStagingState(staging.Id, "ready");
                actions.Add($"rebuilt staging {staging.Uid} from its archive");
            }
            else
            {
                Library.SetStagingState(staging.Id, "corrupt");
            }
        }

        if (repair && interrupted.Count == 0 && force.Count > 0)
        {
            var deployment = Library.FindDeployment(installation.Id);
            if (deployment?.ProfileId is long profileId)
            {
                var p = Library.GetProfile(profileId);
                using var _ = InstallationLock.Acquire(Paths, installation.Uid, LockTimeout);
                var resolution = ConflictResolver.Resolve(Library.GetProfileFiles(p.Id));
                var report = Run(installation, p, "deploy", resolution.Desired, p.Strategy, force, progress, cancellationToken);
                actions.Add($"redeployed {force.Count} file(s); {report.Quarantined.Count} modified file(s) moved to the overwrite folder");
            }
        }

        return new VerifyReport(interrupted, missing, modified, corrupt, actions);
    }

    public IReadOnlyList<TxnRow> FindInterrupted(string? gameId = null) =>
        _recovery.FindInterrupted(gameId is null ? null : ResolveInstallation(gameId).Uid);

    public IReadOnlyList<RecoveryOutcome> Recover(string? gameId, RecoveryMode mode, IProgress<JobProgress>? progress = null)
    {
        var outcomes = new List<RecoveryOutcome>();
        foreach (var txn in FindInterrupted(gameId))
        {
            using var _ = InstallationLock.Acquire(Paths, txn.InstallationUid, LockTimeout);
            outcomes.Add(_recovery.Recover(txn, mode, progress));
        }

        return outcomes;
    }

    private DeploymentReport Run(InstallationRow installation, ProfileRow? profile, string kind, IReadOnlyList<DesiredFile> desired, string strategy,
        IReadOnlySet<(string, string)>? force, IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var txnUid = Ids.New();
        var input = BuildInput(installation, txnUid, desired, strategy) with { ForceRedeploy = force };
        var plan = _planner.Plan(input, DiskProbe.Instance);
        var planTime = sw.Elapsed;
        var txn = new TxnRow(txnUid, installation.Uid, profile?.Uid, kind, TxnStates.Running, strategy, Clock.NowMs(), null);
        var report = _executor.Execute(txn, installation.Id, profile?.Id, plan, progress, cancellationToken);
        report.Timings["plan"] = planTime;
        return report;
    }

    private DeploymentPlanInput BuildInput(InstallationRow installation, string txnUid, IReadOnlyList<DesiredFile> desired, string strategy) =>
        new(installation.Uid, txnUid, RootsOf(installation), desired,
            Library.GetDeployedFiles(installation.Id), Library.GetDeployedDirs(installation.Id), Library.GetBaselines(installation.Id),
            Library.ListStagings().ToDictionary(s => s.Id, s => s.Uid), strategy);

    private void EnsureNoInterrupted(InstallationRow installation)
    {
        var interrupted = _recovery.FindInterrupted(installation.Uid);
        if (interrupted.Count > 0)
        {
            throw new RecoveryRequiredException(interrupted);
        }
    }
}
