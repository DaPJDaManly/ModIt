using System.Text.Json;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

/// <summary>Adapts sandboxed game plugins to the core's <see cref="IGameIntegrations"/> seam.</summary>
public sealed class PluginGameIntegrations(PluginManager manager) : IGameIntegrations
{
    private volatile IReadOnlyList<GameTypeDescriptor> _gameTypes = [];

    public IReadOnlyList<GameTypeDescriptor> GameTypes => _gameTypes;

    /// <summary>Asks every enabled game plugin which game types it provides. Failing plugins are skipped (and shown as faulted).</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<GameTypeDescriptor>();
        foreach (var plugin in manager.List().Where(p => p.Kind == "game" && p.Enabled && p.Problems.Count == 0))
        {
            try
            {
                var node = await manager.RequestAsync(plugin.Id, Methods.GameDescribe, null, cancellationToken: cancellationToken).ConfigureAwait(false);
                var described = node.Deserialize<GameDescribeResult>(JsonRpcConnection.JsonOptions);
                foreach (var g in described?.Games ?? [])
                {
                    if (g.Roots.Count == 0)
                    {
                        continue;
                    }

                    result.Add(new GameTypeDescriptor(plugin.Id, g.GameType, g.DisplayName, g.Description, g.Roots, g.AddMode));
                }
            }
            catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException)
            {
                // Visible on the Plugins page through the plugin's state/last error.
            }
        }

        _gameTypes = result;
    }

    public bool IsAvailable(string pluginId) => manager.IsUsable(pluginId);

    public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, CancellationToken cancellationToken)
    {
        var handle = manager.Handles.Register(pluginId, extractedRoot);
        try
        {
            var request = new PlanInstallParams { GameType = gameType, Files = files, ArchiveHandle = handle, ArchiveFileName = archiveFileName };
            var node = manager.RequestAsync(pluginId, Methods.GamePlanInstall, request, TimeSpan.FromSeconds(60), cancellationToken)
                .GetAwaiter().GetResult(); // called on a background job thread, never the UI thread
            var result = node.Deserialize<PlanInstallResult>(JsonRpcConnection.JsonOptions)
                         ?? throw new ModItException($"The game plugin '{pluginId}' returned no install plan.");
            var plan = new InstallPlan
            {
                Rules = result.Rules.Select(r => new MappingRule(r.From, r.Root, r.To)).ToList(),
                StripSingleTopFolder = result.StripSingleTopFolder,
            };
            return new InstallPlanProposal(plan, result.ModName, result.Version, result.Notes);
        }
        catch (PluginUnavailableException ex)
        {
            throw new ModItException(ex.Message);
        }
        catch (RemoteRpcException ex)
        {
            throw new ModItException($"The game plugin '{pluginId}' could not plan this install: {ex.Message}");
        }
        finally
        {
            manager.Handles.Revoke(handle);
        }
    }
}
