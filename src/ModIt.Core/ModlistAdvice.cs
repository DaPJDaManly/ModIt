using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>What a mod's page said it needs, when ModIt last read it. PackageId: on the source it came from.</summary>
public sealed record PageNeed(string Name, string? PackageId, string? Url, string Source);

/// <summary>A required mod ModIt couldn't install, and why.</summary>
public sealed record RequirementNotInstalled(PageNeed Need, string Reason)
{
    /// <summary>Its site only allows this account to download from the page itself.</summary>
    public bool SiteOnly { get; init; }
}

/// <summary>What installing a mod's page requirements did.</summary>
public sealed record RequirementsResult(IReadOnlyList<string> Installed, IReadOnlyList<RequirementNotInstalled> NotInstalled);

/// <summary>
/// Advice on a modlist beyond what its game's plugin reports from the mods' files: tools to run again since mods changed,
/// required mods that are missing (from the mods' pages), and what the game's logs say.
/// </summary>
public sealed partial class ModItApp
{
    /// <summary>Codes of the advice worked out here, so a page can replace it when the mods' pages have been read.</summary>
    public const string ToolRerunCode = "tool-rerun:";

    public const string RequirementMissing = "requirement-missing";

    private const string PageNeedsKey = "pageNeeds";

    /// <summary>Missing required mods shown one by one; the rest are counted.</summary>
    private const int MaxMissingShown = 8;

    // ------------------------------------------------------------------ adult mods

    private string ContentFile => Path.Combine(Paths.Home, "content.json");

    /// <summary>The user chose to see mods their sites mark as adult (off unless they turn it on).</summary>
    public bool AllowAdultMods
    {
        get => ReadJson(ContentFile)?["adult"] is JsonValue v && v.TryGetValue<bool>(out var on) && on;
        set => WriteJson(ContentFile, new JsonObject { ["adult"] = value });
    }

    // ------------------------------------------------------------------ advice

    public static bool IsAdvice(string code) => code is RequirementMissing or AddedFilesCode or StoredFilesMissing || code.StartsWith(ToolRerunCode, StringComparison.Ordinal);

    /// <summary>Tools to run again and required mods to get, for a modlist. Works offline, from what mods' pages last said.</summary>
    public IReadOnlyList<GameDiagnostic> ModlistAdvice(string gameId, string profileName)
    {
        var profile = ResolveProfile(gameId, profileName);
        var rows = Library.ListProfileMods(profile.Id);
        return [.. MissingFilesAdvice(profile), .. ToolAdvice(gameId, profile, rows), .. AddedFilesAdvice(ResolveGame(gameId), profile, rows), .. MissingRequirements(gameId, profileName, rows)];
    }

