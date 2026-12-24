using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Game.Minecraft;

/// <summary>
/// Minecraft: Java Edition instances (GAME_INTEGRATION_SPEC.md §5). An instance is a game directory the user creates;
/// the official launcher runs it when an installation's "game directory" points there. Mods are .jar files deployed
/// whole into mods/; resource and shader packs are zips deployed whole into resourcepacks/ and shaderpacks/.
/// </summary>
public sealed partial class MinecraftGame : GamePlugin
{
    public static readonly string[] Loaders = ["fabric", "quilt", "neoforge", "forge"];

    /// <summary>Memory for the game, in GB (the launcher profile's -Xmx).</summary>
    public static readonly string[] MemoryChoices = ["2", "3", "4", "5", "6", "8", "10", "12", "16", "20", "24", "32"];

    /// <summary>The kinds of files an instance takes, each in its own folder.</summary>
    public static readonly FileTypeDto[] FileTypes =
    [
        new("mod", "Mods", "A .jar the mod loader loads (mods folder)."),
        new("resourcepack", "Resource packs", "A .zip of textures, sounds or models (resourcepacks folder)."),
        new("shader", "Shader packs", "A .zip of shaders; needs Iris or OptiFine (shaderpacks folder)."),
        new("config", "Config files", "Mod settings: the files in the .zip go into the config folder."),
        new("bundle", "Several (mods, config…)", "A .zip with instance folders such as mods/, config/ or resourcepacks/ inside."),
    ];

    /// <summary>Instance sub-folders a bundle archive may contain (copied as they are).</summary>
    private static readonly string[] InstanceFolders = ["mods", "config", "resourcepacks", "shaderpacks", "defaultconfigs", "kubejs"];

