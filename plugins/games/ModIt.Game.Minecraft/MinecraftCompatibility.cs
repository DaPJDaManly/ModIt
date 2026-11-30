using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;

namespace ModIt.Game.Minecraft;

/// <summary>
/// Checks an instance's mods before each deploy, from what each .jar says about itself (fabric.mod.json,
/// quilt.mod.json, META-INF/neoforge.mods.toml, META-INF/mods.toml): mods it requires that aren't there (or are the
/// wrong version), mods it says it can't run with, mods made for another mod loader, and mods made for another
/// Minecraft version. Nothing is downloaded and no files are written; the results are shown as problems.
/// </summary>
public sealed partial class MinecraftGame
{
    /// <summary>One mod's declared requirement or incompatibility: Kind is required, optional, breaks, conflicts.</summary>
    public sealed record ModDependency(string Id, string? Range, string Kind)
    {
        /// <summary>The mod author's own explanation, when the description gives one (mods.toml "reason").</summary>
        public string? Reason { get; init; }
    }

    /// <summary>A mod declared inside a jar, for one loader.</summary>
    public sealed record DeclaredMod(string Loader, string Id, string? Name, string? Version, IReadOnlyList<string> Provides, IReadOnlyList<ModDependency> Dependencies);

    /// <summary>What a jar contains: its mods (per loader) and the names of jars bundled inside it.</summary>
    public sealed record JarInfo(string File, IReadOnlyList<DeclaredMod> Mods, IReadOnlyList<string> Bundled)
    {
        /// <summary>Loaders that will refuse the jar outright (e.g. its neoforge.mods.toml has no modLoader line).</summary>
        public IReadOnlySet<string> InvalidFor { get; init; } = new HashSet<string>();

        /// <summary>Mods in jars bundled inside this one (by the bundled jar's path); the loader loads them too.</summary>
        public IReadOnlyList<(string Path, DeclaredMod Mod)> NestedMods { get; init; } = [];
    }

    private static readonly string[] JarMetadata = ["fabric.mod.json", "quilt.mod.json", "META-INF/neoforge.mods.toml", "META-INF/mods.toml", "META-INF/MANIFEST.MF"];

