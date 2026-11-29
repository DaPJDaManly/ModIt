using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

return await PluginRuntime.RunAsync(new GenericFolderGame());

/// <summary>
/// "Custom folder" games: the user picks any folder and archive contents are copied into it 1:1.
/// A wrapper folder (e.g. "MyMod/…") is stripped when it is the only thing at the archive's top level.
/// This is the game-agnostic fallback; real games get dedicated plugins.
/// </summary>
public sealed class GenericFolderGame : GamePlugin
{
    public override Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new GameDescribeResult(
        [
            new GameTypeInfo
            {
                GameType = "folder",
                DisplayName = "Custom folder",
                Description = "Any folder you choose. Archive contents are copied into it as they are.",
                Roots = new Dictionary<string, string> { ["game"] = "" },
                AddMode = "folder",
            },
        ]));

    public override async Task<PlanInstallResult> PlanInstallAsync(PlanInstallParams request, CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        var wrapper = SingleTopFolder(request.Files);
        if (wrapper is not null)
        {
            notes.Add($"Removed the wrapper folder '{wrapper}'.");
        }

        // Archives commonly ship documentation at the top level; it is installed too, but say so.
        var readme = request.Files.FirstOrDefault(f => Path.GetFileName(f).StartsWith("readme", StringComparison.OrdinalIgnoreCase));
        if (readme is not null && request.Files.Count > 1)
        {
            var text = await Host.ReadTextAsync(request.ArchiveHandle, readme, 4096, cancellationToken);
            notes.Add($"Includes '{Path.GetFileName(readme)}' ({text.Text.Length:N0}{(text.Truncated ? "+" : "")} characters).");
        }

        return new PlanInstallResult
        {
            Rules = [new MappingRuleDto("", "game", "")],
            StripSingleTopFolder = true,
            Notes = notes,
        };
    }

    private static string? SingleTopFolder(IReadOnlyList<string> files)
    {
        string? top = null;
        foreach (var f in files)
        {
            var slash = f.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0)
            {
                return null;
            }

            var first = f[..slash];
            if (top is null)
            {
                top = first;
            }
            else if (!string.Equals(top, first, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return top;
    }
}
