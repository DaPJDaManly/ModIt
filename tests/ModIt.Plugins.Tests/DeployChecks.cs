using ModIt.Core;
using ModIt.Installation;

namespace ModIt.Plugins.Tests;

internal static class DeployChecks
{
    /// <summary>
    /// Deploys, and checks that nothing is left to deploy right after: a game plugin whose files come out differently each
    /// time, or anything else that never settles, would show "1 change to deploy" for ever.
    /// </summary>
    public static DeploymentReport DeployAndSettle(this ModItApp core, string gameId, string profile)
    {
        var report = core.Deploy(gameId, profile);
        var left = core.PreviewDeploy(gameId, profile).Plan.Ops;
        Assert.True(left.Count == 0, "Still to deploy right after deploying: " + string.Join(", ", left.Select(o => $"{o.Kind} {o.RootId}/{o.RelPath}")));
        return report;
    }
}
