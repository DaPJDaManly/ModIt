using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Game.Chernobylite;

/// <summary>
/// Chernobylite (Unreal Engine 4, Steam 1016800). Mods on Nexus Mods are .pak files, which go into
/// ChernobylGame\Content\Paks next to the game's own, and ReShade presets, which go next to the real executable in
/// ChernobylGame\Binaries\Win64. An archive that has the game's folders in it is used as it is.
/// </summary>
public sealed class ChernobyliteGame : GamePlugin
{
    public const string SteamAppId = "1016800";
    private const string Project = "ChernobylGame";
    private const string Paks = Project + "/Content/Paks";
    private const string Binaries = Project + "/Binaries/Win64";

    private static readonly string[] PakFiles = [".pak", ".ucas", ".utoc", ".sig"];

    /// <summary>Programs and saved tables other tools open; ModIt can't install them into the game.</summary>
    private static readonly string[] CheatTables = [".ct", ".cetrainer"];

    public override Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new GameDescribeResult(
        [
            new GameTypeInfo
            {
                GameType = "chernobylite",
                DisplayName = "Chernobylite",
                Description = "Pak mods and ReShade presets",
                Roots = new Dictionary<string, string> { ["game"] = "" },
                AddMode = "detect",
                SteamAppId = SteamAppId,
                RequiredFiles = ["ChernobylGame.exe"],
                LaunchUri = $"steam://rungameid/{SteamAppId}",
                // Each modlist plays from its own copy of the game folder. The game's own paks and videos are by far its
                // largest files and never change, so they're hard links to Steam's.
                ModlistFolder = new ModlistFolderDto("ChernobylGame.exe") { Link = [Paks + "/*", Project + "/Content/Movies/*"], ProgramFolder = Binaries },
                ModlistLayout = new ModlistLayoutDto
                {
                    Folders = ["overwrite"],
                    ModsFolder = "mods",
                    CopyPatterns = ["*.ini", "*.cfg", "*.json", "*.txt"],
                },
                FileTypes =
                [
                    new FileTypeDto("mod", "Mods", "Pak files, or an archive with the game's own folders."),
                    new FileTypeDto("reshade", "ReShade files", "A ReShade preset or its files: they go next to the game's executable."),
                ],
                Views =
                [
                    new GameViewDto("overview", "Overview", "overview"),
                    new GameViewDto("mods", "Mods", "mods", Description: "Lower in the list wins when two mods replace the same file."),
                    new GameViewDto("browse", "Get mods", "browse"),
                    new GameViewDto("files", "Conflicts", "files"),
                ],
            },
        ]));

    public override Task<PlanInstallResult> PlanInstallAsync(PlanInstallParams request, CancellationToken cancellationToken)
    {
        var files = request.Files.Select(f => f.Replace('\\', '/')).ToList();

        // Where the game's folder structure starts in the archive, whatever folders are around it.
        foreach (var (folder, to) in new[] { (Project, Project), ("Content/Paks", Paks), ("Binaries/Win64", Binaries), ("Paks", Paks) })
        {
            if (FolderIn(files, folder) is not { } found)
            {
                continue;
            }

            var rules = new List<MappingRuleDto> { new(found, "game", to) };
            var notes = new List<string>();
            if (folder == Project && FolderIn(files, "Engine") is { } engine && Parent(engine) == Parent(found))
            {
                rules.Add(new MappingRuleDto(engine, "game", "Engine"));
            }

            var left = files.Count(f => !rules.Any(r => f.StartsWith(r.From + "/", StringComparison.OrdinalIgnoreCase)));
            if (left > 0)
            {
                notes.Add($"{left} file(s) outside the game's folders (such as readmes) were not installed.");
            }

            return Plan(rules, notes);
        }

        // Loose paks, possibly in folders: each goes straight into Paks (readmes and pictures next to them don't).
        var paks = files.Where(f => PakFiles.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToList();
        if (paks.Count > 0)
        {
            if (paks.GroupBy(f => f[(f.LastIndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            {
                throw new RpcErrorException(RpcErrorCodes.ApplicationError,
                    "This archive has several versions of the same .pak file in different folders. Extract it, zip just the version you want, and install that.");
            }

            return Plan(paks.Select(f => new MappingRuleDto(f, "game", $"{Paks}/{f[(f.LastIndexOf('/') + 1)..]}")).ToList(), ["Pak files go into the game's Paks folder."]);
        }

        if (request.FileType == "reshade" || files.Any(IsReShade))
        {
            var root = files.Where(IsReShade).Select(Parent).OrderBy(p => p.Length).FirstOrDefault() ?? "";
            // Shader folders sit next to the preset or the DLL.
            root = root.EndsWith("/reshade-shaders", StringComparison.OrdinalIgnoreCase) ? Parent(root) : root.Equals("reshade-shaders", StringComparison.OrdinalIgnoreCase) ? "" : root;
            return Plan([new MappingRuleDto(root, "game", Binaries)], ["ReShade files go next to the game's executable."]);
        }

        throw new RpcErrorException(RpcErrorCodes.ApplicationError, files.Any(f => CheatTables.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            ? "This is a Cheat Engine table, not a mod that goes into the game's folder. Open it with Cheat Engine instead."
            : "ModIt found nothing here that goes into Chernobylite: no .pak file, ReShade preset or game folders. Check the mod's page for how it's installed.");
    }

    private static Task<PlanInstallResult> Plan(IReadOnlyList<MappingRuleDto> rules, IReadOnlyList<string> notes) =>
        Task.FromResult(new PlanInstallResult { Rules = rules.ToList(), StripSingleTopFolder = false, Notes = notes.ToList() });

    private static bool IsReShade(string file)
    {
        var name = file[(file.LastIndexOf('/') + 1)..];
        return name.EndsWith(".fx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".fxh", StringComparison.OrdinalIgnoreCase)
            || name.Equals("dxgi.dll", StringComparison.OrdinalIgnoreCase) || name.Equals("d3d11.dll", StringComparison.OrdinalIgnoreCase)
            || (name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && Parent(file).Length == 0)
            || name.Contains("reshade", StringComparison.OrdinalIgnoreCase);
    }

    private static string Parent(string path) => path.LastIndexOf('/') is > 0 and var at ? path[..at] : "";

    /// <summary>The shortest path in the archive that ends in <paramref name="folder"/> and has files under it.</summary>
    private static string? FolderIn(IReadOnlyList<string> files, string folder) =>
        files.Select(f => ("/" + f).IndexOf("/" + folder + "/", StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? f[..(at + folder.Length)] : null)
            .OfType<string>().OrderBy(p => p.Length).FirstOrDefault();
}
