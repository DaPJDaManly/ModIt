using System.Text;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Game.Morrowind;

/// <summary>
/// The Elder Scrolls III: Morrowind (Steam 22320, or GOG), played through OpenMW, the open-source engine that runs
/// Morrowind's own data files. Roots: "game" (install folder), "data" (Data Files, where mods go) and "config"
/// (Documents\My Games\OpenMW, where OpenMW keeps openmw.cfg). OpenMW reads the load order from openmw.cfg's content=
/// lines and mod archives from its fallback-archive= lines; deploying rewrites just those, from the openmw.cfg the person
/// had before ModIt (OpenMW's own first-run setup writes it, with the Data Files folder and the game's settings).
/// </summary>
public sealed class MorrowindGame : GamePlugin
{
    public const string SteamAppId = "22320";
    public const string ConfigFile = "openmw.cfg";

    /// <summary>The game and its expansions, loaded first in this order when present.</summary>
    public static readonly string[] OfficialMasters = ["Morrowind.esm", "Tribunal.esm", "Bloodmoon.esm"];

    /// <summary>The game's own archives, which OpenMW's setup lists before any mod's.</summary>
    public static readonly string[] OfficialArchives = ["Morrowind.bsa", "Tribunal.bsa", "Bloodmoon.bsa"];

    /// <summary>Files OpenMW loads as content: plugins with a TES3 header, and Lua script lists (.omwscripts, no header).</summary>
    private static readonly string[] ContentExtensions = [".esm", ".esp", ".omwaddon", ".omwgame", ".omwscripts"];

