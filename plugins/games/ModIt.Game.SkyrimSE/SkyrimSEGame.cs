using System.Text;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Game.SkyrimSE;

/// <summary>
/// Skyrim Special Edition / Anniversary Edition (Steam 489830). GAME_INTEGRATION_SPEC.md §4.
/// Roots: "game" (install folder, SKSE), "data" (Data), "local" (%LOCALAPPDATA%\Skyrim Special Edition, Plugins.txt).
/// </summary>
public sealed class SkyrimSEGame : GamePlugin
{
    public const string SteamAppId = "489830";
    public const int MaxFullPlugins = 254;
    public const int MaxLightPlugins = 4096;
    private const int CurrentFormVersion = 44;

    /// <summary>Always loaded by the engine, in this order, before anything in Plugins.txt.</summary>
    public static readonly string[] OfficialMasters = ["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"];

    private static readonly string[] PluginExtensions = [".esm", ".esp", ".esl"];

    /// <summary>A mod's folder for files that go into the game folder itself (Mod Organizer's Root Builder convention).</summary>
    public const string RootFolder = "Root";

    /// <summary>What Play starts the game through when it's installed, and mods' requirements name.</summary>
    private const string ScriptExtender = "SKSE";

    private const string SkyUi = "SkyUI_SE.esp";

