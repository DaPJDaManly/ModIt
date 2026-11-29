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
                var described = ProtocolJson.Read<GameDescribeResult>(node);
                foreach (var g in described?.Games ?? [])
                {
                    if (g.Roots.Count == 0)
                    {
                        continue;
                    }

                    // Only store launchers are accepted as launch URIs.
                    var launch = g.LaunchUri is not null && g.LaunchUri.StartsWith("steam://rungameid/", StringComparison.Ordinal) &&
                                 g.LaunchUri["steam://rungameid/".Length..].All(char.IsAsciiDigit) ? g.LaunchUri : null;
                    result.Add(new GameTypeDescriptor(plugin.Id, g.GameType, g.DisplayName, g.Description, g.Roots, g.AddMode)
                    {
                        SteamAppId = g.SteamAppId is not null && g.SteamAppId.All(char.IsAsciiDigit) ? g.SteamAppId : null,
                        RequiredFiles = g.RequiredFiles.Where(f => !f.Contains("..", StringComparison.Ordinal) && !Path.IsPathRooted(f)).ToList(),
                        LaunchUri = launch,
                        GeneratesFiles = g.GeneratesFiles,
                        Settings = g.Settings.Where(s => System.Text.RegularExpressions.Regex.IsMatch(s.Key, "^[A-Za-z][A-Za-z0-9_]{0,31}$")).Take(16)
                            .Select(s => new GameSetting(s.Key, Clip(s.Label, 60), s.Options.Take(200).Select(o => Clip(o, 60)).ToList(), s.Default is null ? null : Clip(s.Default, 60), s.Description is null ? null : Clip(s.Description, 300)))
                            .ToList(),
                        Views = SafeViews(g.Views),
                        ManagedFolder = g.Managed?.Folder is { } folder && System.Text.RegularExpressions.Regex.IsMatch(folder, "^[A-Za-z0-9](?:[A-Za-z0-9 _-]{0,38}[A-Za-z0-9_-])?$") ? folder : null,
                        InstanceTerm = g.Managed?.InstanceTerm is { Length: > 0 and <= 20 } term ? term : "Installation",
                    });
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

    public GameSetupOutcome Setup(string pluginId, string gameType, IReadOnlyDictionary<string, string> settings, string instanceName, string instanceId,
        string installRoot, string instanceRoot, IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new JobProgress("setup", 0, 0, "Asking the game's plugin what to set up…"));
        GameSetupResult plan;
        try
        {
            var node = manager.RequestAsync(pluginId, Methods.GameSetup, new GameSetupParams
            {
                GameType = gameType,
                Settings = settings,
                InstanceName = instanceName,
                InstanceId = instanceId,
            }, TimeSpan.FromMinutes(3), cancellationToken).GetAwaiter().GetResult();
            plan = ProtocolJson.Read<GameSetupResult>(node);
        }
        catch (PluginUnavailableException ex)
        {
            throw new ModItException(ex.Message);
        }
        catch (RemoteRpcException ex)
        {
            throw new ModItException(ex.Message);
        }
        catch (JsonException ex)
        {
            throw new ModItException($"The game's plugin sent an invalid setup: {ex.Message}");
        }

        return new GameSetupRunner(manager, pluginId, installRoot, instanceRoot, progress).Run(plan, cancellationToken);
    }

    public GeneratedFiles? GenerateFiles(string pluginId, string gameType, GenerationContext context, CancellationToken cancellationToken)
    {
        var granted = manager.Get(pluginId)?.Permissions.Where(p => p.Granted).Select(p => p.Name).ToHashSet() ?? [];
        if (!granted.Contains(Permissions.GameDeploy) || !granted.Contains(Permissions.GameRead))
        {
            return new GeneratedFiles([], [new GameDiagnostic("warning", "MIT-PERMISSION",
                "The game plugin isn't allowed to read the game folder or write generated files, so files it would normally create (such as a load order) were skipped.")], []);
        }

        var handles = new List<string>();
        try
        {
            var roots = new List<RootViewDto>();
            foreach (var (rootId, path) in context.Roots)
            {
                var overlay = context.Files.Where(f => f.RootId == rootId)
                    .GroupBy(f => f.RelPath.Replace('\\', '/').ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.Last().StagedPath);
                var hidden = context.Removed.Where(r => r.RootId == rootId).Select(r => r.PathKey).ToHashSet();
                var handle = manager.Handles.RegisterView(pluginId, new MergedView(path, overlay, hidden));
                handles.Add(handle);
                roots.Add(new RootViewDto(rootId, handle));
            }

            var request = new GenerateFilesParams
            {
                GameType = gameType,
                ProfileName = context.ProfileName,
                Roots = roots,
                Mods = context.Mods.Select(m => new DeployedModDto(m.Name, m.Priority)).ToList(),
                Files = context.Files.Select(f => new DeployedFileDto(f.RootId, f.RelPath, f.ModName)).ToList(),
            };
            var node = manager.RequestAsync(pluginId, Methods.GameGenerateFiles, request, TimeSpan.FromSeconds(60), cancellationToken).GetAwaiter().GetResult();
            var result = ProtocolJson.Read<GenerateFilesResult>(node);
            return new GeneratedFiles(
                result.Files.Select(f => new GeneratedFile(f.RootId, f.RelPath, f.Content)).ToList(),
                result.Diagnostics.Take(200).Select(d => new GameDiagnostic(d.Severity, d.Code, d.Message.Length > 500 ? d.Message[..500] : d.Message)).ToList(),
                result.Order.Take(10_000).ToList());
        }
        catch (PluginUnavailableException ex)
        {
            throw new ModItException(ex.Message);
        }
        catch (RemoteRpcException ex)
        {
            throw new ModItException($"The game plugin '{pluginId}' couldn't prepare the deployment: {ex.Message}");
        }
        catch (JsonException ex)
        {
            throw new ModItException($"The game plugin '{pluginId}' sent an invalid response: {ex.Message}");
        }
        finally
        {
            foreach (var h in handles)
            {
                manager.Handles.Revoke(h);
            }
        }
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>
    /// Keeps only views ModIt knows how to draw, with short labels and plain relative folder filters. A plugin describes its
    /// workspace; it never supplies UI code.
    /// </summary>
    private static List<GameView> SafeViews(IReadOnlyList<GameViewDto> views)
    {
        var result = new List<GameView>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in views.Take(10))
        {
            if (!GameView.Kinds.Contains(v.Kind) || !System.Text.RegularExpressions.Regex.IsMatch(v.Id, "^[a-z][a-z0-9-]{0,31}$") || !ids.Add(v.Id) || v.Label.Trim().Length == 0)
            {
                continue;
            }

            string? prefix = null;
            if (v.Kind == "mods" && v.PathPrefix is { Length: > 0 } p)
            {
                var rel = p.Replace('\\', '/').Trim('/');
                if (rel.Length == 0 || rel.Length > 100 || rel.Split('/').Any(s => s is "" or "." or "..") || rel.Contains(':', StringComparison.Ordinal))
                {
                    continue;
                }

                prefix = rel + "/";
            }

            result.Add(new GameView(v.Id, Clip(v.Label.Trim(), 32), v.Kind, prefix, v.Description is null ? null : Clip(v.Description, 200),
                v.Kind == "browse" && v.Content is { } content && System.Text.RegularExpressions.Regex.IsMatch(content, "^[a-z][a-z0-9-]{0,23}$") ? content : null));
        }

        return result;
    }

    public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
        IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken)
    {
        var handle = manager.Handles.Register(pluginId, extractedRoot);
        try
        {
            var request = new PlanInstallParams { GameType = gameType, Files = files, ArchiveHandle = handle, ArchiveFileName = archiveFileName, PackageHint = packageHint, Settings = settings };
            var node = manager.RequestAsync(pluginId, Methods.GamePlanInstall, request, TimeSpan.FromSeconds(60), cancellationToken)
                .GetAwaiter().GetResult(); // called on a background job thread, never the UI thread
            var result = ProtocolJson.Read<PlanInstallResult>(node)
                         ?? throw new ModItException($"The game plugin '{pluginId}' returned no install plan.");
            var plan = new InstallPlan
            {
                Rules = result.Rules.Select(r => new MappingRule(r.From, r.Root, r.To)).ToList(),
                StripSingleTopFolder = result.StripSingleTopFolder,
                KeepArchive = result.KeepArchive is { } keep ? new WholeArchiveTarget(keep.Root, keep.Path) : null,
            };
            var listed = files.Select(f => f.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new InstallPlanProposal(plan, result.ModName, result.Version, result.Notes)
            {
                // Only files that really are in the archive; never paths the plugin made up.
                Split = result.Split.Select(s => s.Replace('\\', '/')).Where(listed.Contains).Distinct(StringComparer.OrdinalIgnoreCase).Take(2000).ToList(),
            };
        }
        catch (PluginUnavailableException ex)
        {
            throw new ModItException(ex.Message);
        }
        catch (RemoteRpcException ex)
        {
            throw new ModItException($"The game plugin '{pluginId}' could not plan this install: {ex.Message}");
        }
        catch (JsonException ex)
        {
            throw new ModItException($"The game plugin '{pluginId}' sent an invalid install plan: {ex.Message}");
        }
        finally
        {
            manager.Handles.Revoke(handle);
        }
    }
}
