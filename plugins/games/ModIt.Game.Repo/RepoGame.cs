using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Game.Repo;

/// <summary>
/// R.E.P.O. (Unity, BepInEx 5). Mods are Thunderstore packages; files go where BepInEx expects them,
/// matching the layout r2modman/Thunderstore Mod Manager produce (GAME_INTEGRATION_SPEC.md §3):
///   BepInExPack            → game root (BepInEx/, winhttp.dll, doorstop_config.ini)
///   BepInEx/plugins, plugins/, loose files → BepInEx/plugins/&lt;Owner-Name&gt;/
///   BepInEx/patchers, patchers/            → BepInEx/patchers/&lt;Owner-Name&gt;/
///   BepInEx/config, config/                → BepInEx/config/ (shared)
/// ModIt deploys into the game folder (originals such as an existing winhttp.dll are backed up and restored).
/// </summary>
public sealed partial class RepoGame : GamePlugin
{
    public const string SteamAppId = "3241660";
    public const string BepInExPack = "BepInEx-BepInExPack";

    public override Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new GameDescribeResult(
        [
            new GameTypeInfo
            {
                GameType = "repo",
                DisplayName = "R.E.P.O.",
                Description = "Thunderstore mods with BepInEx",
                Roots = new Dictionary<string, string> { ["game"] = "" },
                AddMode = "detect",
                SteamAppId = SteamAppId,
                RequiredFiles = ["REPO.exe"],
                LaunchUri = $"steam://rungameid/{SteamAppId}",
                // Games\R.E.P.O.\<Modlist>\: root\ (its own copy of the game: BepInEx and its plugins go there, never into
                // Steam's folder; Play starts REPO.exe there), mods\<Mod>\, overwrite\. The game's large Unity data files
                // never change, so they're hard links to Steam's; BepInEx configs are private copies.
                ModlistFolder = new ModlistFolderDto("REPO.exe") { Link = ["REPO_Data/*.assets", "REPO_Data/*.resS", "REPO_Data/*.resource", "REPO_Data/StreamingAssets/*"] },
                ModlistLayout = new ModlistLayoutDto
                {
                    Folders = ["overwrite"],
                    ModsFolder = "mods",
                    CopyPatterns = ["*.cfg", "*.json", "*.ini", "*.txt", "*.yml", "*.yaml"],
                },
                FileTypes =
                [
                    new FileTypeDto("mod", "Mods", "A Thunderstore package or BepInEx plugin (.zip)."),
                    new FileTypeDto("config", "Config files", "BepInEx settings: the files in the .zip go into BepInEx/config."),
                ],
                Views =
                [
                    new GameViewDto("overview", "Overview", "overview"),
                    new GameViewDto("mods", "Mods", "mods"),
                    new GameViewDto("browse", "Get mods", "browse"),
                    new GameViewDto("files", "Files", "files"),
                ],
            },
        ]));

    public override async Task<PlanInstallResult> PlanInstallAsync(PlanInstallParams request, CancellationToken cancellationToken)
    {
        if (request.FileType == "config")
        {
            // A BepInEx/config or config folder in the archive is used as it is; otherwise its files are the config files.
            var files = request.Files.Select(f => f.Replace('\\', '/')).ToList();
            var from = new[] { "BepInEx/config", "config" }.FirstOrDefault(d => files.Any(f => f.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase))) ?? "";
            return new PlanInstallResult { Rules = [new MappingRuleDto(from, "game", "BepInEx/config")], StripSingleTopFolder = from.Length == 0, Notes = ["Config files (BepInEx/config)."] };
        }

        // A zip of mod zips (e.g. several Thunderstore packages saved together): installed from a file, each becomes its own mod.
        var parts = request.Files.Select(f => f.Replace('\\', '/')).ToList();
        var top = parts.Select(f => f.Contains('/') ? f[..f.IndexOf('/')] : null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var inner = top.Count == 1 && top[0] is { } wrapper ? parts.Select(f => f[(wrapper.Length + 1)..]).ToList() : parts;
        if (inner.Count >= 2 && inner.All(f => !f.Contains('/') && f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
        {
            var bundle = Path.GetFileNameWithoutExtension(request.ArchiveFileName ?? "Mods");
            return new PlanInstallResult
            {
                Rules = [new MappingRuleDto("", "game", $"BepInEx/plugins/{bundle}")],
                StripSingleTopFolder = true,
                ModName = bundle,
                Notes = [$"A collection of {inner.Count} mod archives; each is installed as its own mod."],
                Split = parts,
            };
        }

        var (fullName, version) = await IdentifyAsync(request, cancellationToken);
        if (string.Equals(fullName, BepInExPack, StringComparison.OrdinalIgnoreCase) ||
            request.Files.Any(f => f.StartsWith("BepInExPack/BepInEx/core/", StringComparison.OrdinalIgnoreCase)))
        {
            return new PlanInstallResult
            {
                Rules = [new MappingRuleDto("BepInExPack", "game", "")],
                StripSingleTopFolder = false,
                ModName = fullName ?? BepInExPack,
                Version = version,
                Notes = ["BepInEx (mod loader) goes into the game folder; existing loader files there are backed up first."],
            };
        }

        if (fullName is null)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError,
                "This archive doesn't look like a Thunderstore package (no manifest.json and no recognizable name). Install it from Thunderstore, or name the file Owner-Name-1.0.0.zip.");
        }

        var plugins = $"BepInEx/plugins/{fullName}";
        var patchers = $"BepInEx/patchers/{fullName}";
        return new PlanInstallResult
        {
            Rules =
            [
                new MappingRuleDto("BepInEx/plugins", "game", plugins),
                new MappingRuleDto("BepInEx/patchers", "game", patchers),
                new MappingRuleDto("BepInEx/config", "game", "BepInEx/config"),
                new MappingRuleDto("plugins", "game", plugins),
                new MappingRuleDto("patchers", "game", patchers),
                new MappingRuleDto("config", "game", "BepInEx/config"),
                new MappingRuleDto("", "game", plugins),
            ],
            StripSingleTopFolder = false,
            ModName = fullName,
            Version = version,
        };
    }

    /// <summary>Package identity from (1) the source's hint, (2) the archive name "Owner-Name-1.2.3.zip", (3) manifest.json.</summary>
    private async Task<(string? FullName, string? Version)> IdentifyAsync(PlanInstallParams request, CancellationToken cancellationToken)
    {
        foreach (var candidate in new[] { request.PackageHint, Path.GetFileNameWithoutExtension(request.ArchiveFileName ?? "") })
        {
            var m = candidate is null ? null : PackageName().Match(candidate);
            if (m is { Success: true })
            {
                return (m.Groups["id"].Value, m.Groups["version"].Value);
            }
        }

        if (request.Files.Contains("manifest.json") && GrantedPermissions.Contains(Permissions.ArchiveRead))
        {
            var text = await Host.ReadTextAsync(request.ArchiveHandle, "manifest.json", 64 * 1024, cancellationToken);
            try
            {
                using var doc = JsonDocument.Parse(text.Text);
                var root = doc.RootElement;
                var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
                var ns = root.TryGetProperty("namespace", out var o) ? o.GetString() : root.TryGetProperty("author", out var a) ? a.GetString() : null;
                var version = root.TryGetProperty("version_number", out var v) ? v.GetString() : null;
                if (name is not null && SafeSegment().IsMatch(name) && (ns is null || SafeSegment().IsMatch(ns)))
                {
                    // Thunderstore manifests usually lack the owner; fall back to the bare name.
                    return (ns is null ? name : $"{ns}-{name}", version);
                }
            }
            catch (JsonException)
            {
            }
        }

        return (null, null);
    }

    [GeneratedRegex(@"^(?<id>[A-Za-z0-9_]+-[A-Za-z0-9_]+)-(?<version>\d+(\.\d+)*)$")]
    private static partial Regex PackageName();

    [GeneratedRegex(@"^[A-Za-z0-9_]+$")]
    private static partial Regex SafeSegment();
}
