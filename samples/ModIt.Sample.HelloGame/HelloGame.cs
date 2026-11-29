using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

return await PluginRuntime.RunAsync(new HelloGame());

/// <summary>
/// The smallest useful game plugin. It describes one game type and decides where an archive's files go.
/// It needs no permissions: it only looks at file names, which ModIt passes in the request.
/// </summary>
public sealed class HelloGame : GamePlugin
{
    public override Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new GameDescribeResult(
        [
            new GameTypeInfo
            {
                GameType = "hello",
                DisplayName = "Hello Game",
                Description = "A made-up game for the plugin SDK walkthrough.",
                Roots = new Dictionary<string, string> { ["game"] = "" },
                RequiredFiles = ["HelloGame.exe"],
            },
        ]));

    public override Task<PlanInstallResult> PlanInstallAsync(PlanInstallParams request, CancellationToken cancellationToken)
    {
        // .cfg files are configuration; everything else is mod content.
        var hasConfig = request.Files.Any(f => f.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase));
        var rules = new List<MappingRuleDto>();
        if (request.Files.Any(f => f.StartsWith("config/", StringComparison.OrdinalIgnoreCase)))
        {
            rules.Add(new MappingRuleDto("config", "game", "config"));
        }

        rules.Add(new MappingRuleDto("", "game", "mods"));
        return Task.FromResult(new PlanInstallResult
        {
            Rules = rules,
            Notes = hasConfig ? ["Includes configuration files."] : [],
        });
    }
}
