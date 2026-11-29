using ModIt.Installation;

namespace ModIt.Core;

/// <summary>A kind of game that an installed game integration (plugin) can manage.</summary>
public sealed record GameTypeDescriptor(
    string PluginId,
    string GameType,
    string DisplayName,
    string? Description,
    IReadOnlyDictionary<string, string> Roots,
    string AddMode);

/// <summary>A game integration's decision about how an archive is installed.</summary>
public sealed record InstallPlanProposal(InstallPlan Plan, string? ModName, string? Version, IReadOnlyList<string> Notes);

/// <summary>
/// Game-specific knowledge supplied from outside the core (in practice: sandboxed game plugins via the plugin host).
/// The core never talks to plugins directly; it only uses this interface, so it stays testable without them.
/// </summary>
public interface IGameIntegrations
{
    IReadOnlyList<GameTypeDescriptor> GameTypes { get; }

    bool IsAvailable(string pluginId);

    /// <summary>
    /// Asks the integration how to install an extracted archive. <paramref name="extractedRoot"/> may be read
    /// (through the integration's own brokered access) only for the duration of the call.
    /// </summary>
    InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, CancellationToken cancellationToken);
}

public sealed class NoGameIntegrations : IGameIntegrations
{
    public static NoGameIntegrations Instance { get; } = new();

    public IReadOnlyList<GameTypeDescriptor> GameTypes => [];

    public bool IsAvailable(string pluginId) => false;

    public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, CancellationToken cancellationToken) =>
        throw new ModItException($"The game integration '{pluginId}' is not available.");
}