    public override Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new GameDescribeResult(
        [
            new GameTypeInfo
            {
                GameType = "instance",
                DisplayName = "Minecraft: Java Edition",
                Description = "An instance with its own mods, resource packs and shader packs. ModIt can create one for you (with the official launcher, Java and your mod loader), or manage an instance folder you already have.",
                Roots = new Dictionary<string, string> { ["instance"] = "" },
                AddMode = "folder",
                Managed = new ManagedGameDto("Minecraft", "Modlist"),
                // Games\Minecraft\<Modlist>\ is the instance: mods\, config\, resourcepacks\, shaderpacks\ (the game adds
                // saves\, logs\ and the rest when it runs). Mod jars are hard links; configs are private copies.
                ModlistLayout = new ModlistLayoutDto
                {
                    Folders = ["mods", "config", "resourcepacks", "shaderpacks"],
                    CopyPatterns = ["*.json", "*.json5", "*.toml", "*.cfg", "*.properties", "*.txt", "*.yml", "*.yaml", "*.snbt"],
                },
                GeneratesFiles = true, // no files: it checks the mods (requirements, conflicts, loader, Minecraft version) before each deploy
                ModInfoFiles = JarMetadata, // read from mod-site files to recommend a version by what is inside the jar
                Documents = Documents, // the server list and options.txt, editable on the Overview
                FileTypes = FileTypes, // what an uploaded file is, so it lands in the right folder for friends
                ShareableFiles =
                [
                    new ShareableFileDto("instance", "options.txt", "Game options (options.txt)"),
                    new ShareableFileDto("instance", "servers.dat", "Server list"),
                    new ShareableFileDto("instance", "config", "Mod config files (config)"),
                    new ShareableFileDto("instance", "defaultconfigs", "Default configs (defaultconfigs)"),
                    new ShareableFileDto("instance", "kubejs", "KubeJS scripts (kubejs)"),
                ],
                Artwork = new GameArtworkDto(Header: "art/game.png", Instance: "art/instance.png", FromGameFiles: true) { ReadFolders = ["assets/indexes", "versions"] },
                ProfileTerm = "Profile",
                Views =
                [
                    new GameViewDto("overview", "Overview", "overview"),
                    new GameViewDto("mods", "Mods", "mods", "mods/"),
                    new GameViewDto("resourcepacks", "Resource packs", "mods", "resourcepacks/"),
                    new GameViewDto("shaderpacks", "Shader packs", "mods", "shaderpacks/"),
                    new GameViewDto("browse", "Get mods", "browse"),
                    new GameViewDto("get-resourcepacks", "Get resource packs", "browse", Content: "resourcepack"),
                    new GameViewDto("get-shaderpacks", "Get shader packs", "browse", Content: "shader"),
                    new GameViewDto("files", "Files", "files"),
                ],
                Settings =
                [
                    new GameSettingDto("loader", "Mod loader", Loaders, "fabric", "The loader this modlist runs. Mod sources only offer mods for it. Chosen when the modlist is made.") { Locked = true },
                    new GameSettingDto("gameVersion", "Minecraft version", [], "1.21.1", "For example 1.21.1. Mod sources only offer mods for this version. Chosen when the modlist is made.") { Locked = true },
                    new GameSettingDto("loaderVersion", "Mod loader version", [], "", "Which build of the mod loader to install. The newest stable one is chosen unless you pick another. You can change it later; ModIt then installs that build.") { OptionsFrom = ["loader", "gameVersion"], NeedsSetup = true },
                    new GameSettingDto("memory", "Memory (GB)", MemoryChoices, "4", "How much of your PC's memory (RAM) the game may use. Most mod packs want 6 to 8 GB; leave at least 4 GB for Windows. Used the next time you press Play.") { Kind = "memory" },
                ],
            },
        ]));

    public override async Task<PlanInstallResult> PlanInstallAsync(PlanInstallParams request, CancellationToken cancellationToken)
    {
        var files = request.Files.Select(f => f.Replace('\\', '/')).ToList();
        var top = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        var fileName = SafeFileName(request.ArchiveFileName ?? "mod.jar");
        request.Settings.TryGetValue("loader", out var instanceLoader);

        // 0. The uploader said what it is: put it where that kind goes ("mod" and "bundle" are worked out below).
        switch (request.FileType)
        {
            case "resourcepack":
                return Whole("resourcepacks", fileName, "Resource pack");
            case "shader":
                return Whole("shaderpacks", fileName, "Shader pack (needs Iris or OptiFine)");
            case "config":
            {
                // A config/ folder in the archive is used as it is; otherwise the archive's files are the config folder's.
                var inner = StripWrapper(files);
                var wrap = inner.Count > 0 && !ReferenceEquals(inner, files) ? files[0][..files[0].IndexOf('/')] : null;
                var from = inner.Any(f => f.StartsWith("config/", StringComparison.OrdinalIgnoreCase)) ? "config" : "";
                from = wrap is null ? from : from.Length == 0 ? wrap : $"{wrap}/{from}";
                return new PlanInstallResult { Rules = [new MappingRuleDto(from, "instance", "config")], StripSingleTopFolder = false, Notes = ["Config files."] };
            }
        }

        // 1. A mod: a jar with loader metadata at its root.
        if (fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || ModMetadataFiles.Any(top.Contains))
        {
            var meta = await ReadModMetadataAsync(request.ArchiveHandle, top, cancellationToken);
            var notes = new List<string>();
            if (meta.Loader is null)
            {
                notes.Add("No Fabric, Quilt, NeoForge or Forge metadata was found in this jar; it may not be a mod.");
            }
            else if (instanceLoader is not null && !Compatible(instanceLoader, meta.Loader))
            {
                notes.Add($"This is a {Display(meta.Loader)} mod, but this instance uses {Display(instanceLoader)}. It probably won't load.");
            }

            return new PlanInstallResult
            {
                Rules = [],
                KeepArchive = new WholeArchiveDto("instance", "mods/" + (fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? fileName : fileName + ".jar")),
                ModName = meta.Name ?? meta.Id,
                Version = meta.Version,
                Notes = notes,
            };
        }

        // 2. Resource pack / data pack / shader pack: zips the game reads directly.
        if (top.Contains("pack.mcmeta"))
        {
            if (files.Any(f => f.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)))
            {
                return Whole("resourcepacks", fileName, "Resource pack");
            }

            throw new RpcErrorException(RpcErrorCodes.ApplicationError,
                "This is a data pack. Data packs belong to a single world (saves/<world>/datapacks), which ModIt can't manage yet; add it from the game's world settings.",
                ErrorCodes.NotSupported);
        }

        if (files.Any(f => f.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase)))
        {
            return Whole("shaderpacks", fileName, "Shader pack (needs Iris or OptiFine)");
        }

        // 3. A bundle: jars at the top level, or instance folders (mods/, config/, …), possibly under one wrapper folder.
        //    When it holds nothing but separate mods and packs, say so: installed from a file, each becomes its own mod.
        var stripped = StripWrapper(files);
        var split = CollectionParts(files, stripped);

        // Rules name paths as they are in the archive (ModIt's own top-folder stripping is off): a wrapper folder is
        // written into each rule, while a single "mods/" folder stays what it is.
        var wrapper = stripped.Count > 0 && !ReferenceEquals(stripped, files) ? files[0][..files[0].IndexOf('/')] : null;
        string From(string dir) => wrapper is null ? dir : dir.Length == 0 ? wrapper : $"{wrapper}/{dir}";
        if (stripped.Count > 0 && stripped.All(f => !f.Contains('/') && f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
        {
            return new PlanInstallResult { Rules = [new MappingRuleDto(From(""), "instance", "mods")], StripSingleTopFolder = false, Notes = [$"{stripped.Count} mod jar(s) from one archive."], Split = split };
        }

        var folders = InstanceFolders.Where(d => stripped.Any(f => f.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase))).ToList();
        if (folders.Count > 0)
        {
            return new PlanInstallResult { Rules = folders.Select(d => new MappingRuleDto(From(d), "instance", d)).ToList(), StripSingleTopFolder = false, Split = split };
        }

        throw new RpcErrorException(RpcErrorCodes.ApplicationError,
            "This doesn't look like a Minecraft mod (.jar), resource pack or shader pack, so ModIt doesn't know where it goes.", ErrorCodes.NotSupported);
    }

    private static PlanInstallResult Whole(string folder, string fileName, string what) => new()
    {
        Rules = [],
        KeepArchive = new WholeArchiveDto("instance", $"{folder}/{(fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? fileName : fileName + ".zip")}"),
        Notes = [what + "."],
    };

    /// <summary>
    /// The archive's files when every one is a separate mod jar (at the top or in mods/) or a pack zip (in
    /// resourcepacks/ or shaderpacks/), and there are at least two. Anything else (e.g. config/) keeps it one bundle,
    /// since those files belong together.
    /// </summary>
    public static IReadOnlyList<string> CollectionParts(IReadOnlyList<string> files, IReadOnlyList<string> stripped)
    {
        static bool IsPart(string f) =>
            (!f.Contains('/') && f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) ||
            (f.Count(c => c == '/') == 1 && f.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) ||
            (f.Count(c => c == '/') == 1 && (f.StartsWith("resourcepacks/", StringComparison.OrdinalIgnoreCase) || f.StartsWith("shaderpacks/", StringComparison.OrdinalIgnoreCase))
             && f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

        return stripped.Count >= 2 && stripped.All(IsPart) ? files : [];
    }

    private static List<string> StripWrapper(List<string> files)
    {
        var firsts = files.Select(f => f.Contains('/') ? f[..f.IndexOf('/')] : null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return firsts.Count == 1 && firsts[0] is { } wrapper && !InstanceFolders.Contains(wrapper, StringComparer.OrdinalIgnoreCase)
            ? files.Select(f => f[(wrapper.Length + 1)..]).ToList()
            : files;
    }

    /// <summary>Quilt also loads Fabric mods; every other combination needs the matching loader.</summary>
    public static bool Compatible(string instanceLoader, string modLoader) =>
        string.Equals(instanceLoader, modLoader, StringComparison.OrdinalIgnoreCase) ||
        (instanceLoader.Equals("quilt", StringComparison.OrdinalIgnoreCase) && modLoader.Equals("fabric", StringComparison.OrdinalIgnoreCase));

    private static string Display(string loader) => loader.ToLowerInvariant() switch
    {
        "neoforge" => "NeoForge",
        "forge" => "Forge",
        "quilt" => "Quilt",
        "fabric" => "Fabric",
        _ => loader,
    };

    private static readonly string[] ModMetadataFiles = ["fabric.mod.json", "quilt.mod.json", "META-INF/neoforge.mods.toml", "META-INF/mods.toml", "mcmod.info"];

    public sealed record ModMetadata(string? Loader, string? Id, string? Name, string? Version);

    private async Task<ModMetadata> ReadModMetadataAsync(string handle, HashSet<string> files, CancellationToken cancellationToken)
    {
        async Task<string?> Read(string path) =>
            files.Contains(path) ? (await Host.ReadTextAsync(handle, path, 512 * 1024, cancellationToken)).Text : null;

        try
        {
            if (await Read("quilt.mod.json") is { } quilt)
            {
                return ParseQuilt(quilt);
            }

            if (await Read("fabric.mod.json") is { } fabric)
            {
                return ParseFabric(fabric);
            }

            foreach (var (path, loader) in new[] { ("META-INF/neoforge.mods.toml", "neoforge"), ("META-INF/mods.toml", "forge") })
            {
                if (await Read(path) is { } toml)
                {
                    var meta = ParseModsToml(toml, loader);
                    if (meta.Version is null || meta.Version.Contains("${", StringComparison.Ordinal))
                    {
                        var manifest = await Read("META-INF/MANIFEST.MF");
                        meta = meta with { Version = manifest is null ? null : ManifestVersion(manifest) };
                    }

                    return meta;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or RpcErrorException or RemoteRpcException)
        {
            // Unreadable metadata: treat as unknown rather than failing the install.
        }

        return new ModMetadata(null, null, null, null);
    }

    public static ModMetadata ParseFabric(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        return new ModMetadata("fabric", Str(root, "id"), Str(root, "name"), Str(root, "version"));
    }

    public static ModMetadata ParseQuilt(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("quilt_loader", out var ql) || ql.ValueKind != JsonValueKind.Object)
        {
            return new ModMetadata("quilt", null, null, null);
        }

        var name = ql.TryGetProperty("metadata", out var md) ? Str(md, "name") : null;
        return new ModMetadata("quilt", Str(ql, "id"), name, Str(ql, "version"));
    }

    /// <summary>Reads modId / version / displayName from the first [[mods]] table (enough TOML for identification).</summary>
    public static ModMetadata ParseModsToml(string toml, string loader)
    {
        var inMods = false;
        string? id = null, name = null, version = null;
        foreach (var raw in toml.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                if (inMods && id is not null)
                {
                    break;
                }

                inMods = line == "[[mods]]";
                continue;
            }

            if (!inMods)
            {
                continue;
            }

            var match = TomlString().Match(line);
            if (match.Success)
            {
                switch (match.Groups["key"].Value)
                {
                    case "modId": id = match.Groups["value"].Value; break;
                    case "displayName": name = match.Groups["value"].Value; break;
                    case "version": version = match.Groups["value"].Value; break;
                }
            }
        }

        return new ModMetadata(loader, id, name, version);
    }

    private static string? ManifestVersion(string manifest) =>
        manifest.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Implementation-Version:", StringComparison.Ordinal))?["Implementation-Version:".Length..].Trim();

    [GeneratedRegex("""^(?<key>[A-Za-z]+)\s*=\s*["'](?<value>[^"']*)["']""")]
    private static partial Regex TomlString();

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string SafeFileName(string name)
    {
        var file = Path.GetFileName(name.Replace('\\', '/'));
        var safe = string.Concat(file.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+' ? c : '_')).Trim('.');
        return safe.Length == 0 ? "mod.jar" : safe.Length > 120 ? safe[^120..] : safe;
    }
}