    /// <summary>Top-level names that mean "this folder is Data Files content".</summary>
    private static readonly HashSet<string> DataFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "meshes", "textures", "icons", "bookart", "sound", "music", "splash", "fonts", "video", "scripts", "shaders", "l10n",
        "mwse", "distantland", "grass", "mygui", "animations", "materials",
    };

    public static readonly GameToolDto[] Tools =
    [
        new("openmw", "OpenMW", "The open-source engine that runs Morrowind with modern performance and newer kinds of mods. Play starts the game through it.")
        {
            Package = "OpenMW/openmw", Asset = @"^OpenMW-[0-9.]+-Windows-x64\.exe$", Exe = "openmw-launcher.exe",
            InstallerArguments = ["/S", "/D=${folder}"], PageUrl = "https://openmw.org/downloads/",
        },
    ];

    public override Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new GameDescribeResult(
        [
            new GameTypeInfo
            {
                GameType = "morrowind",
                DisplayName = "Morrowind",
                Description = "Played through OpenMW: Data Files mods, automatic plugin load order",
                Roots = new Dictionary<string, string>
                {
                    ["game"] = "",
                    ["data"] = "Data Files",
                    ["config"] = "${known:Documents}/My Games/OpenMW",
                },
                AddMode = "detect",
                SteamAppId = SteamAppId,
                RequiredFiles = ["Morrowind.exe", "Data Files/Morrowind.esm"],
                GeneratesFiles = true,
                FileTypes = [new FileTypeDto("mod", "Mods", "Files for the Data Files folder (plugins, meshes, textures, Lua scripts…). Worked out from what's inside.")],
                Views =
                [
                    new GameViewDto("overview", "Overview", "overview"),
                    new GameViewDto("mods", "Mods", "mods", Description: "Lower in the list wins when two mods replace the same file."),
                    new GameViewDto("plugins", "Plugins", "order", Description: "Plugin load order, worked out from each plugin's masters and written into OpenMW's openmw.cfg."),
                    new GameViewDto("browse", "Get mods", "browse"),
                    new GameViewDto("files", "Conflicts", "files"),
                ],
                Tools = Tools,
                LaunchPrograms = [new LaunchProgramDto("game", "openmw.exe", "OpenMW") { Tool = "openmw" }],
                // Each modlist plays from its own copy of the game folder (its Data Files mods go there, and openmw.cfg is
                // pointed at it). The archives, videos and music never change, so they're hard links to Steam's; the rest is copied.
                ModlistFolder = new ModlistFolderDto("Morrowind.exe") { Link = ["Data Files/*.bsa", "Data Files/Video/*", "Data Files/Music/*/*"] },
                // Games\Morrowind\<Modlist>\: root\ (its game copy), mods\<Mod>\, profiles\ (its openmw.cfg), overwrite\.
                ModlistLayout = new ModlistLayoutDto
                {
                    Folders = ["profiles", "overwrite"],
                    ModsFolder = "mods",
                    ProfileFiles = [new ProfileFileDto("config", "openmw.cfg", "profiles/openmw.cfg")],
                    CopyPatterns = ["*.esp", "*.esm", "*.omwaddon", "*.omwgame", "*.omwscripts", "*.ini", "*.cfg", "*.json", "*.toml", "*.yaml", "*.txt"],
                },
            },
        ]));

    // ------------------------------------------------------------------ installing

    public override Task<PlanInstallResult> PlanInstallAsync(PlanInstallParams request, CancellationToken cancellationToken)
    {
        var files = request.Files;
        // A FOMOD installer (a step-by-step options wizard): ModIt runs it and installs the chosen files into Data.
        if (files.Select(f => f.Replace('\\', '/')).Where(f => f.EndsWith("fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.Length).FirstOrDefault() is { } config)
        {
            return Task.FromResult(new PlanInstallResult { Rules = [], Fomod = new FomodDto(config[..^"fomod/ModuleConfig.xml".Length], "data") });
        }

        var prefix = WrapperPrefix(files);
        var inner = files.Select(f => f[prefix.Length..]).ToList();
        var notes = new List<string>();
        if (prefix.Length > 0)
        {
            notes.Add($"Removed the wrapper folder '{prefix.TrimEnd('/')}'.");
        }

        // "Data Files/…" (or "Data/…") inside the archive is the Data Files folder.
        var dataFolder = inner.Select(TopFolder).FirstOrDefault(t => t is not null && (t.Equals("Data Files", StringComparison.OrdinalIgnoreCase) || t.Equals("Data", StringComparison.OrdinalIgnoreCase)));
        if (dataFolder is not null && !HasDataContent(inner))
        {
            var outside = inner.Count(f => !f.StartsWith(dataFolder + "/", StringComparison.OrdinalIgnoreCase));
            if (outside > 0)
            {
                notes.Add($"{outside} file(s) outside the {dataFolder} folder (such as readmes) were not installed.");
            }

            return Plan([new MappingRuleDto(prefix + dataFolder, "data", "")], notes);
        }

        if (HasDataContent(inner))
        {
            return Plan([new MappingRuleDto(prefix.TrimEnd('/'), "data", "")], notes);
        }

        // Options in numbered folders ("00 Core", "01 Optional …"), as many Morrowind mods are packed: the core one goes in.
        var options = inner.Select(TopFolder).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(folder => HasDataContent(inner.Where(f => f.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)).Select(f => f[(folder.Length + 1)..]).ToList()))
            .ToList();
        var core = options.Count == 1 ? options
            : options.Where(o => o.StartsWith("00", StringComparison.Ordinal) || o.Contains("core", StringComparison.OrdinalIgnoreCase) || o.Contains("main", StringComparison.OrdinalIgnoreCase)).ToList();
        if (core.Count == 1)
        {
            var others = options.Where(o => o != core[0]).ToList();
            if (others.Count > 0)
            {
                notes.Add($"Installed the '{core[0]}' folder. Optional folders not installed: {string.Join(", ", others)}.");
            }

            return Plan([new MappingRuleDto(prefix + core[0], "data", "")], notes);
        }

        if (options.Count > 1)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError,
                $"This mod comes in several folders to choose from ({string.Join(", ", options.Take(6))}{(options.Count > 6 ? ", …" : "")}), and ModIt can't tell which one to use. " +
                "Unpack it, then add the folder you want as its own mod.", ErrorCodes.NotSupported);
        }

        // Nothing recognisable: everything goes into Data Files as it is.
        return Plan([new MappingRuleDto(prefix.TrimEnd('/'), "data", "")], notes);

        static Task<PlanInstallResult> Plan(List<MappingRuleDto> rules, List<string> notes) =>
            Task.FromResult(new PlanInstallResult { Rules = rules, StripSingleTopFolder = false, Notes = notes });
    }

    private static string? TopFolder(string file) => file.IndexOf('/', StringComparison.Ordinal) is var slash and > 0 ? file[..slash] : null;

    /// <summary>Plugins, archives or Data Files folders (meshes, textures…) at the top: these files belong in Data Files as they are.</summary>
    private static bool HasDataContent(IReadOnlyList<string> files) =>
        files.Any(f => !f.Contains('/', StringComparison.Ordinal) && (IsContent(f) || f.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase))) ||
        files.Any(f => TopFolder(f) is { } top && DataFolderNames.Contains(top));

    private static bool IsContent(string name) => ContentExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>A single top-level folder that isn't itself Data Files content (e.g. "MyMod_1.2/…") is a wrapper.</summary>
    private static string WrapperPrefix(IReadOnlyList<string> files)
    {
        var tops = files.Select(TopFolder).ToList();
        if (tops.Count == 0 || tops.Any(t => t is null))
        {
            return "";
        }

        var top = tops[0]!;
        return tops.All(t => t!.Equals(top, StringComparison.OrdinalIgnoreCase)) && !DataFolderNames.Contains(top) &&
               !top.Equals("Data Files", StringComparison.OrdinalIgnoreCase) && !top.Equals("Data", StringComparison.OrdinalIgnoreCase)
            ? top + "/" : "";
    }

    // ------------------------------------------------------------------ deploy: load order + openmw.cfg

    public override async Task<GenerateFilesResult> GenerateFilesAsync(GenerateFilesParams request, CancellationToken cancellationToken)
    {
        var data = request.Roots.Single(r => r.RootId == "data").Handle;
        var config = request.Roots.Single(r => r.RootId == "config").Handle;
        var diagnostics = new List<DiagnosticDto>();

        // The openmw.cfg the person had before ModIt (what ModIt rewrites from, so their settings stay).
        var cfg = (await SafeList(config, "", cancellationToken)).Contains(ConfigFile, StringComparer.OrdinalIgnoreCase)
            ? OpenMwConfig.Parse((await Host.ReadTextAsync(config, ConfigFile, 1024 * 1024, cancellationToken)).Text)
            : null;

        var present = (await Host.ListAsync(data, "", cancellationToken)).Where(IsContent).ToList();
        var byName = present.ToDictionary(n => n, n => n, StringComparer.OrdinalIgnoreCase);
        var providedBy = request.Files.Where(f => f.RootId == "data" && !f.RelPath.Contains('/', StringComparison.Ordinal))
            .GroupBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().ModName, StringComparer.OrdinalIgnoreCase);
        var priorityOf = request.Mods.ToDictionary(m => m.Name, m => m.Priority, StringComparer.OrdinalIgnoreCase);
        var wasActive = (cfg?.Content ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Active: the game's own masters, every plugin a mod of this modlist installed, and others in Data Files only if the
        // person had them turned on in OpenMW. What they chose on ModIt's Plugins page goes before that.
        var states = new Dictionary<string, bool>(request.LoadOrderStates, StringComparer.OrdinalIgnoreCase);
        var active = present.Where(n => OfficialMasters.Contains(n, StringComparer.OrdinalIgnoreCase) || (states.TryGetValue(n, out var on) ? on : providedBy.ContainsKey(n) || wasActive.Contains(n)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var valid = present.ToList();
        var failed = new List<string>();
        var masters = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, header) in await ReadHeadersAsync(data, present.Where(n => !n.EndsWith(".omwscripts", StringComparison.OrdinalIgnoreCase)).ToList(), cancellationToken))
        {
            if (header is null)
            {
                if (active.Remove(name))
                {
                    diagnostics.Add(new DiagnosticDto("error", "MW-BAD-PLUGIN", $"{name} is not a valid plugin file; it was left out of the load order."));
                }

                valid.Remove(name);
                failed.Add(name);
                continue;
            }

            masters[name] = header.Masters;
        }

        // Content from OpenMW's other data folders (set up outside ModIt) stays, in its place after the game's masters.
        var elsewhere = (cfg?.Content ?? []).Where(n => !byName.ContainsKey(n)).ToList();
        var official = OfficialMasters.Where(byName.ContainsKey).Select(n => byName[n]).ToList();

        bool IsMaster(string n) => n.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".omwgame", StringComparison.OrdinalIgnoreCase);
        int Priority(string n) => providedBy.TryGetValue(n, out var mod) && priorityOf.TryGetValue(mod, out var p) ? p : -1;
        IReadOnlyList<string> MastersOf(string n) => masters.TryGetValue(n, out var m) ? m : [];

        var placed = new HashSet<string>(official.Concat(elsewhere), StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        void Place(string plugin)
        {
            if (placed.Contains(plugin) || !visiting.Add(plugin))
            {
                return;
            }

            foreach (var master in MastersOf(plugin))
            {
                if (byName.TryGetValue(master, out var actual) && valid.Contains(actual) && active.Contains(actual) == active.Contains(plugin) && IsMaster(actual) == IsMaster(plugin))
                {
                    Place(actual);
                }
            }

            placed.Add(plugin);
            ordered.Add(plugin);
        }

        // Where the user put them in ModIt (new ones at the end), else by mod priority.
        var chosen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in request.LoadOrder)
        {
            chosen.TryAdd(name, chosen.Count);
        }

        foreach (var plugin in valid.OrderBy(n => IsMaster(n) ? 0 : 1).ThenBy(n => chosen.GetValueOrDefault(n, int.MaxValue)).ThenBy(Priority).ThenBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            Place(plugin);
        }

        var everything = official.Concat(elsewhere).Concat(ordered).ToList();
        bool IsActive(string n) => active.Contains(n) || !byName.ContainsKey(n);
        var loadOrder = everything.Where(IsActive).ToList();
        var problems = Diagnose(loadOrder, MastersOf, byName, elsewhere, diagnostics);
        var index = 0;
        var entries = everything.Select(name => new LoadOrderEntryDto(name, IsActive(name) ? "active" : "inactive")
        {
            Index = IsActive(name) ? $"{index++:X2}" : null,
            Kind = name.EndsWith(".omwscripts", StringComparison.OrdinalIgnoreCase) ? "Scripts" : IsMaster(name) ? "Master" : "Plugin",
            Mod = providedBy.GetValueOrDefault(name),
            Required = !byName.ContainsKey(name) || official.Contains(name),
            Movable = byName.ContainsKey(name) && !official.Contains(name),
            Masters = MastersOf(name),
            Notes = byName.ContainsKey(name) ? problems[name].ToList() : [new LoadOrderNoteDto("info", "It's in another of OpenMW's data folders. Turn it off in OpenMW's launcher.")],
        }).Concat(failed.Select(name => new LoadOrderEntryDto(name, "failed")
        {
            Mod = providedBy.GetValueOrDefault(name),
            Notes = [new LoadOrderNoteDto("error", "It isn't a valid plugin file, so it isn't loaded. Install its mod again.")],
        })).ToList();

        var unmanaged = ordered.Where(n => !providedBy.ContainsKey(n) && IsActive(n)).ToList();
        if (unmanaged.Count > 0)
        {
            diagnostics.Add(new DiagnosticDto("info", "MW-UNMANAGED", $"{unmanaged.Count} plugin(s) in Data Files weren't installed by ModIt ({string.Join(", ", unmanaged.Take(5))}{(unmanaged.Count > 5 ? ", …" : "")}); they stay on, as they were in OpenMW."));
        }

        if (cfg is null)
        {
            diagnostics.Add(new DiagnosticDto("warning", "MW-NO-CONFIG", "OpenMW isn't set up yet, so the load order wasn't written. Download OpenMW on the Tools page, run it once to import Morrowind, then deploy again."));
            return new GenerateFilesResult { Diagnostics = diagnostics, Order = loadOrder, LoadOrder = entries };
        }

        if (!cfg.HasData)
        {
            diagnostics.Add(new DiagnosticDto("warning", "MW-NO-DATA", "OpenMW's openmw.cfg doesn't list Morrowind's Data Files folder, so the game won't find your mods. Run OpenMW's launcher once and let it import Morrowind."));
        }

        // Archives: the person's own lines, then any a mod of this modlist installed, in mod order.
        var archives = cfg.Archives.ToList();
        foreach (var bsa in request.Files.Where(f => f.RootId == "data" && !f.RelPath.Contains('/', StringComparison.Ordinal) && f.RelPath.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(f => priorityOf.GetValueOrDefault(f.ModName, -1)).Select(f => f.RelPath))
        {
            if (!archives.Contains(bsa, StringComparer.OrdinalIgnoreCase))
            {
                archives.Add(bsa);
            }
        }

        return new GenerateFilesResult
        {
            // OpenMW reads Morrowind's Data Files from where this deploy puts it: a modlist's own copy of the game folder
            // when it plays from one (ModIt tells us the folder), otherwise the game folder, as before.
            Files = [new GeneratedFileDto("config", ConfigFile, cfg.Write(archives, loadOrder, request.Roots.Single(r => r.RootId == "data").Path))],
            Diagnostics = diagnostics,
            Order = loadOrder,
            LoadOrder = entries,
        };
    }

    private static ILookup<string, LoadOrderNoteDto> Diagnose(List<string> loadOrder, Func<string, IReadOnlyList<string>> mastersOf, Dictionary<string, string> present, List<string> elsewhere, List<DiagnosticDto> diagnostics)
    {
        var problems = new List<(string Plugin, LoadOrderNoteDto Note)>();
        var all = loadOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var plugin in loadOrder)
        {
            foreach (var master in mastersOf(plugin))
            {
                if (!all.Contains(master))
                {
                    var why = present.ContainsKey(master) ? "is turned off" : "isn't installed";
                    diagnostics.Add(new DiagnosticDto("error", "MW-MISSING-MASTER", $"{plugin} needs {master}, which {why}. The game won't start with it."));
                    problems.Add((plugin, new LoadOrderNoteDto("error", $"It needs {master}, which {why}. The game won't start with it.")));
                }
                else if (!loaded.Contains(master) && !elsewhere.Contains(master, StringComparer.OrdinalIgnoreCase))
                {
                    diagnostics.Add(new DiagnosticDto("error", "MW-MASTER-ORDER", $"{plugin} loads before its master {master} (a master file depends on a regular plugin)."));
                    problems.Add((plugin, new LoadOrderNoteDto("error", $"It loads before {master}, which it needs.")));
                }
            }

            loaded.Add(plugin);
        }

        return problems.ToLookup(p => p.Plugin, p => p.Note, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Reads plugin headers in batches: the first 64 KiB of a file covers its header record and master list.</summary>
    private async Task<List<(string Name, Tes3Header? Header)>> ReadHeadersAsync(string handle, List<string> names, CancellationToken cancellationToken)
    {
        const int Prefix = 64 * 1024;
        var results = new List<(string, Tes3Header?)>(names.Count);
        foreach (var batch in names.Chunk(500))
        {
            var reads = await Host.ReadBytesManyAsync(handle, batch, 0, Prefix, cancellationToken);
            for (var i = 0; i < batch.Length; i++)
            {
                var bytes = reads[i]?.Data;
                if (bytes is null || Tes3Header.DataSize(bytes) is not uint size)
                {
                    results.Add((batch[i], null));
                    continue;
                }

                var body = bytes.AsSpan(Tes3Header.HeaderSize);
                results.Add((batch[i], Tes3Header.Parse(body.Length > size ? body[..(int)size] : body)));
            }
        }

        return results;
    }

    private async Task<IReadOnlyList<string>> SafeList(string handle, string path, CancellationToken cancellationToken)
    {
        try
        {
            return await Host.ListAsync(handle, path, cancellationToken);
        }
        catch (RemoteRpcException)
        {
            return [];
        }
    }
}