    /// <summary>Ids the game and the loaders provide themselves.</summary>
    private static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "java", "fabricloader", "fabric-loader", "quilt_loader", "neoforge", "forge", "fml", "javafml", "lowcodefml", "mixinextras", "mixin",
    };

    public override async Task<GenerateFilesResult> GenerateFilesAsync(GenerateFilesParams request, CancellationToken cancellationToken)
    {
        var root = request.Roots.FirstOrDefault(r => r.RootId == "instance");
        if (root is null)
        {
            return new GenerateFilesResult();
        }

        var loader = request.Settings.GetValueOrDefault("loader") is { Length: > 0 } l ? l : "";
        var gameVersion = request.Settings.GetValueOrDefault("gameVersion")?.Trim() ?? "";

        // The loader version: as chosen, or (an instance made before it was recorded) as the game's last log says.
        var loaderVersion = request.Settings.GetValueOrDefault("loaderVersion") is { Length: > 0 } lv ? lv : null;
        var found = new Dictionary<string, string>();
        if (loaderVersion is null && await LoaderVersionFromLogAsync(root.Handle, loader, cancellationToken) is { } logged)
        {
            loaderVersion = logged;
            found["loaderVersion"] = logged;
        }

        IReadOnlyList<string> names;
        try
        {
            names = await Host.ListAsync(root.Handle, "mods", cancellationToken);
        }
        catch (RemoteRpcException)
        {
            return new GenerateFilesResult { FoundSettings = found }; // no mods folder
        }

        var jars = names.Where(n => n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Select(n => "mods/" + n).ToList();
        var infos = new List<JarInfo>();
        foreach (var chunk in jars.Chunk(400))
        {
            var results = await Host.ReadArchiveTextAsync(new FsReadArchiveTextParams(root.Handle, chunk, JarMetadata, 256 * 1024)
            {
                ListPrefixes = ["META-INF/jars/", "META-INF/jarjar/"],
                NestedPrefixes = ["META-INF/jars/", "META-INF/jarjar/"], // bundled mods count, with their own descriptions
            }, cancellationToken);
            for (var i = 0; i < chunk.Length && i < results.Count; i++)
            {
                if (results[i] is { } r)
                {
                    infos.Add(ReadJar(Path.GetFileName(chunk[i]), r.Entries, r.Listed.Concat(r.NestedListed.Values.SelectMany(x => x)).ToList(), r.Nested));
                }
            }
        }

        // Which ModIt mod each jar belongs to, so fixes can name it.
        var modOfFile = request.Files.Where(x => x.RootId == "instance" && x.RelPath.Replace('\\', '/').StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => Path.GetFileName(x.RelPath), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().ModName, StringComparer.OrdinalIgnoreCase);
        var requires = new List<ModRequiresDto>();
        var problems = Check(infos, loader, gameVersion, modOfFile, requires, loaderVersion);
        if (await CheckCrashAsync(root.Handle, infos, modOfFile, cancellationToken) is { } crash)
        {
            problems.Insert(0, crash); // the game's own word on what broke comes first
        }

        if (await CheckServersAsync(root.Handle, cancellationToken) is { } servers)
        {
            problems.Add(servers);
        }

        return new GenerateFilesResult { Diagnostics = problems, Requires = requires.Distinct().ToList(), FoundSettings = found };
    }

    /// <summary>The dependency id a mod uses for the instance's own mod loader.</summary>
    private static bool IsLoaderId(string id, string loader) => loader switch
    {
        "fabric" => id is "fabricloader" or "fabric-loader",
        "quilt" => id is "quilt_loader",
        "neoforge" => id is "neoforge",
        "forge" => id is "forge",
        _ => false,
    };

    public static string LoaderName(string loader) => loader switch
    {
        "fabric" => "Fabric Loader",
        "quilt" => "Quilt Loader",
        "neoforge" => "NeoForge",
        "forge" => "Forge",
        _ => loader,
    };

    /// <summary>
    /// The loader version the game last started with, from logs/latest.log: Fabric and Quilt write "Loading Minecraft
    /// 1.21.1 with Fabric Loader 0.16.9"; (Neo)Forge pass "--fml.neoForgeVersion, 21.1.77" / "--fml.forgeVersion, 47.3.0".
    /// </summary>
    private async Task<string?> LoaderVersionFromLogAsync(string handle, string loader, CancellationToken cancellationToken)
    {
        string text;
        try
        {
            text = (await Host.ReadTextAsync(handle, "logs/latest.log", 256 * 1024, cancellationToken)).Text;
        }
        catch (Exception ex) when (ex is RpcErrorException or RemoteRpcException)
        {
            return null; // the game hasn't run yet
        }

        return LoaderVersionInLog(text, loader);
    }

    public static string? LoaderVersionInLog(string text, string loader)
    {
        var pattern = loader switch
        {
            "fabric" => @"with Fabric Loader (\S+)",
            "quilt" => @"with Quilt Loader (\S+)",
            "neoforge" => @"--fml\.neoForgeVersion, ([^,\]\s]+)",
            "forge" => @"--fml\.forgeVersion, ([^,\]\s]+)",
            _ => null,
        };
        var m = pattern is null ? null : System.Text.RegularExpressions.Regex.Match(text, pattern);
        return m is { Success: true } && LoaderVersionPattern().IsMatch(m.Groups[1].Value) ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// Everything a jar declares, from the metadata entries read out of it, and (one level deep) the jars bundled in it.
    /// Entries named "bundled.jar!/fabric.mod.json" count as <paramref name="nested"/> too.
    /// </summary>
    public static JarInfo ReadJar(string file, IReadOnlyDictionary<string, string> entries, IReadOnlyList<string> listed,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? nested = null)
    {
        var (mods, invalid) = ReadMods(entries);
        var inside = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (path, found) in nested ?? new Dictionary<string, IReadOnlyDictionary<string, string>>())
        {
            inside[path] = new Dictionary<string, string>(found, StringComparer.Ordinal);
        }

        foreach (var (key, text) in entries.Where(e => e.Key.Contains("!/", StringComparison.Ordinal)))
        {
            var cut = key.IndexOf("!/", StringComparison.Ordinal);
            if (!inside.TryGetValue(key[..cut], out var found))
            {
                inside[key[..cut]] = found = new Dictionary<string, string>(StringComparer.Ordinal);
            }

            found[key[(cut + 2)..]] = text;
        }

        var nestedMods = inside.SelectMany(n => ReadMods(n.Value).Mods.Select(m => (n.Key, m))).ToList();
        var bundled = listed.Where(n => n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Select(n => Path.GetFileName(n)).ToList();
        return new JarInfo(file, mods, bundled) { InvalidFor = invalid, NestedMods = nestedMods };
    }

    private static (List<DeclaredMod> Mods, HashSet<string> Invalid) ReadMods(IReadOnlyDictionary<string, string> entries)
    {
        var mods = new List<DeclaredMod>();
        var invalid = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (entries.TryGetValue("META-INF/neoforge.mods.toml", out var neoToml) && !HasModLoader(neoToml))
            {
                invalid.Add("neoforge");
            }

            if (entries.TryGetValue("quilt.mod.json", out var quilt))
            {
                mods.AddRange(ParseQuiltMod(quilt));
            }

            if (entries.TryGetValue("fabric.mod.json", out var fabric))
            {
                mods.AddRange(ParseFabricMod(fabric));
            }

            var manifestVersion = entries.TryGetValue("META-INF/MANIFEST.MF", out var manifest) ? ManifestVersion(manifest) : null;
            if (entries.TryGetValue("META-INF/neoforge.mods.toml", out var neo))
            {
                mods.AddRange(ParseTomlMods(neo, "neoforge", manifestVersion));
            }

            if (entries.TryGetValue("META-INF/mods.toml", out var forge))
            {
                mods.AddRange(ParseTomlMods(forge, "forge", manifestVersion));
            }
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            // unreadable metadata: the jar is treated as unknown
        }

        return (mods, invalid);
    }

    /// <summary>The loader settings at the top of a mods.toml, before any table, include modLoader (FML refuses the file otherwise).</summary>
    private static bool HasModLoader(string toml)
    {
        foreach (var raw in toml.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                return false;
            }

            if (line.StartsWith("modLoader", StringComparison.Ordinal) && line.Contains('=', StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The problems in a set of jars for an instance with this loader and Minecraft version, each with one-click fixes.
    /// <paramref name="modOfFile"/> maps a jar's file name to the ModIt mod it belongs to (fixes name mods by that).
    /// </summary>
    public static List<DiagnosticDto> Check(IReadOnlyList<JarInfo> jars, string loader, string gameVersion, IReadOnlyDictionary<string, string>? modOfFile = null,
        List<ModRequiresDto>? requires = null, string? loaderVersion = null)
    {
        var problems = new List<DiagnosticDto>();
        string? ModOf(JarInfo jar) => modOfFile is null ? Path.GetFileNameWithoutExtension(jar.File) : modOfFile.GetValueOrDefault(jar.File);
        static string Short(JarInfo jar, DeclaredMod? mod) => Clip(mod?.Name is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(jar.File), 40);

        DiagnosticActionDto? Remove(JarInfo jar, DeclaredMod? mod) =>
            ModOf(jar) is { } m ? new DiagnosticActionDto("remove", $"Remove {Short(jar, mod)}") { Mods = [m] } : null;
        DiagnosticActionDto? ChangeVersion(JarInfo jar, DeclaredMod? mod, string label, string? range = null, string? modId = null) =>
            ModOf(jar) is { } m ? new DiagnosticActionDto("change-version", Clip(label, 60)) { Mods = [m], Range = range, ModId = modId ?? mod?.Id } : null; // ModId: whose version Range is about
        static IReadOnlyList<DiagnosticActionDto> Actions(params DiagnosticActionDto?[] actions) => actions.OfType<DiagnosticActionDto>().ToList();
        // Any version made for this loader and Minecraft version fixes it, so ModIt may switch without asking.
        static DiagnosticActionDto? Fitting(DiagnosticActionDto? action) => action is null ? null : action with { AnyFittingVersion = true };

        // Jars bundled inside others, and jars with no mod description of their own (language providers and
        // bootstrappers such as Kotlin for Forge or Sinytra Connector), count by their file names.
        var bundled = jars.SelectMany(j => j.Bundled).Concat(jars.Where(j => j.Mods.Count == 0).Select(j => j.File))
            .Select(BundledId).Where(id => id.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasConnector = bundled.Contains("connector") || jars.Any(j => j.Mods.Any(m => m.Id is "connector" or "connectormod"));

        // Which declaration of each jar applies: the one for this instance's loader (Quilt also runs Fabric mods).
        var active = new List<(JarInfo Jar, DeclaredMod Mod)>();
        foreach (var jar in jars)
        {
            if (jar.Mods.Count == 0)
            {
                continue; // not a mod jar ModIt can read (a library, or a very old mod)
            }

            var loaders = jar.Mods.Select(m => m.Loader).Distinct(StringComparer.Ordinal).ToList();
            var usable = loader.Length == 0 ? loaders : loaders.Where(x => Compatible(loader, x)).ToList();
            if (usable.Count == 0 && loader == "neoforge" && loaders.Contains("fabric") && hasConnector)
            {
                usable = ["fabric"]; // Sinytra Connector runs Fabric mods on NeoForge
            }

            var name = DisplayName(jar, jar.Mods[0]);
            var plainName = Plain(jar.Mods[0]);
            if (usable.Count > 0 && jar.InvalidFor.Contains(usable[0]))
            {
                problems.Add(new DiagnosticDto("error", "invalid-mod", $"{plainName} isn't a valid {Display(usable[0])} mod file, so the game won't start with it.")
                {
                    Details = $"{name} has a {Display(usable[0])} mod description that the loader can't use (it has no modLoader line). This usually means the file is made for a different Minecraft version. " +
                              $"Get a version made for Minecraft {gameVersion}, or remove it.",
                    Actions = Actions(Fitting(ChangeVersion(jar, jar.Mods[0], $"Get a version for {gameVersion}")), Remove(jar, jar.Mods[0])),
                });
                continue;
            }

            if (usable.Count == 0)
            {
                var forgeOnOldNeo = loader == "neoforge" && loaders.Contains("forge") && gameVersion.StartsWith("1.20.1", StringComparison.Ordinal);
                var madeFor = string.Join(" / ", loaders.Select(Display));
                problems.Add(new DiagnosticDto(forgeOnOldNeo ? "warning" : "error", "wrong-loader",
                    forgeOnOldNeo ? $"{plainName} is a {madeFor} mod; it may not work with NeoForge." : $"{plainName} is a {madeFor} mod, but this modlist uses {Display(loader)}.")
                {
                    Details = $"{name} only has a mod description for {madeFor}, and this modlist runs {Display(loader)}{(forgeOnOldNeo ? ". NeoForge for 1.20.1 runs most Forge mods, but not all" : ", so the game won't load it")}. " +
                              $"Get its {Display(loader)} version, or remove it.",
                    Actions = Actions(Fitting(ChangeVersion(jar, jar.Mods[0], $"Get the {Display(loader)} version")), Remove(jar, jar.Mods[0])),
                });
                if (!forgeOnOldNeo)
                {
                    continue;
                }

                usable = ["forge"];
            }

            foreach (var mod in jar.Mods.Where(m => m.Loader == usable[0]))
            {
                active.Add((jar, mod));
            }
        }

        // Mods bundled inside the jars that load (NeoForge's jar-in-jar, Fabric's nested jars): the loader loads them too.
        // Fixes for them act on the jar that includes them ("Change Sable version" for the Veil inside Sable).
        var outerMain = active.GroupBy(a => a.Jar).ToDictionary(g => g.Key, g => g.First().Mod);
        var nested = new List<(JarInfo Jar, DeclaredMod Mod, string Name)>();
        foreach (var (jar, main) in outerMain)
        {
            var ownIds = active.Where(a => a.Jar == jar).Select(a => a.Mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var group in jar.NestedMods.GroupBy(n => n.Path))
            {
                // Like a top-level jar: the loader reads its own description, and Fabric's only via Sinytra Connector
                // when there's none for it.
                var loaders = group.Select(n => n.Mod.Loader).Distinct(StringComparer.Ordinal).ToList();
                var use = loader.Length == 0 ? loaders.FirstOrDefault()
                    : loaders.FirstOrDefault(x => string.Equals(x, loader, StringComparison.Ordinal))
                      ?? loaders.FirstOrDefault(x => Compatible(loader, x))
                      ?? (loader == "neoforge" && hasConnector && loaders.Contains("fabric") ? "fabric" : null);
                foreach (var (_, mod) in group.Where(n => n.Mod.Loader == use))
                {
                    // A jar that wraps its own mod (the real one bundled inside) is checked once, as the jar.
                    if (!ownIds.Contains(mod.Id))
                    {
                        nested.Add((jar, mod, $"{Plain(mod)} {mod.Version} (bundled inside {Plain(main)}, {jar.File})"));
                    }
                }
            }
        }

        // What's present: each mod's id and the ids it also provides. When a mod is there more than once (e.g. bundled in
        // two mods), the loader uses the newest, so that's the version checked. Plain: its name; Host: the profile's mod
        // that includes it, when it's bundled.
        var present = new Dictionary<string, (string? Version, string Name, string Plain, string? Host, JarInfo Jar, DeclaredMod Mod)>(StringComparer.OrdinalIgnoreCase);
        var all = active.Select(a => (a.Jar, a.Mod, Name: DisplayName(a.Jar, a.Mod), Host: (string?)null, Owner: a.Mod))
            .Concat(nested.Select(n => (n.Jar, n.Mod, n.Name, Host: (string?)Plain(outerMain[n.Jar]), Owner: outerMain[n.Jar])));
        foreach (var (jar, mod, name, host, owner) in all)
        {
            foreach (var id in mod.Provides.Prepend(mod.Id))
            {
                if (!present.TryGetValue(id, out var current) || (mod.Version is { } v && current.Version is { } cv && CompareVersions(v, cv) > 0))
                {
                    present[id] = (mod.Version, name, Plain(mod), host, jar, owner);
                }
            }
        }

        var versions = present.ToDictionary(p => p.Key, p => p.Value.Version is { } v ? new List<string> { v } : [], StringComparer.OrdinalIgnoreCase);
        foreach (var dup in active.GroupBy(a => a.Mod.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            versions[dup.Key] = dup.Select(a => a.Mod.Version).OfType<string>().ToList(); // copies in the profile: any may be kept
        }

        bool Have(string id) => BuiltIn.Contains(id) || present.ContainsKey(id) || bundled.Contains(id) || bundled.Contains(id.Replace('_', '-'))
                                || (id == "fabric" && present.ContainsKey("fabric-api")) || (id == "fabric-api" && present.ContainsKey("fabric"));

        // The same mod twice: keep one (the others are taken out of the profile).
        foreach (var dup in active.Where(a => !a.Mod.Id.StartsWith("generated_", StringComparison.Ordinal)).GroupBy(a => a.Mod.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(a => a.Jar.File).Distinct().Count() > 1))
        {
            // Newest first, so the suggested fix keeps the newest copy.
            var copies = dup.GroupBy(a => a.Jar.File).Select(g => g.First())
                .OrderByDescending(a => a.Mod.Version ?? "", Comparer<string>.Create(CompareVersions)).ToList();
            var keep = copies.Select(c => (Copy: c, Others: copies.Where(o => o.Jar.File != c.Jar.File).Select(o => ModOf(o.Jar)).ToList()))
                .Where(x => ModOf(x.Copy.Jar) is { } self && x.Others.All(o => o is not null && o != self))
                .Select(x => new DiagnosticActionDto("remove", Clip($"Keep {x.Copy.Mod.Version ?? x.Copy.Jar.File}", 60)) { Mods = x.Others.OfType<string>().Distinct().ToList() })
                .ToList();
            problems.Add(new DiagnosticDto("error", "duplicate-mod", $"{Plain(dup.First().Mod)} is in the profile {copies.Count} times; keep only one.")
            {
                Details = $"The game can only load one copy of {Plain(dup.First().Mod)}. These files are all in the profile: " +
                          string.Join("; ", copies.Select(c => $"{c.Mod.Version ?? "unknown version"} ({c.Jar.File})")) + ". Keeping the newest is usually right.",
                Actions = keep.Take(6).ToList(),
            });
        }

        var missing = new Dictionary<string, List<(string Name, string Plain, JarInfo Jar, DeclaredMod Mod)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (jar, declared, name, owner) in active.Select(a => (a.Jar, a.Mod, DisplayName(a.Jar, a.Mod), a.Mod))
                     .Concat(nested.Select(n => (n.Jar, n.Mod, n.Name, outerMain[n.Jar]))))
        {
            // Fixes act on the profile's mod: for a bundled mod, the one that includes it.
            var mod = owner;
            var plain = Plain(declared);
            foreach (var dep in declared.Dependencies)
            {
                if (dep.Id.Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                {
                    // (Neo)Forge accepts a Minecraft version at an exclusive upper end ("[1.21,1.21.1)" loads on 1.21.1).
                    var mcRange = declared.Loader is "forge" or "neoforge" ? dep.Range?.Replace(')', ']') : dep.Range;
                    if (dep.Kind == "required" && gameVersion.Length > 0 && Satisfies(gameVersion, mcRange, declared.Loader) == false)
                    {
                        problems.Add(new DiagnosticDto("error", "wrong-minecraft", $"{plain} is made for a different Minecraft version.")
                        {
                            Details = $"{name} works with Minecraft {InWords(dep.Range, declared.Loader)} ({Describe(dep.Range)}), but this modlist is Minecraft {gameVersion}, so the game won't load it. " +
                                      $"Get a version made for {gameVersion}, or remove it.",
                            Actions = Actions(Fitting(ChangeVersion(jar, mod, $"Get a version for {gameVersion}")), Remove(jar, mod)),
                        });
                    }

                    continue;
                }

                // The mod loader itself (e.g. "fabricloader >=0.16.10"): checked against the modlist's loader version.
                if (dep.Kind == "required" && loaderVersion is { Length: > 0 } && IsLoaderId(dep.Id, loader) && Satisfies(loaderVersion, dep.Range, declared.Loader) == false)
                {
                    var loaderName = LoaderName(loader);
                    var wantedLoader = InWords(dep.Range, declared.Loader);
                    problems.Add(new DiagnosticDto("error", "wrong-loader-version", $"{plain} needs {loaderName} {wantedLoader}, but this modlist has {loaderName} {loaderVersion}.")
                    {
                        Details = $"{name} requires {loaderName} {wantedLoader} ({Describe(dep.Range)}). This modlist runs {loaderName} {loaderVersion}, so the game won't start with it. " +
                                  $"Choose a {loaderName} version that fits in the modlist's Settings, get another version of the mod, or remove it.",
                        Actions = Actions(new DiagnosticActionDto("settings", "Change loader version"), ChangeVersion(jar, mod, $"Change {Short(jar, mod)} version"), Remove(jar, mod)),
                    });
                    continue;
                }

                if (BuiltIn.Contains(dep.Id))
                {
                    continue;
                }

                // "This mod needs that one", between the profile's own mods (a bundled one counts as the mod that includes it).
                if (requires is not null && dep.Kind == "required" && present.TryGetValue(dep.Id, out var provider)
                    && ModOf(jar) is { } needer && ModOf(provider.Jar) is { } needed && needer != needed)
                {
                    requires.Add(new ModRequiresDto(needer, needed));
                }

                switch (dep.Kind)
                {
                    case "required" when !Have(dep.Id):
                        if (!missing.TryGetValue(dep.Id, out var by))
                        {
                            missing[dep.Id] = by = [];
                        }

                        by.Add((name, plain, jar, mod));
                        break;
                    // A version limit applies whenever the other mod is there, even if it's optional ((Neo)Forge and
                    // Fabric refuse to start); a Fabric "recommends" limit is only advice.
                    case "required" or "optional" when present.TryGetValue(dep.Id, out var have) && have.Version is { } v
                                                      && versions.GetValueOrDefault(dep.Id, [v]).All(x => Satisfies(x, dep.Range, declared.Loader) == false):
                        var advice = dep.Kind == "optional" && declared.Loader is "fabric" or "quilt";
                        var wanted = InWords(dep.Range, declared.Loader);
                        var where = have.Host is null ? "" : $", which {have.Host} includes";
                        problems.Add(new DiagnosticDto(advice ? "warning" : "error", "wrong-version",
                            dep.Kind == "required"
                                ? $"{plain} needs {have.Plain} {wanted}, but you have {have.Plain} {v}{where}."
                                : $"{plain} only works with {have.Plain} {wanted}, but you have {have.Plain} {v}{where}.")
                        {
                            Details = $"{name} {(dep.Kind == "required" ? "requires" : "can only run alongside")} {have.Plain} {wanted} ({Describe(dep.Range)}). " +
                                      $"The profile has {have.Name}{(have.Name.Contains(have.Jar.File, StringComparison.Ordinal) ? "" : $" ({have.Jar.File})")}. " +
                                      $"Change one of the two to a version that fits the other, or remove one.",
                            Actions = Actions(
                                ChangeVersion(have.Jar, have.Mod, $"Change {Short(have.Jar, have.Mod)} version", dep.Range, dep.Id),
                                ChangeVersion(jar, mod, $"Change {Short(jar, mod)} version"),
                                dep.Kind == "optional" ? Remove(have.Jar, have.Mod) : null,
                                Remove(jar, mod)),
                        });
                        break;
                    case "breaks" or "conflicts" when present.TryGetValue(dep.Id, out var other) && other.Version is var ov
                                                     && (dep.Range is null || ov is null || Satisfies(ov, dep.Range, declared.Loader) != false):
                        var hard = dep.Kind == "breaks";
                        var badVersions = dep.Range is null || InWords(dep.Range, declared.Loader) == "any version" ? "" : " " + InWords(dep.Range, declared.Loader);
                        var yours = other.Host is null ? $"you have {other.Plain} {ov}" : $"{other.Host} includes {other.Plain} {ov}";
                        var said = dep.Reason is { Length: > 0 } reason ? $" {plain} says: “{Clip(reason.Trim(), 300)}”" : "";
                        problems.Add(new DiagnosticDto(hard ? "error" : "warning", hard ? "incompatible" : "conflict",
                            hard
                                ? $"{plain} doesn't work with {other.Plain}{badVersions}, and {yours}."
                                : $"{plain} has known problems with {other.Plain}{badVersions} ({yours}); it may still work.")
                        {
                            Details = $"{name} declares {other.Plain}{badVersions} {(hard ? "incompatible" : "discouraged")}" +
                                      (dep.Range is null ? "" : $" ({Describe(dep.Range)})") + $". The profile has {other.Name}" +
                                      (other.Name.Contains(other.Jar.File, StringComparison.Ordinal) ? "" : $" ({other.Jar.File})") + $".{said} " +
                                      (other.Host is null
                                          ? $"Fixes: a {other.Plain} version outside that range, a {plain} version without this rule, or removing one of them."
                                          : $"Fixes: a {other.Host} version that includes a newer {other.Plain}, a {plain} version without this rule, or removing one of them."),
                            // Only some versions clash: getting another version is the suggested fix; removing either also works.
                            Actions = Actions(
                                dep.Range is null ? null : ChangeVersion(other.Jar, other.Mod, $"Change {Short(other.Jar, other.Mod)} version", "not " + dep.Range, dep.Id),
                                // Or a version of this mod that doesn't declare the other one (at its version) incompatible.
                                ov is null ? null : ChangeVersion(jar, mod, $"Change {Short(jar, mod)} version", $"works with {dep.Id} {ov}", declared.Id),
                                Remove(other.Jar, other.Mod),
                                Remove(jar, mod)),
                        });
                        break;
                }
            }
        }

        foreach (var (id, neededBy) in missing.OrderBy(m => m.Key, StringComparer.OrdinalIgnoreCase))
        {
            var by = neededBy.DistinctBy(n => n.Name).ToList();
            var who = by.Count == 1 ? by[0].Plain : by.Count == 2 ? $"{by[0].Plain} and {by[1].Plain}" : $"{by[0].Plain} and {by.Count - 1} other mods";
            problems.Add(new DiagnosticDto("error", "missing-mod", $"{id} is missing; {who} {(by.Count == 1 ? "needs" : "need")} it.", id)
            {
                Details = $"The mod with the id \"{id}\" isn't in this profile, and these mods require it: {string.Join("; ", by.Select(b => b.Name))}. " +
                          "Download it from the mod site, or remove the mods that need it.",
                Actions = Actions(
                    new DiagnosticActionDto("install", Clip($"Download {id}", 60)) { ModId = id },
                    by.Count == 1 ? Remove(by[0].Jar, by[0].Mod) : null),
            });
        }

        return problems;
    }

    /// <summary>A mod's name as people know it ("Sodium"), not its file.</summary>
    private static string Plain(DeclaredMod mod) => mod.Name is { Length: > 0 } n ? n : mod.Id;

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public override Task<GamePickVersionResult> PickVersionAsync(GamePickVersionParams request, CancellationToken cancellationToken)
    {
        var loader = request.Settings.GetValueOrDefault("loader") ?? "";
        var gameVersion = request.Settings.GetValueOrDefault("gameVersion")?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(request.Range))
        {
            return Task.FromResult(new GamePickVersionResult(request.Candidates.FirstOrDefault()) { Exact = true });
        }

        // Newest first: the version inside each candidate's own files when ModIt could read them (what the game checks),
        // otherwise the version in its name on the site.
        // "works with <id> <version>": a candidate whose own description doesn't declare that mod version incompatible.
        // Only its files can tell, so candidates that couldn't be read are skipped.
        if (request.Range.StartsWith("works with ", StringComparison.Ordinal) && request.Range[11..].Split(' ', 2) is [var otherId, var otherVersion])
        {
            for (var i = 0; i < request.Candidates.Count; i++)
            {
                if (i < request.Metadata.Count && request.Metadata[i] is { } files && WorksWith(files, request.ModId, otherId, otherVersion, loader) is true)
                {
                    return Task.FromResult(new GamePickVersionResult(request.Candidates[i]) { Exact = true });
                }
            }

            return Task.FromResult(new GamePickVersionResult(null));
        }

        for (var i = 0; i < request.Candidates.Count; i++)
        {
            var candidate = request.Candidates[i];
            var metadata = i < request.Metadata.Count ? request.Metadata[i] : null;
            if (metadata is not null && JarVersion(metadata, request.ModId, loader) is { } inside)
            {
                if (Fits(inside, request.Range, loader))
                {
                    return Task.FromResult(new GamePickVersionResult(candidate) { Exact = true });
                }

                continue;
            }

            if (Recommend(request.Range, [candidate], loader, gameVersion) is { } byName)
            {
                return Task.FromResult(new GamePickVersionResult(byName) { Exact = false });
            }
        }

        return Task.FromResult(new GamePickVersionResult(null));
    }

    /// <summary>The version of <paramref name="modId"/> (or the jar's main mod) as the jar describes it for this loader.</summary>
    public static string? JarVersion(IReadOnlyDictionary<string, string> metadata, string? modId, string loader)
    {
        // The candidate's own mods, then the ones bundled inside it (e.g. the Veil inside a Sable build).
        var jar = ReadJar("candidate.jar", metadata, []);
        var mods = jar.Mods.Concat(jar.NestedMods.Select(n => n.Mod)).ToList();
        var usable = mods.Where(m => loader.Length == 0 || Compatible(loader, m.Loader)).ToList();
        var pool = usable.Count > 0 ? usable : mods;
        var mod = modId is null ? pool.FirstOrDefault() : pool.FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase) || m.Provides.Contains(modId, StringComparer.OrdinalIgnoreCase));
        return mod?.Version is { Length: > 0 } v && !v.Contains("${", StringComparison.Ordinal) ? v : null;
    }

    /// <summary>
    /// Whether a candidate of <paramref name="modId"/> (from its files) can run with <paramref name="otherId"/> at
    /// <paramref name="otherVersion"/>: none of its "breaks"/"incompatible" rules covers that version. Null if the
    /// files don't describe the mod.
    /// </summary>
    public static bool? WorksWith(IReadOnlyDictionary<string, string> metadata, string? modId, string otherId, string otherVersion, string loader)
    {
        var jar = ReadJar("candidate.jar", metadata, []);
        var mods = jar.Mods.Concat(jar.NestedMods.Select(n => n.Mod))
            .Where(m => (loader.Length == 0 || Compatible(loader, m.Loader)) && (modId is null || string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (mods.Count == 0)
        {
            return null;
        }

        return !mods.SelectMany(m => m.Dependencies.Select(d => (m.Loader, d)))
            .Any(x => x.d.Kind == "breaks" && string.Equals(x.d.Id, otherId, StringComparison.OrdinalIgnoreCase)
                      && (x.d.Range is null || Satisfies(otherVersion, x.d.Range, x.Loader) != false));
    }

    /// <summary>The range test, with "not …" meaning outside it.</summary>
    private static bool Fits(string version, string range, string loader)
    {
        var negate = range.StartsWith("not ", StringComparison.Ordinal);
        var result = Satisfies(version, negate ? range[4..] : range, loader is "forge" or "neoforge" ? loader : "fabric");
        return negate ? result == false : result == true;
    }

    /// <summary>
    /// The newest candidate (they come newest first) whose version meets <paramref name="range"/>; "not …" means the
    /// newest that doesn't. No range: the newest. Mod sites often wrap the mod's own version in the Minecraft version
    /// and loader ("mc1.21.1-0.6.0-neoforge"), so each candidate is also read without those.
    /// </summary>
    public static string? Recommend(string? range, IReadOnlyList<string> candidates, string loader, string gameVersion)
    {
        if (string.IsNullOrWhiteSpace(range))
        {
            return candidates.FirstOrDefault();
        }

        var negate = range.StartsWith("not ", StringComparison.Ordinal);
        var wanted = negate ? range[4..] : range;
        var style = loader is "forge" or "neoforge" ? loader : "fabric";
        foreach (var candidate in candidates)
        {
            // The site's text as it is only counts when it starts like a version ("mc1.21.1-…" doesn't).
            var readings = new[] { candidate, SiteVersionCore(candidate, gameVersion) }.Where(r => r.Length > 0 && char.IsAsciiDigit(r[0])).Distinct().ToList();
            if (readings.Count == 0)
            {
                continue;
            }

            var fits = readings.Select(r => Satisfies(r, wanted, style)).ToList();
            if (negate ? fits.All(f => f == false) : fits.Any(f => f == true))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>"mc1.21.1-0.6.0-neoforge" / "0.6.0+mc1.21.1" / "3.8.2+1.21.1-neoforge" → "0.6.0" / "0.6.0" / "3.8.2".</summary>
    public static string SiteVersionCore(string version, string gameVersion)
    {
        var s = version;
        foreach (var noise in new[] { "mc" + gameVersion, gameVersion, "neoforge", "forge", "fabric", "quilt" }.Where(n => n.Length > 0))
        {
            s = s.Replace(noise, " ", StringComparison.OrdinalIgnoreCase);
        }

        s = string.Join('-', s.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries)).Trim('+', '-', '.');
        s = SiteSeparatorPattern().Replace(s, "$1"); // "3.8.2+-" leftovers
        return s.Length > 0 && char.IsAsciiDigit(s[0]) ? s : version;
    }

    [GeneratedRegex(@"([0-9A-Za-z.]+)[+\-]+$")]
    private static partial Regex SiteSeparatorPattern();

    private static string DisplayName(JarInfo jar, DeclaredMod mod) => mod.Name is { Length: > 0 } n ? $"{n} ({jar.File})" : jar.File;

    /// <summary>"fabric-api-base-0.4.42+6573ed8c19.jar" → "fabric-api-base": the id a bundled jar most likely provides.</summary>
    public static string BundledId(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var m = BundledVersionPattern().Match(stem);
        var id = (m.Success ? stem[..m.Index] : stem).ToLowerInvariant();
        return LoaderSuffix().Replace(id, ""); // "mixinextras-neoforge" → "mixinextras"
    }

    // ------------------------------------------------------------------ metadata parsers

    public static IEnumerable<DeclaredMod> ParseFabricMod(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Str(root, "id") is not { } id)
        {
            yield break;
        }

        var deps = new List<ModDependency>();
        foreach (var (field, kind) in new[] { ("depends", "required"), ("recommends", "optional"), ("breaks", "breaks"), ("conflicts", "conflicts") })
        {
            if (root.TryGetProperty(field, out var map) && map.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in map.EnumerateObject())
                {
                    deps.Add(new ModDependency(p.Name, FabricRange(p.Value), kind));
                }
            }
        }

        var provides = root.TryGetProperty("provides", out var pr) && pr.ValueKind == JsonValueKind.Array
            ? pr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
            : [];
        yield return new DeclaredMod("fabric", id, Str(root, "name"), Str(root, "version"), provides, deps);
    }

    public static IEnumerable<DeclaredMod> ParseQuiltMod(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("quilt_loader", out var ql) || ql.ValueKind != JsonValueKind.Object || Str(ql, "id") is not { } id)
        {
            yield break;
        }

        var deps = new List<ModDependency>();
        foreach (var (field, kind) in new[] { ("depends", "required"), ("breaks", "breaks") })
        {
            if (!ql.TryGetProperty(field, out var list) || list.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var d in list.EnumerateArray())
            {
                if (d.ValueKind == JsonValueKind.String)
                {
                    deps.Add(new ModDependency(StripNamespace(d.GetString()!), null, kind));
                }
                else if (d.ValueKind == JsonValueKind.Object && Str(d, "id") is { } depId)
                {
                    var optional = d.TryGetProperty("optional", out var o) && o.ValueKind == JsonValueKind.True;
                    deps.Add(new ModDependency(StripNamespace(depId), d.TryGetProperty("versions", out var vs) ? FabricRange(vs) : null, optional ? "optional" : kind));
                }
            }
        }

        var provides = ql.TryGetProperty("provides", out var pr) && pr.ValueKind == JsonValueKind.Array
            ? pr.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : Str(e, "id")).OfType<string>().Select(StripNamespace).ToList()
            : [];
        var name = ql.TryGetProperty("metadata", out var md) ? Str(md, "name") : null;
        yield return new DeclaredMod("quilt", id, name, Str(ql, "version"), provides, deps);
    }

    private static string StripNamespace(string id) => id.Contains(':', StringComparison.Ordinal) ? id[(id.IndexOf(':', StringComparison.Ordinal) + 1)..] : id;

    /// <summary>A Fabric version predicate as one string: arrays mean "any of", joined with " || ".</summary>
    private static string? FabricRange(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Array => string.Join(" || ", e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())),
        _ => null,
    };

    /// <summary>
    /// Every [[mods]] table of a (Neo)Forge mods.toml, with its [[dependencies.&lt;modId&gt;]] tables. Multi-line strings
    /// (descriptions) are skipped; "${file.jarVersion}" versions come from the jar's manifest.
    /// </summary>
    public static IEnumerable<DeclaredMod> ParseTomlMods(string toml, string loader, string? manifestVersion)
    {
        var mods = new List<(string Id, string? Name, string? Version)>();
        var deps = new List<(string Owner, Dictionary<string, string> Fields)>();
        Dictionary<string, string>? current = null;
        string? currentKind = null, currentOwner = null;
        string? multiline = null;

        void Flush()
        {
            if (current is null)
            {
                return;
            }

            if (currentKind == "mods" && current.TryGetValue("modId", out var id))
            {
                mods.Add((id, current.GetValueOrDefault("displayName"), current.GetValueOrDefault("version")));
            }
            else if (currentKind == "dep" && currentOwner is not null)
            {
                deps.Add((currentOwner, current));
            }

            current = null;
        }

        foreach (var raw in toml.Split('\n'))
        {
            var line = raw.Trim();
            if (multiline is not null)
            {
                if (line.Contains(multiline, StringComparison.Ordinal))
                {
                    multiline = null;
                }

                continue;
            }

            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('['))
            {
                Flush();
                var close = line.IndexOf(']', StringComparison.Ordinal);
                var header = (close > 0 ? line[..close] : line).TrimStart('[').Trim(); // "[[mods]] #mandatory" → "mods"
                if (header == "mods")
                {
                    (current, currentKind) = ([], "mods");
                }
                else if (header.StartsWith("dependencies.", StringComparison.Ordinal))
                {
                    (current, currentKind, currentOwner) = ([], "dep", header["dependencies.".Length..].Trim('"'));
                }
                else
                {
                    currentKind = null;
                }

                continue;
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0 || current is null)
            {
                foreach (var quote in new[] { "'''", "\"\"\"" })
                {
                    if (line.Contains(quote, StringComparison.Ordinal) && line.Split(quote).Length == 2)
                    {
                        multiline = quote;
                    }
                }

                continue;
            }

            var key = line[..eq].Trim().Trim('"');
            var value = line[(eq + 1)..].Trim();
            foreach (var quote in new[] { "'''", "\"\"\"" })
            {
                if (value.StartsWith(quote, StringComparison.Ordinal) && value.Split(quote).Length == 2)
                {
                    multiline = quote; // the value continues on later lines
                }
            }

            if (multiline is not null)
            {
                continue;
            }

            current[key] = TomlValue(value);
        }

        Flush();
        foreach (var (id, name, version) in mods)
        {
            var v = version is null || version.Contains("${", StringComparison.Ordinal) ? manifestVersion : version;
            var list = new List<ModDependency>();
            foreach (var (_, f) in deps.Where(d => string.Equals(d.Owner, id, StringComparison.OrdinalIgnoreCase)))
            {
                if (!f.TryGetValue("modId", out var depId) || f.GetValueOrDefault("side") is { } side && side.Equals("SERVER", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var kind = f.GetValueOrDefault("type")?.ToLowerInvariant() switch
                {
                    "required" => "required",
                    "optional" => "optional",
                    "incompatible" => "breaks",
                    "discouraged" => "conflicts",
                    null => f.GetValueOrDefault("mandatory") is "false" ? "optional" : "required",
                    _ => "optional",
                };
                list.Add(new ModDependency(depId, f.GetValueOrDefault("versionRange"), kind) { Reason = f.GetValueOrDefault("reason") });
            }

            yield return new DeclaredMod(loader, id, name, v, [], list);
        }
    }

    private static string TomlValue(string value)
    {
        if (value.Length >= 2 && (value[0] == '"' || value[0] == '\''))
        {
            var end = value.IndexOf(value[0], 1);
            return end > 0 ? value[1..end] : value[1..];
        }

        var hash = value.IndexOf('#', StringComparison.Ordinal);
        return (hash >= 0 ? value[..hash] : value).Trim();
    }

    // ------------------------------------------------------------------ versions

    /// <summary>
    /// Whether <paramref name="version"/> is in <paramref name="range"/>, by the rules the loader itself uses: Maven
    /// version ranges for (Neo)Forge (<see cref="MavenVersion"/>), Fabric predicates for Fabric and Quilt
    /// (<see cref="FabricVersion"/>). Null when the range can't be understood.
    /// </summary>
    public static bool? Satisfies(string version, string? range, string loader)
    {
        if (string.IsNullOrWhiteSpace(range) || range.Contains("${", StringComparison.Ordinal))
        {
            return true;
        }

        return loader is "forge" or "neoforge" ? MavenVersion.InRange(version, range) : FabricVersion.Satisfies(version, range.Trim());
    }

    /// <summary>Maven's version order (what NeoForge and Forge use).</summary>
    public static int CompareVersions(string a, string b) => MavenVersion.Compare(a, b);

    private static string Describe(string? range) => string.IsNullOrWhiteSpace(range) ? "any version" : range.Trim();

    /// <summary>
    /// A version rule in plain words: "(,4.3.3)" → "older than 4.3.3", "[0.6,0.7-alpha)" → "0.6 or newer but older
    /// than 0.7-alpha", "[1.21.1]" → "exactly 1.21.1", "~1.21" → "1.21.x", "&gt;=1.21 &lt;1.22" → "1.21 or newer and
    /// older than 1.22". Falls back to the rule itself.
    /// </summary>
    public static string InWords(string? range, string loader)
    {
        if (string.IsNullOrWhiteSpace(range) || range.Trim() is "*" or "[0,)" or "[0.0.1,)")
        {
            return "any version";
        }

        range = range.Trim();
        if (loader is "forge" or "neoforge")
        {
            if (range[0] is not ('[' or '('))
            {
                return $"{range} (recommended)";
            }

            var parts = new List<string>();
            foreach (Match m in MavenWordsPattern().Matches(range))
            {
                var lo = m.Groups["lo"].Value.Trim();
                var hi = m.Groups["hi"].Success ? m.Groups["hi"].Value.Trim() : null;
                if (hi is null)
                {
                    parts.Add($"exactly {lo}");
                    continue;
                }

                var low = lo.Length == 0 ? null : m.Groups["open"].Value == "[" ? $"{lo} or newer" : $"newer than {lo}";
                var high = hi.Length == 0 ? null : m.Groups["close"].Value == "]" ? $"{hi} or older" : $"older than {hi}";
                parts.Add(low is null ? high ?? "any version" : high is null ? low : $"{low} but {high}");
            }

            return parts.Count > 0 ? string.Join(", or ", parts) : range;
        }

        static string One(string p)
        {
            foreach (var (op, words) in new[] { (">=", "{0} or newer"), ("<=", "{0} or older"), (">", "newer than {0}"), ("<", "older than {0}"), ("=", "exactly {0}"), ("~", "{0}.x"), ("^", "{0} or newer, before the next major version") })
            {
                if (p.StartsWith(op, StringComparison.Ordinal))
                {
                    return string.Format(System.Globalization.CultureInfo.InvariantCulture, words, p[op.Length..].Trim());
                }
            }

            return p.Contains('x', StringComparison.OrdinalIgnoreCase) || p.Contains('*', StringComparison.Ordinal) ? p : $"exactly {p}";
        }

        return string.Join(", or ", range.Split("||", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(alt => string.Join(" and ", alt.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(One))));
    }

    [GeneratedRegex(@"(?<open>[\[(])(?<lo>[^,\]\)]*)(,(?<hi>[^\]\)]*))?(?<close>[\])])")]
    private static partial Regex MavenWordsPattern();

    /// <summary>Where the version starts in a bundled jar's name: a separator, then digits and a dot ("-4.3.0", "_1.21").</summary>
    [GeneratedRegex(@"[-_]v?\d+\.\d")]
    private static partial Regex BundledVersionPattern();

    [GeneratedRegex("[-_](neoforge|forge|fabric|quilt)$")]
    private static partial Regex LoaderSuffix();
}