    private GameTypeDescriptor? TypeOf(string gameId)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        return Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
    }

    // ------------------------------------------------------------------ tools to run again

    private string ToolRunsFile => Path.Combine(Paths.Home, "tool-runs.json");

    /// <summary>After a group's name in the file: when its tool was last started (group names never have an "@").</summary>
    private const string StartedAt = "@started";

    private static string ModAt(ProfileModRow row) => $"{row.ModName}@{row.Version}";

    /// <summary>
    /// Remembers that a tool now covers the modlist's mods: it was started with them, or nothing changed since. The
    /// reminder comes back when other mods it's for are added.
    /// </summary>
    public void MarkToolRun(string gameId, string profileName, GameTool tool)
    {
        if (tool.Rerun is not { } rerun || TypeOf(gameId) is not { } type)
        {
            return;
        }

        var profile = ResolveProfile(gameId, profileName);
        var mods = ToolMods(type, rerun.Group, profile, Library.ListProfileMods(profile.Id));
        var all = ReadJson(ToolRunsFile) ?? [];
        if (all[profile.Uid] is not JsonObject runs)
        {
            all[profile.Uid] = runs = [];
        }

        runs[rerun.Group] = new JsonArray(mods.Select(m => (JsonNode)JsonValue.Create(ModAt(m))!).ToArray());
        runs[rerun.Group + StartedAt] = DateTimeOffset.UtcNow.AddSeconds(-10).ToUnixTimeMilliseconds(); // it's running by now
        WriteJson(ToolRunsFile, all);
    }

    /// <summary>The enabled mods a group of tools works on, without the mods that are those tools.</summary>
    private List<ProfileModRow> ToolMods(GameTypeDescriptor type, string group, ProfileRow profile, IReadOnlyList<ProfileModRow> rows)
    {
        var tools = type.Tools.Where(t => t.Rerun?.Group == group).ToList();
        var patterns = tools.SelectMany(t => t.Rerun!.Files).Distinct(StringComparer.OrdinalIgnoreCase).Select(AnyDepth).ToList();
        var names = tools.SelectMany(t => t.Rerun!.RequiredAs).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var byFiles = patterns.Count == 0 ? []
            : Library.GetProfileFiles(profile.Id).Where(f => patterns.Any(p => p.IsMatch($"{f.File.RootId}/{f.File.RelPath}"))).Select(f => f.File.StagingId).ToHashSet();
        return rows.Where(r => r.Enabled && (byFiles.Contains(r.StagingId) || PageRequires(r).Any(n => names.Any(w => n.Contains(w, StringComparison.OrdinalIgnoreCase)))))
            .Where(r => !tools.Any(t => t.ModExe is { } exe && Library.HasStagingFile(r.StagingId, exe.Root, exe.Path)))
            .ToList();
    }

    private IEnumerable<GameDiagnostic> ToolAdvice(string gameId, ProfileRow profile, IReadOnlyList<ProfileModRow> rows)
    {
        if (TypeOf(gameId) is not { } type)
        {
            yield break;
        }

        var runs = ReadJson(ToolRunsFile)?[profile.Uid] as JsonObject;
        foreach (var tools in type.Tools.Where(t => t.Rerun is not null).GroupBy(t => t.Rerun!.Group))
        {
            var rerun = tools.First().Rerun!;
            var have = tools.FirstOrDefault(t => Tools.InModlist(gameId, profile.Name, t) is not null) ?? tools.FirstOrDefault(t => Tools.Installed(type, t) is not null);
            if (have is null && !rerun.Needed)
            {
                continue; // a tip to run a tool again only helps people who use it
            }

            var mods = ToolMods(type, tools.Key, profile, rows);
            var before = (runs?[tools.Key] as JsonArray)?.Select(n => n?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var failed = before is not null && mods.Count > 0 && !HasMadeItsFiles(rerun, profile, (runs![tools.Key + StartedAt] as JsonValue)?.GetValue<long>());
            if (failed && have is null)
            {
                before = null; // the tool is gone too: the mods simply need one
            }

            var added = mods.Where(m => before?.Contains(ModAt(m)) != true).Select(m => m.ModName).ToList();
            var now = mods.Select(ModAt).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var gone = rerun.WhenRemoved && before is not null && added.Count == 0 && before.Any(b => !now.Contains(b));
            if (added.Count == 0 && !gone)
            {
                if (failed && have is not null)
                {
                    yield return new GameDiagnostic(rerun.Needed ? "warning" : "info", ToolRerunCode + tools.Key,
                        $"{have.Name} was started but didn't make its files. Run it again before you play and check that it ends without an error.")
                    {
                        Details = $"Without them these don't work: {string.Join(", ", mods.Select(m => m.ModName))}.",
                        Actions = [new GameDiagnosticAction("tools", "Open Tools", [], null, null)],
                    };
                }

                continue;
            }

            var which = added.Count == 1 ? added[0] : $"{added.Count} {rerun.Label}";
            var again = before is null ? "" : " again";
            var message = have is null
                ? $"{which} need{(added.Count == 1 ? "s" : "")} {string.Join(" or ", tools.Select(t => t.Name))} to work. Get one on the Tools page and run it before you play."
                : gone ? $"Run {have.Name} again before you play: {rerun.Label} it was run with have changed."
                : rerun.Needed ? $"Run {have.Name}{again} before you play: {which} need{(added.Count == 1 ? "s" : "")} it."
                : before is null ? $"Running {have.Name} is recommended: this modlist has {which} it hasn't been run with."
                : $"Running {have.Name} again is recommended: {which} {(added.Count == 1 ? "was" : "were")} added since.";
            yield return new GameDiagnostic(rerun.Needed ? "warning" : "info", ToolRerunCode + tools.Key, message)
            {
                Details = added.Count > 1 ? string.Join(", ", added) + "." : null,
                Actions = [new GameDiagnosticAction("tools", "Open Tools", [], null, null)],
            };
        }
    }

    /// <summary>"root/path" with "*" for any text within a name and "**" for any folders.</summary>
    private static Regex AnyDepth(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\*\*", ".*", StringComparison.Ordinal).Replace(@"\*", "[^/]*", StringComparison.Ordinal) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // ------------------------------------------------------------------ required mods, from the mods' pages

    /// <summary>What a mod's page listed as needed, with where to get it (see <see cref="PageRequires"/>).</summary>
    private IReadOnlyList<PageNeed> PageNeeds(ProfileModRow row) =>
        Library.ListModVersions(row.ModId).OrderByDescending(v => v.Version == row.Version).ThenByDescending(v => v.Id)
            .Select(v => Parse(v.Metadata)?[PageNeedsKey]).OfType<JsonArray>().FirstOrDefault() is { } needs
            ? needs.OfType<JsonObject>().Where(n => n["n"] is not null && n["s"] is not null)
                .Select(n => new PageNeed(n["n"]!.ToString(), n["id"]?.ToString(), n["u"]?.ToString(), n["s"]!.ToString())).ToList()
            : [];

    private static JsonArray NeedsJson(string source, IEnumerable<ModRequirement> requirements) =>
        new(requirements.Select(r => (JsonNode)new JsonObject { ["n"] = r.Name, ["id"] = r.PackageId, ["u"] = r.Url, ["s"] = source }).ToArray());

    /// <summary>
    /// The same package though its readable name differs: ids that end in the same number of the site's own
    /// ("Old-Name-1234" and "New-Name-1234").
    /// </summary>
    private static string? SiteNumber(string packageId) => TrailingNumber().Match(packageId) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"-(\d{2,})$")]
    private static partial Regex TrailingNumber();

    /// <summary>Tells whether a modlist has a requirement: by package, by name, or because ModIt reports it in another way.</summary>
    private Func<PageNeed, bool> RequirementCheck(string gameId, string profileName, IReadOnlyList<ProfileModRow> rows)
    {
        var have = ProfileNamesAndPackages(gameId, profileName);
        var numbers = have.Select(SiteNumber).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var type = TypeOf(gameId);
        var roots = RootsOf(ResolveInstallation(gameId));
        return need =>
            have.Contains(need.Name) || (LinkName(need.Name) is { Length: > 0 } name && have.Contains(name))
            || (need.PackageId is { } id && (have.Contains(id) || (SiteNumber(id) is { } number && numbers.Contains(number))))
            // A tool has its own reminder; a launch program (e.g. a script extender) may be there under any name.
            || type?.Tools.Any(t => t.Rerun?.RequiredAs.Any(n => need.Name.Contains(n, StringComparison.OrdinalIgnoreCase)) == true) == true
            || type?.LaunchPrograms.Any(p => p.Tool is null && p.IsNamedBy(need.Name)
                && (rows.Any(r => Library.HasStagingFile(r.StagingId, p.Root, p.Exe)) || (roots.TryGetValue(p.Root, out var root) && File.Exists(Path.Combine(root, p.Exe))))) == true;
    }

    /// <summary>
    /// Required mods on the mods' own site that the modlist lacks. Downloads from elsewhere (runtimes, other sites) are
    /// left out: ModIt can't tell whether the PC has them, so it would only nag.
    /// </summary>
    private List<(PageNeed Need, List<string> By)> MissingNeeds(string gameId, string profileName, IReadOnlyList<ProfileModRow> rows)
    {
        var present = RequirementCheck(gameId, profileName, rows);
        return rows.Where(r => r.Enabled).SelectMany(r => PageNeeds(r).Select(n => (Need: n, Mod: r.ModName)))
            .Where(x => x.Need.PackageId is not null && !present(x.Need))
            .GroupBy(x => x.Need.PackageId!, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().Need, g.Select(x => x.Mod).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .OrderByDescending(x => x.Item2.Count).ThenBy(x => x.Need.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private IEnumerable<GameDiagnostic> MissingRequirements(string gameId, string profileName, IReadOnlyList<ProfileModRow> rows)
    {
        var programs = TypeOf(gameId)?.LaunchPrograms.Where(p => p.Tool is null).ToList() ?? [];
        var missing = MissingNeeds(gameId, profileName, rows)
            .Where(m => !programs.Any(p => p.IsNamedBy(m.Need.Name))).ToList(); // that has a warning of its own (LaunchProgramProblem)
        foreach (var (need, by) in missing.Take(MaxMissingShown))
        {
            var actions = new List<GameDiagnosticAction>();
            if (need.PackageId is { } id && GameKey(gameId) is { } key && Sources.InstallableFor(key).Any(s => s.PluginId == need.Source))
            {
                actions.Add(new GameDiagnosticAction("get", "Get it in ModIt", [], id, need.Source));
            }

            if (need.Url is { } url)
            {
                actions.Add(new GameDiagnosticAction("open-page", "Open its page", [], null, null) { Url = url });
            }

            yield return new GameDiagnostic("warning", RequirementMissing, $"A required mod is missing: {need.Name}.")
            {
                Details = $"Needed by {string.Join(", ", by)}. The mod's page lists it as required; if you know you don't need it, dismiss this.",
                Actions = actions,
            };
        }

        if (missing.Count > MaxMissingShown)
        {
            yield return new GameDiagnostic("info", RequirementMissing, $"{missing.Count - MaxMissingShown} more required mods are missing.")
            {
                Details = string.Join(", ", missing.Skip(MaxMissingShown).Select(m => m.Need.Name)) + ".",
            };
        }
    }

    /// <summary>Installs a mod from its site with everything it needs: what comes with the download, and what its page lists.</summary>
    public (SourceInstallResult Installed, RequirementsResult Requirements) InstallWithRequirements(string gameId, string sourcePluginId, string packageId, string? version, string profileName,
        IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default, string? contentType = null, IReadOnlyDictionary<string, string>? linkContext = null)
    {
        var installed = InstallFromSource(gameId, sourcePluginId, packageId, version, profileName, progress, cancellationToken, contentType, linkContext);
        return (installed, InstallPageRequirements(gameId, sourcePluginId, packageId, profileName, progress, cancellationToken));
    }

    /// <summary>
    /// Installs what a mod's page says it needs (and what those need), for sites that list requirements on the page
    /// rather than with the download. Mods the modlist has, and ones their author calls optional, are left out. What
    /// can't be installed (another site, or the site only allows downloads from its own page) is returned to be shown.
    /// </summary>
    public RequirementsResult InstallPageRequirements(string gameId, string sourcePluginId, string packageId, string profileName,
        IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var gameKey = GameKey(gameId) ?? throw new ModItException("This game wasn't added through a game plugin, so it has no mod sources.");
        var installed = new List<string>();
        var failed = new List<RequirementNotInstalled>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { packageId };
        var queue = new Queue<string>([packageId]);
        string? siteOnly = null; // why the site won't let an app download; the rest needn't be tried
        while (queue.TryDequeue(out var id) && installed.Count < 60)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = Library.ListProfileMods(ResolveProfile(gameId, profileName).Id);
            IReadOnlyList<ModRequirement> requirements;
            try
            {
                requirements = Sources.Packages(sourcePluginId, gameKey, [id], cancellationToken)
                    .FirstOrDefault(p => string.Equals(p.PackageId, id, StringComparison.OrdinalIgnoreCase))?.Requirements ?? [];
            }
            catch (ModItException)
            {
                continue; // the mod itself is in; its page is read again with the modlist
            }

            if (rows.FirstOrDefault(r => string.Equals(r.ModName, id, StringComparison.OrdinalIgnoreCase)) is { } row)
            {
                RememberPageRequires(row, sourcePluginId, requirements);
            }

            foreach (var r in requirements.Where(r => r.PackageId is not null && (r.Notes is null || !Optional().IsMatch(r.Notes))))
            {
                var need = new PageNeed(r.Name, r.PackageId, r.Url, sourcePluginId);
                if (!seen.Add(r.PackageId!) || RequirementCheck(gameId, profileName, Library.ListProfileMods(ResolveProfile(gameId, profileName).Id))(need))
                {
                    continue;
                }

                if (siteOnly is not null)
                {
                    failed.Add(new RequirementNotInstalled(need, siteOnly) { SiteOnly = true });
                    continue;
                }

                try
                {
                    progress?.Report(new JobProgress("install", installed.Count, installed.Count + queue.Count + 1, r.Name));
                    var added = InstallFromSource(gameId, sourcePluginId, r.PackageId!, null, profileName, progress, cancellationToken).Steps[^1].PackageId;
                    if (!r.Over)
                    {
                        PlaceBelow(gameId, profileName, added, id); // so the mod that needs it wins where both have a file
                    }

                    installed.Add(r.Name);
                    queue.Enqueue(r.PackageId!);
                }
                catch (ModItException ex)
                {
                    failed.Add(new RequirementNotInstalled(need, ex.Message) { SiteOnly = ex.SiteOnly });
                    siteOnly = ex.SiteOnly ? ex.Message : null;
                }
            }
        }

        return new RequirementsResult(installed, failed);
    }

    private void PlaceBelow(string gameId, string profileName, string mod, string above)
    {
        var names = Library.ListProfileMods(ResolveProfile(gameId, profileName).Id).Select(r => r.ModName).ToList();
        int At(string name) => names.FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        if (At(above) is >= 0 and var target && At(mod) > target)
        {
            MoveMod(gameId, profileName, mod, target);
        }
    }

    // ------------------------------------------------------------------ the game's logs

    /// <summary>The folder the game's plugin says its logs are in; null when it names none, or it isn't there.</summary>
    private string? LogsFolder(GameTypeDescriptor? type)
    {
        if (type?.LogsFolder is not { } template)
        {
            return null;
        }

        try
        {
            var folder = GameDefinition.ResolveFolder(template, _knownFolderOverrides, Paths.Home);
            return Directory.Exists(folder) ? folder : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>What the game's logs say about this modlist: crash logs, and libraries (.dll) that didn't load.</summary>
    public GameLogs ReadGameLogs(string gameId, string profileName, CancellationToken cancellationToken = default)
    {
        var type = TypeOf(gameId);
        if (type is null || !Integrations.IsAvailable(type.PluginId) || LogsFolder(type) is not { } folder)
        {
            return GameLogs.None;
        }

        var profile = ResolveProfile(gameId, profileName);
        var names = Library.ListProfileMods(profile.Id).Where(r => r.Enabled).ToDictionary(r => r.StagingId, r => r.ModName);
        var libraries = Library.GetProfileFiles(profile.Id).Where(f => f.File.RelPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && names.ContainsKey(f.File.StagingId))
            .Select(f => new ModLibrary(f.File.RootId, f.File.RelPath, names[f.File.StagingId],
                new DateTimeOffset(File.GetCreationTimeUtc(Paths.StagingFile(f.StagingUid, f.File.RootId, f.File.RelPath)), TimeSpan.Zero)))
            .Take(5000).ToList();
        return Integrations.ReadLogs(type.PluginId, type.GameType, folder, DeployedFolder(gameId, profile), libraries, cancellationToken);
    }

    /// <summary>The folder the game runs from when this modlist is the one deployed.</summary>
    private string? DeployedFolder(string gameId, ProfileRow profile)
    {
        var installation = ResolveInstallation(gameId);
        return Library.FindDeployment(installation.Id)?.ProfileId == profile.Id
            ? RootsOf(installation).GetValueOrDefault("game") ?? installation.RootPath
            : null;
    }

    /// <summary>The text of one of the game's logs, by its file name (at most 2 MB of it).</summary>
    public string ReadGameLog(string gameId, string file)
    {
        if (LogsFolder(TypeOf(gameId)) is not { } folder || file.Length == 0 || file != Path.GetFileName(file) || !File.Exists(Path.Combine(folder, file)))
        {
            throw new ModItException("That log isn't there any more.");
        }

        using var stream = new FileStream(Path.Combine(folder, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var buffer = new char[2 * 1024 * 1024];
        return new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
    }

    // ------------------------------------------------------------------ small files of ModIt's own

    private static JsonObject? ReadJson(string file)
    {
        try
        {
            return File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteJson(string file, JsonObject value)
    {
        var temp = file + ".tmp";
        File.WriteAllText(temp, value.ToJsonString());
        File.Move(temp, file, overwrite: true);
    }
}