/// <summary>
/// OpenMW's openmw.cfg: "key=value" lines, '#' comments. ModIt rewrites only the content= (load order) and fallback-archive=
/// (mod archives) lines; every other line stays as it was, in place.
/// </summary>
public sealed class OpenMwConfig
{
    private readonly List<string> _lines;
    private readonly string _newline;

    private OpenMwConfig(List<string> lines, string newline)
    {
        _lines = lines;
        _newline = newline;
    }

    public IReadOnlyList<string> Content => Values("content");

    public IReadOnlyList<string> Archives => Values("fallback-archive");

    public bool HasData => Values("data").Count > 0;

    public static OpenMwConfig Parse(string text)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return new OpenMwConfig(lines, newline);
    }

    private static string? KeyOf(string line)
    {
        var t = line.TrimStart();
        var eq = t.IndexOf('=', StringComparison.Ordinal);
        return t.StartsWith('#') || eq <= 0 ? null : t[..eq].Trim();
    }

    private List<string> Values(string key) =>
        _lines.Where(l => KeyOf(l) == key).Select(l => l[(l.IndexOf('=', StringComparison.Ordinal) + 1)..].Trim()).Where(v => v.Length > 0).ToList();

    /// <summary>
    /// The file with these archives and this load order: each list goes where its first line was (at the end if there was
    /// none), other lines unchanged.
    /// </summary>
    /// <param name="dataFiles">Where Morrowind's Data Files is for this deploy: the first data= line naming a "Data Files"
    /// folder is pointed there (it's the one OpenMW's import wrote). Null: data= lines unchanged.</param>
    public string Write(IReadOnlyList<string> archives, IReadOnlyList<string> content, string? dataFiles = null)
    {
        var output = new List<string>();
        var wroteArchives = false;
        var wroteContent = false;
        var wroteData = dataFiles is null;
        foreach (var line in _lines)
        {
            switch (KeyOf(line))
            {
                case "data" when !wroteData && IsDataFiles(line[(line.IndexOf('=', StringComparison.Ordinal) + 1)..]):
                    output.Add("data=" + Quote(dataFiles!));
                    wroteData = true;
                    break;
                case "fallback-archive":
                    if (!wroteArchives)
                    {
                        output.AddRange(archives.Select(a => "fallback-archive=" + a));
                        wroteArchives = true;
                    }

                    break;
                case "content":
                    if (!wroteContent)
                    {
                        output.AddRange(content.Select(c => "content=" + c));
                        wroteContent = true;
                    }

                    break;
                default:
                    output.Add(line);
                    break;
            }
        }

        if (!wroteArchives)
        {
            output.AddRange(archives.Select(a => "fallback-archive=" + a));
        }

        if (!wroteContent)
        {
            output.AddRange(content.Select(c => "content=" + c));
        }

        var text = new StringBuilder();
        foreach (var line in output)
        {
            text.Append(line).Append(_newline);
        }

        return text.ToString();
    }

    /// <summary>A data= value (quoted, with OpenMW's &amp; escapes, or bare) that names a folder called Data Files.</summary>
    public static bool IsDataFiles(string value)
    {
        var path = Unquote(value.Trim()).TrimEnd('/', '\\');
        return path.EndsWith("Data Files", StringComparison.OrdinalIgnoreCase) &&
               (path.Length == "Data Files".Length || path[^("Data Files".Length + 1)] is '/' or '\\');
    }

    /// <summary>A path as openmw.cfg writes one: in quotes, with &amp; and " escaped by a &amp;.</summary>
    public static string Quote(string path) => "\"" + path.Replace("&", "&&", StringComparison.Ordinal).Replace("\"", "&\"", StringComparison.Ordinal) + "\"";

    public static string Unquote(string value)
    {
        if (value.Length < 2 || value[0] != '"')
        {
            return value;
        }

        var result = new StringBuilder();
        for (var i = 1; i < value.Length; i++)
        {
            if (value[i] == '&' && i + 1 < value.Length)
            {
                result.Append(value[++i]);
            }
            else if (value[i] == '"')
            {
                break;
            }
            else
            {
                result.Append(value[i]);
            }
        }

        return result.ToString();
    }
}