    /// <summary>Top-level names that mean "this archive's root is the Data folder".</summary>
    private static readonly HashSet<string> DataFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "meshes", "textures", "scripts", "interface", "sound", "music", "seq", "skse", "strings", "video", "lodsettings", "grass",
        "shadersfx", "source", "materials", "dialogueviews", "calientetools", "platform", "netscriptframework", "nemesis_engine", "pandora_engine",
    };

    /// <summary>
    /// Tools people use with Skyrim. Those with public GitHub releases are downloaded by ModIt (checked against GitHub's
    /// SHA-256). Nemesis and BodySlide are only on Nexus Mods and run from inside the Data folder, so they're installed as
    /// a mod of the modlist; Pandora is found there too when it was installed that way.
    /// </summary>
    public static readonly GameToolDto[] Tools =
    [
        new("loot", "LOOT", "Sorts your plugin load order and warns about known problems (dirty plugins, incompatibilities).")
        {
            Package = "loot/loot", Asset = @"^loot_[0-9.]+-win64\.7z$", Exe = "LOOT.exe",
            Arguments = ["--game=Skyrim Special Edition", "--game-path=${root:game}"], PageUrl = "https://loot.github.io/",
            Rerun = new ToolRerunDto("load-order", "mods with plugins") { Files = ["data/*.esp", "data/*.esm", "data/*.esl"] },
        },
        new("xedit", "SSEEdit (xEdit)", "Looks inside plugins: finds conflicts, cleans dirty plugins, makes patches.")
        {
            Package = "TES5Edit/TES5Edit", Asset = @"^xEdit\..*\.7z$", Exe = "xTESEdit64.exe", Arguments = ["-SSE"],
            PageUrl = "https://github.com/TES5Edit/TES5Edit",
        },
        new("pandora", "Pandora Behaviour Engine+", "Builds the animation behaviour files that animation mods need (the newer alternative to Nemesis).")
        {
            Package = "Monitor221hz/Pandora-Behaviour-Engine-Plus", Asset = @"^Pandora_Behaviour_Engine_v[0-9][^_]*\.zip$", Exe = "Pandora Behaviour Engine+.exe",
            // Without these it looks the game up in the registry and works on Steam's folder, not the modlist's.
            Arguments = ["--tesv:${root:game}", "-o", "${root:data}"],
            PageUrl = "https://github.com/Monitor221hz/Pandora-Behaviour-Engine-Plus", ModExe = "data/Pandora Behaviour Engine+.exe", Rerun = Behaviours,
        },
        new("synthesis", "Synthesis", "Runs patchers that build a patch plugin for your whole load order.")
        {
            Package = "Mutagen-Modding/Synthesis", Asset = @"^Synthesis\.zip$", Exe = "Synthesis.exe", PageUrl = "https://mutagen-modding.github.io/Synthesis/",
        },
        new("nemesis", "Nemesis Unlimited Behavior Engine", "Builds animation behaviour files (older; Pandora replaces it for most setups). Installed into the modlist from Nexus Mods.")
        {
            PageUrl = "https://www.nexusmods.com/skyrimspecialedition/mods/60033", ModExe = "data/Nemesis_Engine/Nemesis Unlimited Behavior Engine.exe",
            ModSource = "modit.source.nexus", ModPackage = "Project-New-Reign-Nemesis-Unlimited-Behavior-Engine-60033", Rerun = Behaviours,
            WorkFolders = ["${known:LocalAppData}/Nemesis"], // where it compiles its scripts
        },
        new("bodyslide", "BodySlide and Outfit Studio", "Builds body and outfit meshes for body mods. Installed into the modlist from Nexus Mods.")
        {
            PageUrl = "https://www.nexusmods.com/skyrimspecialedition/mods/201", ModExe = "data/CalienteTools/BodySlide/BodySlide x64.exe",
            ModSource = "modit.source.nexus", ModPackage = "BodySlide-and-Outfit-Studio-201",
        },
        new("dyndolod", "DynDOLOD and TexGen", "Builds distant terrain, object and tree detail (LOD). Published on Nexus Mods; always use the latest version.")
        {
            PageUrl = "https://www.nexusmods.com/skyrimspecialedition/mods/68518",
        },
    ];

    /// <summary>
    /// Mods that change animation behaviours: patches for Nemesis (which Pandora reads too) or Pandora, FNIS animation
    /// lists, and mods whose page asks for either engine. Their animations break until an engine has run with them.
    /// </summary>
    private static ToolRerunDto Behaviours => new("behaviours", "animation mods")
    {
        Files = ["data/Nemesis_Engine/mod/**", "data/Pandora_Engine/mod/**", "data/meshes/actors/**/FNIS_*_List.txt"],
        RequiredAs = ["Nemesis", "Pandora Behaviour", "Pandora Behavior"],
        WhenRemoved = true,
        Needed = true,
        Makes = // both engines write these when they succeed
        [
            "data/meshes/animationdatasinglefile.txt", "data/meshes/animationsetdatasinglefile.txt",
            "data/meshes/actors/character/behaviors/*.hkx", "data/meshes/actors/character/characters/*.hkx",
        ],
    };

    public override Task<GameReadLogsResult> ReadLogsAsync(GameReadLogsParams request, CancellationToken cancellationToken) =>
        SkyrimLogs.ReadAsync(Host, request, DateTimeOffset.UtcNow, cancellationToken);

    /// <summary>
    /// The order a sorting tool (LOOT) left in this modlist's Plugins.txt, by position; null when the file is ModIt's or
    /// the game's own, which start with a comment that such tools leave out.
    /// </summary>
    public static Dictionary<string, int>? SortedOrder(string? pluginsTxt)
    {
        var lines = (pluginsTxt ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || lines.Any(l => l[0] == '#'))
        {
            return null;
        }

        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in lines.Select(l => l.TrimStart('*')))
        {
            order.TryAdd(name, order.Count);
        }

        return order;
    }

    public override Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new GameDescribeResult(
        [
            new GameTypeInfo
            {
                GameType = "skyrimse",
                DisplayName = "Skyrim Special Edition",
                Description = "Data mods, SKSE, automatic plugin load order",
                Roots = new Dictionary<string, string>
                {
                    ["game"] = "",
                    ["data"] = "Data",
                    ["local"] = "${known:LocalAppData}/Skyrim Special Edition",
                },
                AddMode = "detect",
                SteamAppId = SteamAppId,
                RequiredFiles = ["SkyrimSE.exe"],
                LaunchUri = $"steam://rungameid/{SteamAppId}",
                GeneratesFiles = true,
                FileTypes =
                [
                    new FileTypeDto("mod", "Mods", "Files for the Data folder (plugins, meshes, textures, scripts…). Worked out from what's inside."),
                    new FileTypeDto("game-folder", "Game folder files", "Files that go next to SkyrimSE.exe, such as ENB or a script extender."),
                ],
                Views =
                [
                    new GameViewDto("overview", "Overview", "overview"),
                    new GameViewDto("mods", "Mods", "mods", Description: "Lower in the list wins when two mods replace the same file."),
                    new GameViewDto("plugins", "Plugins", "order", Description: "Plugin load order (ESM, ESL, ESP), worked out from each plugin's masters."),
                    new GameViewDto("browse", "Get mods", "browse"),
                    new GameViewDto("files", "Conflicts", "files"),
                ],
                Tools = Tools,
                LogsFolder = SkyrimLogs.Folder,
                LaunchPrograms = [new LaunchProgramDto("game", "skse64_loader.exe", ScriptExtender) { RequiredAs = ["SKSE", "Skyrim Script Extender"] }], // Play starts the game with SKSE when it's installed
                // Each modlist plays from its own copy of the game folder (SKSE, ENB and DLLs go there, never into Steam's
                // folder). The archives and videos never change, so they're hard links to Steam's; the rest is copied.
                ModlistFolder = new ModlistFolderDto("SkyrimSE.exe") { Link = ["Data/*.bsa", "Data/Video/*"] },
                // Games\Skyrim Special Edition\<Modlist>\: root\ (its game copy), mods\<Mod>\, profiles\ (its plugins.txt),
                // overwrite\ (files ModIt took out after something changed them). Plugins and configs are private copies:
                // tools (xEdit cleaning, configurators) change them in place. So are the behaviour engines' own folders,
                // scripts, behaviour files and skeletons: Nemesis rewrites them, and writes to copies of its templates, which fails
                // ("Failed to generate behavior") when they inherit the read-only flag of ModIt's links.
                ModlistLayout = new ModlistLayoutDto
                {
                    Folders = ["profiles", "overwrite"],
                    ModsFolder = "mods",
                    ProfileFiles = [new ProfileFileDto("local", "Plugins.txt", "profiles/plugins.txt")],
                    CopyPatterns = ["*.esp", "*.esm", "*.esl", "*.ini", "*.json", "*.toml", "*.yaml", "*.yml", "*.cfg", "*.txt",
                        "Nemesis_Engine/**", "Pandora_Engine/**", "scripts/Nemesis*.pex", "scripts/FNIS*.pex", "scripts/source/Nemesis*.psc", "scripts/source/FNIS*.psc",
                        "meshes/**/behaviors*/*", "meshes/**/characters*/*", "meshes/**/character*assets*/*.hkx", "meshes/**/character*assets*/*.xml"],
                    RemovedByTools = ["meshes/**/character*assets*/skeleton*.xml"], // Nemesis deletes the skeletons' .xml versions; the game never reads them
                },
                ManagerImport = new ManagerImportDto("Mod Organizer 2 or Vortex", "Choose the Mod Organizer 2 instance folder (the one with ModOrganizer.ini), or Vortex's Mod Staging Folder"),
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
        string Strip(string f) => f[prefix.Length..];
        var inner = files.Select(Strip).ToList();
        var notes = new List<string>();
        List<MappingRuleDto> rules;

        if (request.FileType == "game-folder")
        {
            // The uploader said these go next to the game itself (e.g. ENB); a Data folder inside still goes into Data.
            rules = inner.Any(f => f.StartsWith("Data/", StringComparison.OrdinalIgnoreCase))
                ? [new MappingRuleDto(prefix + "Data", "data", ""), new MappingRuleDto(prefix.TrimEnd('/'), "game", "")]
                : [new MappingRuleDto(prefix.TrimEnd('/'), "game", "")];
            return Task.FromResult(new PlanInstallResult { Rules = rules, StripSingleTopFolder = false, Notes = ["Game folder files (next to SkyrimSE.exe)."] });
        }

        if (inner.Any(f => f.Equals("skse64_loader.exe", StringComparison.OrdinalIgnoreCase)))
        {
            // Script extender: loader and DLLs go next to SkyrimSE.exe; its Data folder (scripts) into Data.
            rules = [new MappingRuleDto(prefix + "Data", "data", ""), new MappingRuleDto(prefix.TrimEnd('/'), "game", "")];
            notes.Add("Script extender: Play starts the game through skse64_loader.exe once it's deployed.");
        }
        else if (inner.Any(f => f.StartsWith("Data/", StringComparison.OrdinalIgnoreCase)))
        {
            rules = [new MappingRuleDto(prefix + "Data", "data", "")];
            var outside = inner.Count(f => !f.StartsWith("Data/", StringComparison.OrdinalIgnoreCase));
            if (outside > 0)
            {
                notes.Add($"{outside} file(s) outside the Data folder (such as readmes) were not installed.");
            }
        }
        else
        {
            rules = [new MappingRuleDto(prefix.TrimEnd('/'), "data", "")];
        }

        // A "Root" folder holds files for the game folder itself (next to SkyrimSE.exe), as Mod Organizer's Root Builder
        // does it: e.g. SKSE's loader and DLL, or an ENB. ModIt deploys them there like any other file (and takes them
        // out on undo), so nobody copies them in by hand. The first matching rule wins, so it goes first.
        if (inner.Any(f => f.StartsWith(RootFolder + "/", StringComparison.OrdinalIgnoreCase)))
        {
            var root = inner.First(f => f.StartsWith(RootFolder + "/", StringComparison.OrdinalIgnoreCase))[..RootFolder.Length];
            rules.Insert(0, new MappingRuleDto(prefix + root, "game", ""));
            notes.Add("Files in its Root folder go into the game folder (next to SkyrimSE.exe).");
        }

        if (prefix.Length > 0)
        {
            notes.Insert(0, $"Removed the wrapper folder '{prefix.TrimEnd('/')}'.");
        }

        if (inner.Any(f => f.Contains('/') == false && f.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase)) &&
            !inner.Any(f => PluginExtensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase))))
        {
            notes.Add("This mod has a .bsa archive but no plugin to load it; it may need another mod's plugin.");
        }

        return Task.FromResult(new PlanInstallResult
        {
            Rules = rules,
            StripSingleTopFolder = false, // a top-level "Data" folder must never be stripped
            Notes = notes,
        });
    }

    /// <summary>A single top-level folder that isn't itself Data content (e.g. "SkyUI_5_2/…") is a wrapper.</summary>
    private static string WrapperPrefix(IReadOnlyList<string> files)
    {
        string? top = null;
        foreach (var f in files)
        {
            var slash = f.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0)
            {
                return "";
            }

            var first = f[..slash];
            if (top is null)
            {
                top = first;
            }
            else if (!top.Equals(first, StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }
        }

        return top is null || top.Equals("Data", StringComparison.OrdinalIgnoreCase) || top.Equals(RootFolder, StringComparison.OrdinalIgnoreCase) || DataFolderNames.Contains(top) ? "" : top + "/";
    }

    // ------------------------------------------------------------------ importing another mod manager's mods

    public override Task<GameReadManagerFolderResult> ReadManagerFolderAsync(GameReadManagerFolderParams request, CancellationToken cancellationToken) =>
        ManagerFolders.ReadAsync(Host, request.Handle, cancellationToken);

    // ------------------------------------------------------------------ deploy: load order + Plugins.txt

    public override async Task<GenerateFilesResult> GenerateFilesAsync(GenerateFilesParams request, CancellationToken cancellationToken)
    {
        var data = request.Roots.Single(r => r.RootId == "data").Handle;
        var game = request.Roots.Single(r => r.RootId == "game").Handle;
        var diagnostics = new List<DiagnosticDto>();

        // Plugins present after deployment (Data folder top level only).
        var present = (await Host.ListAsync(data, "", cancellationToken))
            .Where(n => PluginExtensions.Any(e => n.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var byName = present.ToDictionary(n => n, n => n, StringComparer.OrdinalIgnoreCase);

        // Implicitly loaded: official masters, then Creation Club content listed in Skyrim.ccc (if present).
        var implicitOrder = OfficialMasters.Where(byName.ContainsKey).Select(n => byName[n]).ToList();
        var gameRoot = await Host.ListAsync(game, "", cancellationToken);
        if (gameRoot.Contains("Skyrim.ccc", StringComparer.OrdinalIgnoreCase))
        {
            var ccc = await Host.ReadTextAsync(game, "Skyrim.ccc", 256 * 1024, cancellationToken);
            foreach (var line in ccc.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                if (byName.TryGetValue(line, out var actual) && !implicitOrder.Contains(actual, StringComparer.OrdinalIgnoreCase))
                {
                    implicitOrder.Add(actual);
                }
            }
        }

        // Which mod provides each plugin, and that mod's priority.
        var priorityOf = request.Mods.ToDictionary(m => m.Name, m => m.Priority, StringComparer.OrdinalIgnoreCase);
        var providedBy = request.Files.Where(f => f.RootId == "data" && !f.RelPath.Contains('/'))
            .GroupBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().ModName, StringComparer.OrdinalIgnoreCase);

        var headers = new Dictionary<string, PluginHeader>(StringComparer.OrdinalIgnoreCase);
        var read = await ReadHeadersAsync(data, present.ToList(), cancellationToken);
        foreach (var (name, header) in read)
        {
            if (header is null)
            {
                diagnostics.Add(new DiagnosticDto("error", "SKY-BAD-PLUGIN", $"{name} is not a valid plugin file; it was left out of the load order."));
                continue;
            }

            headers[name] = header;
        }

        bool IsMaster(string n) => headers[n].IsMasterFlagged || n.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
        bool IsLight(string n) => headers[n].IsLightFlagged || n.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
        int Priority(string n) => providedBy.TryGetValue(n, out var mod) && priorityOf.TryGetValue(mod, out var p) ? p : -1;

        // Others: masters before regular plugins; within each group as the user ordered them in ModIt or a tool sorted them,
        // whichever came last (new ones at the end), else by mod priority; masters of a plugin before it.
        var sorted = SortedOrder(request.Kept.FirstOrDefault(f => f.RootId == "local" && f.RelPath.Equals("Plugins.txt", StringComparison.OrdinalIgnoreCase))?.Content);
        Dictionary<string, int>? chosen = null;
        if (request.LoadOrder.Count > 0 && (sorted is null || !request.KeptChanged))
        {
            sorted = null;
            chosen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in request.LoadOrder)
            {
                chosen.TryAdd(name, chosen.Count);
            }
        }

        var places = chosen ?? sorted;
        var implicitSet = implicitOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = headers.Keys.Where(n => !implicitSet.Contains(n))
            .OrderBy(n => IsMaster(n) ? 0 : 1).ThenBy(n => places?.GetValueOrDefault(n, int.MaxValue) ?? 0).ThenBy(Priority).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        var ordered = new List<string>();
        var placed = new HashSet<string>(implicitSet, StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Place(string plugin)
        {
            if (placed.Contains(plugin) || !visiting.Add(plugin))
            {
                return;
            }

            foreach (var master in headers[plugin].Masters)
            {
                if (headers.ContainsKey(master) && !placed.Contains(master) && IsMaster(master) == IsMaster(plugin))
                {
                    Place(byName[master]);
                }
            }

            placed.Add(plugin);
            ordered.Add(plugin);
        }

        foreach (var plugin in candidates)
        {
            Place(plugin);
        }

        // Turned off on ModIt's Plugins page: listed in Plugins.txt without the *, so the game leaves them out.
        var off = request.LoadOrderStates.Where(s => !s.Value && !implicitSet.Contains(s.Key)).Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var everything = implicitOrder.Where(headers.ContainsKey).Concat(ordered).ToList();
        var loadOrder = everything.Where(n => !off.Contains(n)).ToList();
        var problems = Diagnose(loadOrder, headers, IsLight, diagnostics);
        int full = 0, light = 0;
        var entries = everything.Select(name =>
        {
            var active = !off.Contains(name);
            var notes = problems[name].ToList();
            if (!active)
            {
                notes.AddRange(headers[name].Masters.Where(m => !headers.ContainsKey(m)).Select(m => new LoadOrderNoteDto("info", $"It needs {m}, which isn't installed.")));
            }

            if (headers[name].FormVersion is > 0 and < CurrentFormVersion and var version && !implicitSet.Contains(name))
            {
                notes.Add(new LoadOrderNoteDto(active ? "warning" : "info", $"It was saved for the original Skyrim (form {version}, not {CurrentFormVersion}). Look for a Special Edition version on its mod's page."));
            }

            return new LoadOrderEntryDto(name, active ? "active" : "inactive")
            {
                Index = !active ? null : IsLight(name) ? $"FE:{light++:X3}" : $"{full++:X2}",
                Kind = (IsMaster(name), IsLight(name)) switch { (true, true) => "Light master", (true, _) => "Master", (_, true) => "Light", _ => "Plugin" },
                Mod = providedBy.GetValueOrDefault(name),
                Required = implicitSet.Contains(name),
                Movable = !implicitSet.Contains(name),
                Masters = headers[name].Masters,
                Notes = notes,
            };
        }).Concat(read.Where(r => r.Header is null).Select(r => new LoadOrderEntryDto(r.Name, "failed")
        {
            Mod = providedBy.GetValueOrDefault(r.Name),
            Notes = [new LoadOrderNoteDto("error", "It isn't a valid plugin file, so it isn't loaded. Install its mod again.")],
        })).ToList();

        var unmanaged = ordered.Where(n => !providedBy.ContainsKey(n) && !off.Contains(n)).ToList();
        if (unmanaged.Count > 0)
        {
            diagnostics.Add(new DiagnosticDto("info", "SKY-UNMANAGED", $"{unmanaged.Count} plugin(s) in Data weren't installed by ModIt ({string.Join(", ", unmanaged.Take(5))}{(unmanaged.Count > 5 ? ", …" : "")}); they were kept active."));
        }

        // Mods that need the script extender, by their own files (ModIt adds the ones whose page says so): SKSE plugins or
        // their settings and data, SkyUI (its scripts are SKSE's), and anything built on SkyUI's plugin.
        var needSkse = request.Files.Where(f => f.RootId == "data" && f.RelPath.StartsWith("SKSE/Plugins/", StringComparison.OrdinalIgnoreCase)).Select(f => f.ModName)
            .Concat(headers.Where(h => h.Key.Equals(SkyUi, StringComparison.OrdinalIgnoreCase) || h.Value.Masters.Contains(SkyUi, StringComparer.OrdinalIgnoreCase))
                .Select(h => providedBy.GetValueOrDefault(h.Key)).OfType<string>())
            .Where(m => m.Length > 0 && !m.Equals(ScriptExtender, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(m => new ModRequiresDto(m, ScriptExtender)).ToList();

        // SKSE plugins no mod in the modlist brought (ModIt warns about the mods').
        var fromMods = request.Files.Where(f => f.RootId == "data").Select(f => f.RelPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var skseDlls = (await SafeList(data, "SKSE/Plugins", cancellationToken))
            .Count(n => n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !fromMods.Contains("SKSE/Plugins/" + n));
        var hasLoader = gameRoot.Contains("skse64_loader.exe", StringComparer.OrdinalIgnoreCase) ||
                        request.Files.Any(f => f.RootId == "game" && f.RelPath.Equals("skse64_loader.exe", StringComparison.OrdinalIgnoreCase));
        if (skseDlls > 0 && !hasLoader)
        {
            diagnostics.Add(new DiagnosticDto("warning", "SKY-SKSE-MISSING", $"{skseDlls} SKSE plugin(s) are installed but the Skyrim Script Extender (skse64_loader.exe) isn't; they won't load."));
        }
        else if (hasLoader)
        {
            diagnostics.Add(new DiagnosticDto("info", "SKY-SKSE-LAUNCH", "SKSE is installed: Play starts the game through skse64_loader.exe, so SKSE plugins load."));
        }

        // SKSE plugins made for another game version: SKSE would refuse them at the next start.
        if (Version.TryParse(request.GameFileVersion, out var gameVersion))
        {
            var dlls = request.Files.Where(f => f.RootId == "data" && SkyrimLogs.IsPluginPath(f.RelPath)).DistinctBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase).ToList();
            var plugins = await SksePlugin.ReadAllAsync(Host, data, dlls.Select(d => d.RelPath).ToList(), cancellationToken);
            diagnostics.AddRange(SkyrimLogs.WrongVersion(dlls.Where(d => plugins.TryGetValue(d.RelPath, out var p) && SksePlugin.IsForAnotherVersion(p, gameVersion))
                .Select(d => (d.RelPath[(d.RelPath.LastIndexOf('/') + 1)..], d.ModName)).ToList(), $"Skyrim {gameVersion}"));
        }

        // Written the way the sorting tool does (no comment), so its order is still known next time.
        var newLine = sorted is null ? "\r\n" : "\n";
        var text = new StringBuilder(sorted is null ? "# This file is used by Skyrim to keep track of your downloaded content.\r\n# Please do not modify this file.\r\n" : "");
        foreach (var plugin in ordered)
        {
            text.Append(off.Contains(plugin) ? "" : "*").Append(plugin).Append(newLine);
        }

        if (sorted is not null)
        {
            diagnostics.Add(new DiagnosticDto("info", "SKY-SORTED", "The plugin order set by LOOT (or another tool) is kept; new plugins load after it."));
        }

        return new GenerateFilesResult
        {
            Files = [new GeneratedFileDto("local", "Plugins.txt", text.ToString())],
            Diagnostics = diagnostics,
            Order = loadOrder,
            LoadOrder = entries,
            Requires = needSkse,
        };
    }

    /// <summary>What's wrong with the plugins that load: for the Overview, and returned by plugin for the Plugins page.</summary>
    private static ILookup<string, LoadOrderNoteDto> Diagnose(List<string> loadOrder, Dictionary<string, PluginHeader> headers, Func<string, bool> isLight, List<DiagnosticDto> diagnostics)
    {
        var problems = new List<(string Plugin, LoadOrderNoteDto Note)>();
        var active = loadOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var plugin in loadOrder)
        {
            foreach (var master in headers[plugin].Masters)
            {
                if (!active.Contains(master))
                {
                    var why = headers.ContainsKey(master) ? "is turned off" : "isn't installed";
                    diagnostics.Add(new DiagnosticDto("error", "SKY-MISSING-MASTER", $"{plugin} needs {master}, which {why}. The game will crash on start."));
                    problems.Add((plugin, new LoadOrderNoteDto("error", $"It needs {master}, which {why}. The game will crash on start.")));
                }
                else if (!loaded.Contains(master))
                {
                    diagnostics.Add(new DiagnosticDto("error", "SKY-MASTER-ORDER", $"{plugin} loads before its master {master} (a master-flagged plugin depends on a regular one)."));
                    problems.Add((plugin, new LoadOrderNoteDto("error", $"It loads before {master}, which it needs.")));
                }
            }

            loaded.Add(plugin);
        }

        var light = loadOrder.Count(isLight);
        var full = loadOrder.Count - light;
        if (full > MaxFullPlugins)
        {
            diagnostics.Add(new DiagnosticDto("error", "SKY-TOO-MANY", $"{full} full plugins are active; Skyrim supports at most {MaxFullPlugins}. Disable some, or use light (ESL) versions."));
        }

        if (light > MaxLightPlugins)
        {
            diagnostics.Add(new DiagnosticDto("error", "SKY-TOO-MANY-LIGHT", $"{light} light plugins are active; Skyrim supports at most {MaxLightPlugins}."));
        }

        return problems.ToLookup(p => p.Plugin, p => p.Note, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads plugin headers in batches (one host call per 500 plugins): the first 16 KiB of each file covers almost
    /// every TES4 header; the rare larger one (huge master lists) gets a follow-up read.
    /// </summary>
    private async Task<List<(string Name, PluginHeader? Header)>> ReadHeadersAsync(string handle, List<string> names, CancellationToken cancellationToken)
    {
        const int Prefix = 16 * 1024;
        var results = new List<(string, PluginHeader?)>(names.Count);
        foreach (var batch in names.Chunk(500))
        {
            var reads = await Host.ReadBytesManyAsync(handle, batch, 0, Prefix, cancellationToken);
            for (var i = 0; i < batch.Length; i++)
            {
                var bytes = reads[i]?.Data;
                if (bytes is null || PluginHeader.DataSize(bytes) is not uint size || size > 4 * 1024 * 1024)
                {
                    results.Add((batch[i], null));
                    continue;
                }

                var body = bytes.AsSpan(PluginHeader.HeaderSize).ToArray();
                if (body.Length < size && reads[i]!.FileLength > bytes.Length)
                {
                    var rest = await Host.ReadBytesAsync(handle, batch[i], PluginHeader.HeaderSize, (int)Math.Min(size, 1024 * 1024), cancellationToken);
                    body = rest.Data;
                }
                else if (body.Length > size)
                {
                    body = body[..(int)size];
                }

                results.Add((batch[i], PluginHeader.Parse(bytes[..PluginHeader.HeaderSize], body)));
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
