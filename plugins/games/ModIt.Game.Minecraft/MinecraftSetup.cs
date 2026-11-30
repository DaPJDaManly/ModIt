using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ModIt.Plugins.Protocol;

namespace ModIt.Game.Minecraft;

/// <summary>
/// Plans a Minecraft installation the way CurseForge's app lays one out: ModIt's "Minecraft" folder holds a shared
/// Install folder (the official launcher, Java, and the launcher's own assets/libraries/versions) and one folder per
/// instance under Instances. Only official sources are used, and the host verifies everything it downloads:
/// <list type="bullet">
/// <item>the official launcher (Minecraft.exe) from Mojang, checked by its Mojang Authenticode signature;</item>
/// <item>the Java runtime Mojang lists for that Minecraft version, file by file with Mojang's SHA-1s, into Install/java;</item>
/// <item>Fabric / Quilt: the version file from their official metadata service (the launcher fetches the libraries);</item>
/// <item>NeoForge / Forge: their official installer (SHA-1 from their Maven), run with that Java to install the client.</item>
/// </list>
/// Each instance gets a launcher profile whose game directory is its instance folder. The official launcher signs the
/// player in (ModIt never sees the account) and downloads the game itself on first start.
/// </summary>
public sealed partial class MinecraftGame
{
    public const string LauncherUrl = "https://launcher.mojang.com/download/Minecraft.exe";
    public const string VersionManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    public const string JavaRuntimesUrl = "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";

    private static readonly string[] LauncherSigners = ["Mojang AB", "Microsoft Corporation"];

    /// <summary>The launcher's default Java flags, with the instance's memory setting ("{0}" GB) in place of its 2 GB.</summary>
    private const string JavaArgsFormat = "-Xmx{0}G -XX:+UnlockExperimentalVMOptions -XX:+UseG1GC -XX:G1NewSizePercent=20 -XX:G1ReservePercent=20 -XX:MaxGCPauseMillis=50 -XX:G1HeapRegionSize=32M";

    private static string JavaArgs(string memory) => string.Format(System.Globalization.CultureInfo.InvariantCulture, JavaArgsFormat, memory);

