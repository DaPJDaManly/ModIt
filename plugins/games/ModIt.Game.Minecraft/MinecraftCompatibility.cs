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
    public sealed record ModDependency(string Id, string? Range, string Kind);

    /// <summary>A mod declared inside a jar, for one loader.</summary>
    public sealed record DeclaredMod(string Loader, string Id, string? Name, string? Version, IReadOnlyList<string> Provides, IReadOnlyList<ModDependency> Dependencies);

    /// <summary>What a jar contains: its mods (per loader) and the names of jars bundled inside it.</summary>
    public sealed record JarInfo(string File, IReadOnlyList<DeclaredMod> Mods, IReadOnlyList<string> Bundled)
    {
        /// <summary>Loaders that will refuse the jar outright (e.g. its neoforge.mods.toml has no modLoader line).</summary>
        public IReadOnlySet<string> InvalidFor { get; init; } = new HashSet<string>();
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

        IReadOnlyList<string> names;
        try
        {
            names = await Host.ListAsync(root.Handle, "mods", cancellationToken);
        }
        catch (RemoteRpcException)
        {
            return new GenerateFilesResult(); // no mods folder
        }

        var jars = names.Where(n => n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Select(n => "mods/" + n).ToList();
        var infos = new List<JarInfo>();
        foreach (var chunk in jars.Chunk(400))
        {
            var results = await Host.ReadArchiveTextAsync(new FsReadArchiveTextParams(root.Handle, chunk, JarMetadata, 256 * 1024)
            {
                ListPrefixes = ["META-INF/jars/", "META-INF/jarjar/"],
            }, cancellationToken);
            for (var i = 0; i < chunk.Length && i < results.Count; i++)
            {
                if (results[i] is { } r)
                {
                    infos.Add(ReadJar(Path.GetFileName(chunk[i]), r.Entries, r.Listed));
                }
            }
        }

        var loader = request.Settings.GetValueOrDefault("loader") is { Length: > 0 } l ? l : "";
        var gameVersion = request.Settings.GetValueOrDefault("gameVersion")?.Trim() ?? "";
        // Which ModIt mod each jar belongs to, so fixes can name it.
        var modOfFile = request.Files.Where(x => x.RootId == "instance" && x.RelPath.Replace('\\', '/').StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => Path.GetFileName(x.RelPath), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().ModName, StringComparer.OrdinalIgnoreCase);
        return new GenerateFilesResult { Diagnostics = Check(infos, loader, gameVersion, modOfFile) };
    }

    /// <summary>Everything a jar declares, from the metadata entries read out of it.</summary>
    public static JarInfo ReadJar(string file, IReadOnlyDictionary<string, string> entries, IReadOnlyList<string> listed)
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

        var bundled = listed.Where(n => n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Select(n => Path.GetFileName(n)).ToList();
        return new JarInfo(file, mods, bundled) { InvalidFor = invalid };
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
    public static List<DiagnosticDto> Check(IReadOnlyList<JarInfo> jars, string loader, string gameVersion, IReadOnlyDictionary<string, string>? modOfFile = null)
    {
        var problems = new List<DiagnosticDto>();
        string? ModOf(JarInfo jar) => modOfFile is null ? Path.GetFileNameWithoutExtension(jar.File) : modOfFile.GetValueOrDefault(jar.File);
        static string Short(JarInfo jar, DeclaredMod? mod) => Clip(mod?.Name is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(jar.File), 40);

        DiagnosticActionDto? Remove(JarInfo jar, DeclaredMod? mod) =>
            ModOf(jar) is { } m ? new DiagnosticActionDto("remove", $"Remove {Short(jar, mod)}") { Mods = [m] } : null;
        DiagnosticActionDto? ChangeVersion(JarInfo jar, DeclaredMod? mod, string label, string? range = null) =>
            ModOf(jar) is { } m ? new DiagnosticActionDto("change-version", Clip(label, 60)) { Mods = [m], Range = range } : null;
        static IReadOnlyList<DiagnosticActionDto> Actions(params DiagnosticActionDto?[] actions) => actions.OfType<DiagnosticActionDto>().ToList();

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
            if (usable.Count > 0 && jar.InvalidFor.Contains(usable[0]))
            {
                problems.Add(new DiagnosticDto("error", "invalid-mod",
                    $"{name} isn't a valid {Display(usable[0])} mod file (its description is incomplete; it may be made for another Minecraft version), so the game won't start with it.")
                {
                    Actions = Actions(ChangeVersion(jar, jar.Mods[0], $"Get a version for {gameVersion}"), Remove(jar, jar.Mods[0])),
                });
                continue;
            }

            if (usable.Count == 0)
            {
                var forgeOnOldNeo = loader == "neoforge" && loaders.Contains("forge") && gameVersion.StartsWith("1.20.1", StringComparison.Ordinal);
                problems.Add(new DiagnosticDto(forgeOnOldNeo ? "warning" : "error", "wrong-loader",
                    $"{name} is made for {string.Join(" / ", loaders.Select(Display))}, but this instance uses {Display(loader)}{(forgeOnOldNeo ? "; NeoForge for 1.20.1 runs most Forge mods, but not all" : ", so it won't load")}.")
                {
                    Actions = Actions(ChangeVersion(jar, jar.Mods[0], $"Get the {Display(loader)} version"), Remove(jar, jar.Mods[0])),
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

        // What's present: each mod's id, the ids it also provides, and (as a hint) jars bundled inside other jars.
        var present = new Dictionary<string, (string? Version, string Name, JarInfo Jar, DeclaredMod Mod)>(StringComparer.OrdinalIgnoreCase);
        var versions = active.GroupBy(a => a.Mod.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(a => a.Mod.Version).OfType<string>().ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var (jar, mod) in active)
        {
            present.TryAdd(mod.Id, (mod.Version, DisplayName(jar, mod), jar, mod));
            foreach (var p in mod.Provides)
            {
                present.TryAdd(p, (mod.Version, DisplayName(jar, mod), jar, mod));
            }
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
            problems.Add(new DiagnosticDto("error", "duplicate-mod",
                $"{DisplayName(dup.First().Jar, dup.First().Mod)} is in the profile more than once ({string.Join(", ", copies.Select(a => a.Jar.File))}). Keep only one.")
            {
                Actions = keep.Take(6).ToList(),
            });
        }

        var missing = new Dictionary<string, List<(string Name, JarInfo Jar, DeclaredMod Mod)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (jar, mod) in active)
        {
            var name = DisplayName(jar, mod);
            foreach (var dep in mod.Dependencies)
            {
                if (dep.Id.Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                {
                    // (Neo)Forge accepts a Minecraft version at an exclusive upper end ("[1.21,1.21.1)" loads on 1.21.1).
                    var mcRange = mod.Loader is "forge" or "neoforge" ? dep.Range?.Replace(')', ']') : dep.Range;
                    if (dep.Kind == "required" && gameVersion.Length > 0 && Satisfies(gameVersion, mcRange, mod.Loader) == false)
                    {
                        problems.Add(new DiagnosticDto("error", "wrong-minecraft",
                            $"{name} is made for Minecraft {Describe(dep.Range)}, but this instance is {gameVersion}, so it won't load.")
                        {
                            Actions = Actions(ChangeVersion(jar, mod, $"Get a version for {gameVersion}"), Remove(jar, mod)),
                        });
                    }

                    continue;
                }

                if (BuiltIn.Contains(dep.Id))
                {
                    continue;
                }

                switch (dep.Kind)
                {
                    case "required" when !Have(dep.Id):
                        if (!missing.TryGetValue(dep.Id, out var by))
                        {
                            missing[dep.Id] = by = [];
                        }

                        by.Add((name, jar, mod));
                        break;
                    // A version limit applies whenever the other mod is there, even if it's optional ((Neo)Forge and
                    // Fabric refuse to start); a Fabric "recommends" limit is only advice.
                    case "required" or "optional" when present.TryGetValue(dep.Id, out var have) && have.Version is { } v
                                                      && versions.GetValueOrDefault(dep.Id, [v]).All(x => Satisfies(x, dep.Range, mod.Loader) == false):
                        var advice = dep.Kind == "optional" && mod.Loader is "fabric" or "quilt";
                        problems.Add(new DiagnosticDto(advice ? "warning" : "error", "wrong-version",
                            dep.Kind == "required"
                                ? $"{name} needs {have.Name} {Describe(dep.Range)}, but the profile has {v}."
                                : $"{name} only works with {have.Name} {Describe(dep.Range)}, but the profile has {v}. Use a matching version of one of them, or remove one.")
                        {
                            Actions = Actions(
                                ChangeVersion(have.Jar, have.Mod, $"Change {Short(have.Jar, have.Mod)} version", dep.Range),
                                ChangeVersion(jar, mod, $"Change {Short(jar, mod)} version"),
                                dep.Kind == "optional" ? Remove(have.Jar, have.Mod) : null,
                                Remove(jar, mod)),
                        });
                        break;
                    case "breaks" or "conflicts" when present.TryGetValue(dep.Id, out var other) && other.Version is var ov
                                                     && (dep.Range is null || ov is null || Satisfies(ov, dep.Range, mod.Loader) != false):
                        var hard = dep.Kind == "breaks";
                        problems.Add(new DiagnosticDto(hard ? "error" : "warning", hard ? "incompatible" : "conflict",
                            hard
                                ? $"{name} can't run together with {other.Name}{(ov is null ? "" : " " + ov)}. Remove one of them."
                                : $"{name} has known problems with {other.Name}{(ov is null ? "" : " " + ov)}; it may still work.")
                        {
                            Actions = Actions(Remove(jar, mod), Remove(other.Jar, other.Mod),
                                dep.Range is null ? null : ChangeVersion(other.Jar, other.Mod, $"Change {Short(other.Jar, other.Mod)} version", "not " + dep.Range)),
                        });
                        break;
                }
            }
        }

        foreach (var (id, neededBy) in missing.OrderBy(m => m.Key, StringComparer.OrdinalIgnoreCase))
        {
            var by = neededBy.DistinctBy(n => n.Name).ToList();
            problems.Add(new DiagnosticDto("error", "missing-mod",
                $"{id} is needed by {string.Join(", ", by.Take(4).Select(b => b.Name))}{(by.Count > 4 ? $" and {by.Count - 4} more" : "")}, but isn't in this profile.", id)
            {
                Actions = Actions(
                    new DiagnosticActionDto("install", Clip($"Download {id}", 60)) { ModId = id },
                    by.Count == 1 ? Remove(by[0].Jar, by[0].Mod) : null),
            });
        }

        return problems;
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public override Task<GamePickVersionResult> PickVersionAsync(GamePickVersionParams request, CancellationToken cancellationToken)
    {
        var loader = request.Settings.GetValueOrDefault("loader") ?? "";
        var gameVersion = request.Settings.GetValueOrDefault("gameVersion")?.Trim() ?? "";
        return Task.FromResult(new GamePickVersionResult(Recommend(request.Range, request.Candidates, loader, gameVersion)));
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
                list.Add(new ModDependency(depId, f.GetValueOrDefault("versionRange"), kind));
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
    /// Whether <paramref name="version"/> is in <paramref name="range"/>: Maven ranges for (Neo)Forge ("[1.21,1.21.2)",
    /// "[1.21.1]"; a bare version means "any"), Fabric/Quilt predicates otherwise ("&gt;=1.21 &lt;1.22", "~1.21.1",
    /// "1.21.x", "*", alternatives joined by "||"). Null when the range can't be understood.
    /// </summary>
    public static bool? Satisfies(string version, string? range, string loader)
    {
        if (string.IsNullOrWhiteSpace(range) || range.Contains("${", StringComparison.Ordinal))
        {
            return true;
        }

        range = range.Trim();
        return loader is "forge" or "neoforge" ? MavenSatisfies(version, range) : FabricSatisfies(version, range);
    }

    private static bool? MavenSatisfies(string version, string range)
    {
        if (range[0] is not ('[' or '('))
        {
            return true; // a bare version is only a recommendation in Maven ranges
        }

        foreach (Match m in MavenIntervalPattern().Matches(range))
        {
            var lower = m.Groups["lo"].Value.Trim();
            var upper = m.Groups["hi"].Success ? m.Groups["hi"].Value.Trim() : null;
            var inclusiveLow = m.Groups["open"].Value == "[";
            var inclusiveHigh = m.Groups["close"].Value == "]";
            if (upper is null)
            {
                if (CompareVersions(version, lower) == 0)
                {
                    return true; // "[1.21.1]"
                }

                continue;
            }

            var okLow = lower.Length == 0 || (inclusiveLow ? CompareVersions(version, lower) >= 0 : CompareVersions(version, lower) > 0);
            var okHigh = upper.Length == 0 || (inclusiveHigh ? CompareVersions(version, upper) <= 0 : CompareVersions(version, upper) < 0);
            if (okLow && okHigh)
            {
                return true;
            }
        }

        return MavenIntervalPattern().IsMatch(range) ? false : null;
    }

    private static bool? FabricSatisfies(string version, string range)
    {
        bool? any = false;
        foreach (var alternative in range.Split("||", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var all = true;
            foreach (var predicate in alternative.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var result = FabricPredicate(version, predicate);
                if (result is null)
                {
                    return null;
                }

                all &= result.Value;
            }

            if (all)
            {
                return true;
            }
        }

        return any;
    }

    private static bool? FabricPredicate(string version, string p)
    {
        if (p is "*" or "x" or "X")
        {
            return true;
        }

        foreach (var op in new[] { ">=", "<=", ">", "<", "=", "~", "^" })
        {
            if (p.StartsWith(op, StringComparison.Ordinal))
            {
                var target = p[op.Length..].TrimStart('v');
                if (target.Length == 0 || !char.IsAsciiDigit(target[0]))
                {
                    return null;
                }

                if (target.Contains('x', StringComparison.OrdinalIgnoreCase) || target.Contains('*', StringComparison.Ordinal))
                {
                    target = WildcardPattern().Replace(target, "").TrimEnd('.');
                }

                var c = CompareVersions(version, target);
                return op switch
                {
                    ">=" => c >= 0,
                    "<=" => c <= 0,
                    ">" => c > 0,
                    "<" => c < 0,
                    "=" => c == 0,
                    "~" => c >= 0 && CompareVersions(version, NextMinor(target)) < 0,
                    _ => c >= 0 && CompareVersions(version, NextMajor(target)) < 0,
                };
            }
        }

        if (!char.IsAsciiDigit(p[0]))
        {
            return null;
        }

        if (p.Contains(".x", StringComparison.OrdinalIgnoreCase) || p.Contains(".*", StringComparison.Ordinal))
        {
            var prefix = WildcardPattern().Replace(p, "").TrimEnd('.');
            return version == prefix || version.StartsWith(prefix + ".", StringComparison.Ordinal);
        }

        return CompareVersions(version, p) == 0;
    }

    private static string NextMinor(string v)
    {
        var parts = Numbers(v);
        return parts.Count >= 2 ? $"{parts[0]}.{parts[1] + 1}" : $"{(parts.Count > 0 ? parts[0] : 0) + 1}";
    }

    private static string NextMajor(string v)
    {
        var parts = Numbers(v);
        return $"{(parts.Count > 0 ? parts[0] : 0) + 1}";
    }

    /// <summary>
    /// Compares versions part by part, the way Maven and Fabric do: numbers numerically ("1.21.10" &gt; "1.21.9", and
    /// "1.21.1-3.16.4" &gt; "1.21.1-3.16"); "+build" text is ignored; a qualifier like "-alpha", "-beta", "-pre" or "-rc"
    /// sorts before the release ("0.7-alpha" &lt; "0.7"), while other text sorts after it.
    /// </summary>
    public static int CompareVersions(string a, string b)
    {
        // Sections split by "-" compare in order, like Maven: "1.21.1-3.8.5" > "1.21-3.2.3" because 1.21.1 > 1.21.
        var ga = Sections(a);
        var gb = Sections(b);
        for (var i = 0; i < Math.Max(ga.Count, gb.Count); i++)
        {
            if (i >= ga.Count || i >= gb.Count)
            {
                var (extra, sign) = i >= ga.Count ? (gb[i], -1) : (ga[i], 1);
                return extra.Count == 0 || extra.All(t => t == "0") ? 0 : IsPreRelease(extra[0]) ? -sign : sign; // "0.7" > "0.7-alpha"
            }

            var c = CompareSection(ga[i], gb[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return 0;
    }

    private static List<List<string>> Sections(string v)
    {
        var core = v.Split('+')[0].Trim().TrimStart('v', 'V').ToLowerInvariant();
        return core.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(Tokens).ToList();
    }

    private static int CompareSection(List<string> ta, List<string> tb)
    {
        for (var i = 0; i < Math.Max(ta.Count, tb.Count); i++)
        {
            if (i >= ta.Count || i >= tb.Count)
            {
                var (rest, sign) = i >= ta.Count ? (tb, -1) : (ta, 1);
                if (rest.Skip(i).All(t => t == "0"))
                {
                    return 0; // "1.21" = "1.21.0"
                }

                return IsPreRelease(rest[i]) ? -sign : sign; // "0.7" > "0.7-alpha"; "1.21.1" < "1.21.1-3"
            }

            var (x, y) = (ta[i], tb[i]);
            var xn = long.TryParse(x, out var xv);
            var yn = long.TryParse(y, out var yv);
            var c = (xn, yn) switch
            {
                (true, true) => xv.CompareTo(yv),
                (true, false) => 1, // a number beats a qualifier ("0.7.0" > "0.7-alpha")
                (false, true) => -1,
                _ => QualifierRank(x) != QualifierRank(y) ? QualifierRank(x).CompareTo(QualifierRank(y)) : string.CompareOrdinal(x, y),
            };
            if (c != 0)
            {
                return c;
            }
        }

        return 0;
    }

    /// <summary>"1.21.1-3.16.4+mc1.21" → ["1","21","1","3","16","4"]; letters and digits are split ("beta1" → "beta","1").</summary>
    private static List<string> Tokens(string section)
    {
        var tokens = new List<string>();
        foreach (Match m in VersionTokenPattern().Matches(section))
        {
            tokens.Add(m.Value.TrimStart('0') is { Length: > 0 } trimmed && char.IsAsciiDigit(m.Value[0]) ? trimmed : char.IsAsciiDigit(m.Value[0]) ? "0" : m.Value);
        }

        return tokens;
    }

    private static bool IsPreRelease(string token) => QualifierRank(token) < 5;

    /// <summary>alpha &lt; beta &lt; milestone &lt; rc/pre &lt; snapshot &lt; (release and anything else).</summary>
    private static int QualifierRank(string token) => token switch
    {
        "a" or "alpha" => 0,
        "b" or "beta" => 1,
        "m" or "milestone" => 2,
        "rc" or "cr" or "pre" => 3,
        "snapshot" => 4,
        _ when long.TryParse(token, out _) => 6,
        _ => 5,
    };

    private static List<long> Numbers(string v) =>
        (Sections(v).FirstOrDefault() ?? []).TakeWhile(t => long.TryParse(t, out _)).Select(long.Parse).ToList();

    private static string Describe(string? range) => string.IsNullOrWhiteSpace(range) ? "any version" : range.Trim();

    [GeneratedRegex(@"(?<open>[\[(])(?<lo>[^,\]\)]*)(,(?<hi>[^\]\)]*))?(?<close>[\])])")]
    private static partial Regex MavenIntervalPattern();

    [GeneratedRegex(@"\.?[xX*](\..*)?$")]
    private static partial Regex WildcardPattern();

    /// <summary>Where the version starts in a bundled jar's name: a separator, then digits and a dot ("-4.3.0", "_1.21").</summary>
    [GeneratedRegex(@"[-_]v?\d+\.\d")]
    private static partial Regex BundledVersionPattern();

    [GeneratedRegex(@"\d+|[a-z]+")]
    private static partial Regex VersionTokenPattern();

    [GeneratedRegex("[-_](neoforge|forge|fabric|quilt)$")]
    private static partial Regex LoaderSuffix();
}