    public override async Task<GameSetupResult> SetupAsync(GameSetupParams request, CancellationToken cancellationToken)
    {
        var loader = request.Settings.GetValueOrDefault("loader") is { Length: > 0 } l ? l : "vanilla";
        var mc = request.Settings.GetValueOrDefault("gameVersion")?.Trim() ?? "";
        if (!GameVersionPattern().IsMatch(mc))
        {
            throw Fail($"'{mc}' isn't a Minecraft version (for example 1.21.1).");
        }

        var steps = new List<SetupStepDto>
        {
            new() { Kind = "download", Label = "Minecraft launcher", Url = LauncherUrl, Target = Install("minecraft.exe"), Signers = LauncherSigners },
        };
        var notes = new List<string>();

        // 1. The Minecraft version and the Java it needs.
        var manifest = await JsonAsync(VersionManifestUrl, cancellationToken);
        var entry = (manifest["versions"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(v => (string?)v["id"] == mc)
                    ?? throw Fail($"Minecraft {mc} doesn't exist (check the version in this instance's settings).");
        var version = await JsonAsync((string)entry["url"]!, cancellationToken);
        var component = (string?)version["javaVersion"]?["component"] is { } c && ComponentPattern().IsMatch(c) ? c : "jre-legacy";
        var java = await JavaStepsAsync(component, cancellationToken);
        steps.AddRange(java);

        // The game's own files, fetched by ModIt 8 at a time: the official launcher downloads them one by one (minutes,
        // and it sometimes stalls), then finds them already in place and skips them.
        steps.AddRange(await GameFilesStepsAsync(mc, version, cancellationToken));
        var javaw = $"${{install}}/java/{component}/bin/javaw.exe";

        // 2. The mod loader's version, so the launcher can start it.
        string versionId;
        var wantedLoader = request.Settings.GetValueOrDefault("loaderVersion") is { Length: > 0 } w && LoaderVersionPattern().IsMatch(w) ? w : null; // chosen when the modlist was made
        string? loaderVersion = null;
        switch (loader)
        {
            case "vanilla":
                versionId = mc;
                break;
            case "fabric":
            case "quilt":
            {
                var (meta, name) = loader == "fabric" ? ("https://meta.fabricmc.net/v2", "Fabric") : ("https://meta.quiltmc.org/v3", "Quilt");
                var loaders = await JsonAsync($"{meta}/versions/loader/{mc}", cancellationToken) as JsonArray;
                var listed = loaders?.OfType<JsonObject>().Select(o => o["loader"] as JsonObject).OfType<JsonObject>()
                    .Select(o => (string?)o["version"]).OfType<string>().Where(v => LoaderVersionPattern().IsMatch(v)).ToList() ?? [];
                var chosen = (wantedLoader is not null && listed.Contains(wantedLoader) ? wantedLoader : null)
                    ?? loaders?.OfType<JsonObject>().Select(o => o["loader"] as JsonObject).OfType<JsonObject>()
                        .Where(o => (bool?)o["stable"] ?? !UnstablePattern().IsMatch((string?)o["version"] ?? ""))
                        .Select(o => (string?)o["version"]).FirstOrDefault(v => v is not null && LoaderVersionPattern().IsMatch(v))
                    ?? throw Fail($"{name} doesn't support Minecraft {mc} yet.");
                loaderVersion = chosen;
                var profileText = await TextAsync($"{meta}/versions/loader/{mc}/{chosen}/profile/json", cancellationToken);
                versionId = (string?)JsonNode.Parse(profileText)?["id"] is { } id && VersionIdPattern().IsMatch(id) ? id : throw Fail($"{name}'s version file is malformed.");
                steps.Add(new SetupStepDto { Kind = "writeText", Label = $"{name} loader {chosen}", Target = Install($"versions/{versionId}/{versionId}.json"), Text = profileText });
                notes.Add($"{name} loader {chosen}.");
                break;
            }

            case "forge":
            case "neoforge":
            {
                var (installerUrl, id, name, picked) = loader == "forge" ? await ForgeAsync(mc, wantedLoader, cancellationToken) : await NeoForgeAsync(mc, wantedLoader, cancellationToken);
                loaderVersion = picked;
                versionId = id;
                var sha1 = (await TextAsync(installerUrl + ".sha1", cancellationToken)).Trim();
                if (!Sha1Pattern().IsMatch(sha1))
                {
                    throw Fail($"{name}'s download site didn't publish a checksum for its installer, so ModIt won't run it.");
                }

                var jar = Install($"installers/{Path.GetFileName(new Uri(installerUrl).AbsolutePath)}");
                steps.Add(new SetupStepDto { Kind = "download", Label = $"{name} installer", Url = installerUrl, Target = jar, Sha1 = sha1 });
                steps.Add(EnsureProfiles()); // the installer insists the launcher folder has a profile list
                steps.Add(new SetupStepDto
                {
                    Kind = "run",
                    Label = $"Installing {name}",
                    Program = Install($"java/{component}/bin/java.exe"),
                    Args = [new SetupArgDto(Text: "-jar"), new SetupArgDto(Path: jar), new SetupArgDto(Text: "--installClient=${install}")],
                    Unless = Install($"versions/{versionId}/{versionId}.json"),
                });
                notes.Add($"{name} {versionId}.");
                break;
            }

            default:
                throw Fail($"Unknown mod loader '{loader}'.");
        }

        // 3. The launcher profile for this instance.
        var profile = new JsonObject
        {
            ["name"] = request.InstanceName.Length <= 60 ? request.InstanceName : request.InstanceName[..60],
            ["type"] = "custom",
            ["created"] = "${now}",
            ["lastUsed"] = "${now}",
            ["icon"] = loader == "vanilla" ? "Grass" : "Furnace",
            ["lastVersionId"] = versionId,
            ["gameDir"] = "${instance}",
            ["javaDir"] = javaw,
            ["javaArgs"] = JavaArgs(request.Settings.GetValueOrDefault("memory") is { } m && MemoryChoices.Contains(m) ? m : "4"),
        };

        steps.Add(new SetupStepDto { Kind = "setJson", Label = "Launcher profile", Target = Install("launcher_profiles.json"), Pointer = ["profiles", request.InstanceId], Value = profile });
        notes.Add("The first time you press Play, the Minecraft launcher asks you to sign in with your Microsoft account and downloads the game. ModIt never sees your account.");

        return new GameSetupResult
        {
            Steps = steps,
            Launch = new LaunchDto
            {
                Program = Install("minecraft.exe"),
                Args = [new SetupArgDto(Text: "--workDir"), new SetupArgDto(Text: "${install}")],
                // Mark this instance's profile as the most recent, so the launcher opens with it selected, and give it
                // the memory currently chosen in its settings.
                Before =
                [
                    new SetupStepDto { Kind = "setJson", Target = Install("launcher_profiles.json"), Pointer = ["profiles", request.InstanceId, "lastUsed"], Value = JsonValue.Create("${now}") },
                    new SetupStepDto { Kind = "setJson", Target = Install("launcher_profiles.json"), Pointer = ["profiles", request.InstanceId, "javaArgs"], Value = JsonValue.Create(JavaArgs("${setting:memory}")) },
                ],
                OnRemove = [new SetupStepDto { Kind = "setJson", Target = Install("launcher_profiles.json"), Pointer = ["profiles", request.InstanceId] }],
            },
            Notes = notes,
            Settings = loaderVersion is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["loaderVersion"] = loaderVersion }, // what was installed
        };
    }

    /// <summary>
    /// The game's own title screen, from what the official launcher downloaded into Install (the pictures are never
    /// shipped with ModIt): the panorama from the newest asset index, and the logo and "Java Edition" line from the
    /// newest game jar. Empty until the game has been started once.
    /// </summary>
    public override async Task<GameArtworkResult> ArtworkAsync(GameArtworkParams request, CancellationToken cancellationToken)
    {
        var headers = new List<ArtFileDto>();
        foreach (var index in (await TryListAsync(request.Handle, "assets/indexes", cancellationToken))
                     .Where(n => n.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).OrderByDescending(NumericKey))
        {
            try
            {
                var objects = JsonNode.Parse((await Host.ReadTextAsync(request.Handle, $"assets/indexes/{index}", 4 * 1024 * 1024, cancellationToken)).Text)?["objects"];
                if ((string?)objects?["minecraft/textures/gui/title/background/panorama_0.png"]?["hash"] is { } hash && Sha1Pattern().IsMatch(hash))
                {
                    headers.Add(new ArtFileDto($"assets/objects/{hash[..2]}/{hash}"));
                }
            }
            catch (Exception ex) when (ex is JsonException or RpcErrorException or RemoteRpcException)
            {
                // an index we can't read: try the next
            }
        }

        var jars = new List<string>();
        foreach (var version in (await TryListAsync(request.Handle, "versions", cancellationToken)).OrderByDescending(NumericKey))
        {
            if ((await TryListAsync(request.Handle, $"versions/{version}", cancellationToken)).Contains($"{version}.jar", StringComparer.OrdinalIgnoreCase))
            {
                jars.Add($"versions/{version}/{version}.jar");
            }
        }

        return new GameArtworkResult
        {
            Header = headers,
            Logo = jars.Select(j => new ArtFileDto(j, "assets/minecraft/textures/gui/title/minecraft.png")).ToList(),
            Subtitle = jars.Select(j => new ArtFileDto(j, "assets/minecraft/textures/gui/title/edition.png")).ToList(),
        };
    }

    private async Task<IReadOnlyList<string>> TryListAsync(string handle, string path, CancellationToken cancellationToken)
    {
        try
        {
            return await Host.ListAsync(handle, path, cancellationToken);
        }
        catch (Exception ex) when (ex is RpcErrorException or RemoteRpcException)
        {
            return []; // not there (yet)
        }
    }

    /// <summary>Every file of Mojang's Java runtime for Windows, with Mojang's SHA-1s, into Install/java/&lt;component&gt;.</summary>
    private async Task<List<SetupStepDto>> JavaStepsAsync(string component, CancellationToken cancellationToken)
    {
        var all = await JsonAsync(JavaRuntimesUrl, cancellationToken);
        var runtime = (all["windows-x64"]?[component] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()
                      ?? throw Fail($"Mojang lists no Windows Java runtime '{component}'.");
        var files = (await JsonAsync((string)runtime["manifest"]!["url"]!, cancellationToken))["files"] as JsonObject
                    ?? throw Fail("Mojang's Java runtime list is malformed.");
        var label = $"Java runtime ({(string?)runtime["version"]?["name"] ?? component})";
        var steps = new List<SetupStepDto>();
        foreach (var (path, node) in files)
        {
            if ((string?)node?["type"] != "file" || node["downloads"]?["raw"] is not JsonObject raw)
            {
                continue; // directories are created as needed; Windows runtimes have no links
            }

            steps.Add(new SetupStepDto
            {
                Kind = "download",
                Label = label,
                Url = (string?)raw["url"],
                Target = Install($"java/{component}/{path}"),
                Sha1 = (string?)raw["sha1"],
                Size = (long?)raw["size"],
            });
        }

        return steps.Count > 0 ? steps : throw Fail("Mojang's Java runtime list is empty.");
    }

    public const string AssetsUrl = "https://resources.download.minecraft.net";

    /// <summary>
    /// The client jar, the libraries this PC needs, the logging config, the asset index and every asset object, each with
    /// Mojang's published SHA-1, at the paths the official launcher uses in its work folder.
    /// </summary>
    private async Task<List<SetupStepDto>> GameFilesStepsAsync(string mc, JsonNode version, CancellationToken cancellationToken)
    {
        var label = $"Minecraft {mc} game files";
        var steps = new List<SetupStepDto>();

        void Add(JsonNode? download, string path)
        {
            if (download is JsonObject d && (string?)d["url"] is { } url && (string?)d["sha1"] is { } sha1 && Sha1Pattern().IsMatch(sha1) && SafePathPattern().IsMatch(path))
            {
                steps.Add(new SetupStepDto { Kind = "download", Label = label, Url = url, Target = Install(path), Sha1 = sha1, Size = (long?)d["size"] });
            }
        }

        Add(version["downloads"]?["client"], $"versions/{mc}/{mc}.jar");
        foreach (var library in (version["libraries"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            if (!AllowedOnWindows(library["rules"] as JsonArray))
            {
                continue;
            }

            if (library["downloads"]?["artifact"] is JsonObject artifact && (string?)artifact["path"] is { } path)
            {
                Add(artifact, $"libraries/{path}");
            }

            // Older versions keep their native code in a separate "classifier" download.
            if ((string?)library["natives"]?["windows"] is { } classifier
                && library["downloads"]?["classifiers"]?[classifier.Replace("${arch}", "64", StringComparison.Ordinal)] is JsonObject native
                && (string?)native["path"] is { } nativePath)
            {
                Add(native, $"libraries/{nativePath}");
            }
        }

        if (version["logging"]?["client"]?["file"] is JsonObject log && (string?)log["id"] is { } logId)
        {
            Add(log, $"assets/log_configs/{logId}");
        }

        if (version["assetIndex"] is JsonObject index && (string?)index["id"] is { } indexId && (string?)index["url"] is { } indexUrl)
        {
            Add(index, $"assets/indexes/{indexId}.json");
            var objects = JsonNode.Parse(await TextAsync(indexUrl, cancellationToken))?["objects"] as JsonObject;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, item) in objects ?? [])
            {
                if ((string?)item?["hash"] is { } raw && Sha1Pattern().IsMatch(raw) && seen.Add(raw.ToLowerInvariant()))
                {
                    var hash = raw.ToLowerInvariant();
                    steps.Add(new SetupStepDto { Kind = "download", Label = label, Url = $"{AssetsUrl}/{hash[..2]}/{hash}", Target = Install($"assets/objects/{hash[..2]}/{hash}"), Sha1 = hash, Size = (long?)item!["size"] });
                }
            }
        }

        return steps;
    }

    /// <summary>Mojang's library rules: no rules means allowed; otherwise the last matching rule wins.</summary>
    private static bool AllowedOnWindows(JsonArray? rules)
    {
        if (rules is null || rules.Count == 0)
        {
            return true;
        }

        var allowed = false;
        foreach (var rule in rules.OfType<JsonObject>())
        {
            if (rule["features"] is not null)
            {
                continue; // launcher features (demo mode, custom resolution) never apply to libraries we need
            }

            var os = rule["os"] as JsonObject;
            var matches = os is null || ((string?)os["name"] is null or "windows" && (string?)os["arch"] is null or "x64" or "amd64");
            if (matches)
            {
                allowed = (string?)rule["action"] == "allow";
            }
        }

        return allowed;
    }

    private async Task<(string Url, string VersionId, string Name, string Version)> ForgeAsync(string mc, string? wanted, CancellationToken cancellationToken)
    {
        string v;
        if (wanted is not null && (await LoaderVersionsAsync("forge", mc, cancellationToken)).Any(x => x.Value == wanted))
        {
            v = wanted;
        }
        else
        {
            var promos = (await JsonAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json", cancellationToken))["promos"];
            v = (string?)promos?[$"{mc}-recommended"] ?? (string?)promos?[$"{mc}-latest"] ?? throw Fail($"Forge doesn't support Minecraft {mc}.");
        }

        if (!LoaderVersionPattern().IsMatch(v))
        {
            throw Fail("Forge's version list is malformed.");
        }

        return ($"https://maven.minecraftforge.net/net/minecraftforge/forge/{mc}-{v}/forge-{mc}-{v}-installer.jar", $"{mc}-forge-{v}", "Forge", v);
    }

    private async Task<(string Url, string VersionId, string Name, string Version)> NeoForgeAsync(string mc, string? wanted, CancellationToken cancellationToken)
    {
        var versions = (await LoaderVersionsAsync("neoforge", mc, cancellationToken)).Select(x => x.Value).ToList();
        var v = (wanted is not null && versions.Contains(wanted) ? wanted : null)
                ?? versions.FirstOrDefault(x => !UnstablePattern().IsMatch(x)) ?? versions.FirstOrDefault()
                ?? throw Fail(mc == "1.20.1"
                    ? "NeoForge for Minecraft 1.20.1 is an older build ModIt doesn't install; choose Forge for 1.20.1 instead."
                    : $"NeoForge doesn't support Minecraft {mc} yet.");
        return ($"https://maven.neoforged.net/releases/net/neoforged/neoforge/{v}/neoforge-{v}-installer.jar", $"neoforge-{v}", "NeoForge", v);
    }

    /// <summary>The "Mod loader version" choices: the loader's builds for the chosen loader and Minecraft version.</summary>
    public override async Task<GameSettingOptionsResult> SettingOptionsAsync(GameSettingOptionsParams request, CancellationToken cancellationToken)
    {
        if (request.Key != "loaderVersion")
        {
            return new GameSettingOptionsResult([]);
        }

        var loader = request.Settings.GetValueOrDefault("loader") ?? "";
        var mc = request.Settings.GetValueOrDefault("gameVersion")?.Trim() ?? "";
        if (!GameVersionPattern().IsMatch(mc) || loader is not ("fabric" or "quilt" or "forge" or "neoforge"))
        {
            return new GameSettingOptionsResult([]);
        }

        try
        {
            var versions = await LoaderVersionsAsync(loader, mc, cancellationToken);
            return new GameSettingOptionsResult(versions.Select(v => v.Value).ToList()) { Labels = versions.Select(v => v.Label).ToList() };
        }
        catch (RpcErrorException)
        {
            return new GameSettingOptionsResult([]); // offline, or the loader doesn't support that version
        }
    }

    /// <summary>
    /// A loader's builds for a Minecraft version, stable ones first (newest first), then test builds marked "(beta)";
    /// the first one is what ModIt installs when nothing is chosen.
    /// </summary>
    private async Task<List<(string Value, string Label)>> LoaderVersionsAsync(string loader, string mc, CancellationToken cancellationToken)
    {
        List<(string Version, bool Stable, string? Note)> found;
        switch (loader)
        {
            case "fabric":
            case "quilt":
            {
                var meta = loader == "fabric" ? "https://meta.fabricmc.net/v2" : "https://meta.quiltmc.org/v3";
                var list = await JsonAsync($"{meta}/versions/loader/{mc}", cancellationToken) as JsonArray;
                found = (list ?? []).OfType<JsonObject>().Select(o => o["loader"] as JsonObject).OfType<JsonObject>()
                    .Select(o => ((string?)o["version"], (bool?)o["stable"] ?? !UnstablePattern().IsMatch((string?)o["version"] ?? "")))
                    .Where(x => x.Item1 is not null && LoaderVersionPattern().IsMatch(x.Item1))
                    .Select(x => (x.Item1!, x.Item2, (string?)null)).ToList();
                break;
            }

            case "neoforge":
            {
                var prefix = NeoForgePrefix(mc);
                var xml = XDocument.Parse(await TextAsync("https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml", cancellationToken));
                found = xml.Descendants("version").Select(e => e.Value.Trim())
                    .Where(v => v.StartsWith(prefix, StringComparison.Ordinal) && LoaderVersionPattern().IsMatch(v))
                    .OrderByDescending(NumericKey, StringComparer.Ordinal)
                    .Select(v => (v, !UnstablePattern().IsMatch(v), (string?)null)).ToList();
                break;
            }

            case "forge":
            {
                var xml = XDocument.Parse(await TextAsync("https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml", cancellationToken));
                var promos = (await JsonAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json", cancellationToken))["promos"];
                var recommended = (string?)promos?[$"{mc}-recommended"];
                var latest = (string?)promos?[$"{mc}-latest"];
                found = xml.Descendants("version").Select(e => e.Value.Trim())
                    .Where(v => v.StartsWith(mc + "-", StringComparison.Ordinal)).Select(v => v[(mc.Length + 1)..])
                    .Where(v => LoaderVersionPattern().IsMatch(v) && !v.Contains('-', StringComparison.Ordinal))
                    .OrderByDescending(NumericKey, StringComparer.Ordinal)
                    .Select(v => (v, true, v == recommended ? "recommended" : v == latest ? "latest" : null)).ToList();
                if (recommended is not null && found.FindIndex(x => x.Version == recommended) is > 0 and var at)
                {
                    var r = found[at];
                    found.RemoveAt(at);
                    found.Insert(0, r); // Forge's own recommendation is what it installs by default
                }

                break;
            }

            default:
                return [];
        }

        return found.Where(x => x.Stable).Concat(found.Where(x => !x.Stable))
            .Select(x => (x.Version, x.Version + (x.Note is { } n ? $" ({n})" : x.Stable ? "" : " (beta)"))).ToList();
    }

    /// <summary>NeoForge numbers its builds after the Minecraft version: 1.21.1 → "21.1.", 1.21 → "21.0.", 26.1.2 → "26.1.2.".</summary>
    public static string NeoForgePrefix(string mc)
    {
        if (!mc.StartsWith("1.", StringComparison.Ordinal))
        {
            return mc + ".";
        }

        var parts = mc[2..].Split('.');
        return $"{parts[0]}.{(parts.Length > 1 ? parts[1] : "0")}.";
    }

    private static string NumericKey(string version) =>
        string.Concat(Regex.Split(version, "[^0-9]+").Where(p => p.Length > 0).Take(6).Select(p => p.PadLeft(8, '0')));

    private static SetupStepDto EnsureProfiles() =>
        new() { Kind = "setJson", Label = "Launcher profiles", Target = Install("launcher_profiles.json"), Pointer = ["version"], Value = JsonValue.Create(3) };

    private static PathRefDto Install(string path) => new("install", path);

    private async Task<JsonNode> JsonAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            return JsonNode.Parse(await TextAsync(url, cancellationToken)) ?? throw Fail($"{new Uri(url).Host} returned nothing.");
        }
        catch (JsonException)
        {
            throw Fail($"{new Uri(url).Host} returned something unexpected.");
        }
    }

    private async Task<string> TextAsync(string url, CancellationToken cancellationToken)
    {
        var result = await Host.NetFetchAsync(url, null, 4 * 1024 * 1024, cancellationToken);
        return result.Status is >= 200 and <= 299 && result.Text is not null
            ? result.Text
            : throw Fail(result.Status == 404 ? $"Not found on {new Uri(url).Host}." : $"{new Uri(url).Host} answered {result.Status}.");
    }

    private static RpcErrorException Fail(string message) => new(RpcErrorCodes.ApplicationError, message);

    [GeneratedRegex(@"^[0-9][0-9A-Za-z.\-_ ]{0,39}$")]
    private static partial Regex GameVersionPattern();

    [GeneratedRegex(@"^[0-9A-Za-z][0-9A-Za-z.+\-_]{0,63}$")]
    private static partial Regex LoaderVersionPattern();

    [GeneratedRegex(@"^[0-9A-Za-z][0-9A-Za-z.+\-_ ]{0,99}$")]
    private static partial Regex VersionIdPattern();

    [GeneratedRegex("^[a-z][a-z0-9-]{0,39}$")]
    private static partial Regex ComponentPattern();

    [GeneratedRegex("^[0-9a-fA-F]{40}$")]
    private static partial Regex Sha1Pattern();

    [GeneratedRegex(@"^(?!.*\.\.)[A-Za-z0-9_][A-Za-z0-9_.+\-/]{0,299}$")]
    private static partial Regex SafePathPattern();

    [GeneratedRegex("(?i)beta|alpha|-pre|-rc|snapshot")]
    private static partial Regex UnstablePattern();
}
