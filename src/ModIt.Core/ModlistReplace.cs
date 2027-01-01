using ModIt.Installation;
using ModIt.Modlists;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>Importing over a modlist that's here already: it gets the imported mods, and keeps its folder (saves, screenshots, edited files).</summary>
public sealed partial class ModItApp
{
    /// <summary>
    /// Makes a modlist the same as an imported one, in place. For a setup of its own, it also gets the list's settings (not
    /// the memory, and not ones that can't change), is set up again and deployed, and gets the files shared with the list.
    /// Cancelled: it's as it was. When some mods can't be installed, the mods and settings it had are kept (see ModlistService.Update).
    /// </summary>
    public (ModlistImportResult Result, IReadOnlyList<string> Fitted) ReplaceWithImport(string gameId, string profileName, ImportPreview preview, string? file,
        IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var profile = ResolveProfile(gameId, profileName);
        var definition = GameDefinition.FromJson(ResolveGame(gameId).DefinitionJson);
        var (mods, states, order, settings, mark) = (Library.ListProfileMods(profile.Id), ExportPluginStates(profile), ExportPluginOrder(profile), definition.Settings, Library.LatestArchiveId());
        var changed = false;
        if (definition.Managed)
        {
            var type = Integrations.GameTypes.FirstOrDefault(t => t.GameType == definition.GameType);
            var wanted = new Dictionary<string, string>(settings, StringComparer.Ordinal);
            foreach (var (key, value) in ModlistService.SettingsIn(preview.List).Where(s => type?.Settings.FirstOrDefault(d => d.Key == s.Key) is { Kind: not "memory", Locked: false }))
            {
                changed |= wanted.GetValueOrDefault(key) != value;
                wanted[key] = value;
            }

            if (changed)
            {
                UpdateGameSettings(gameId, wanted);
            }
        }

        try
        {
            var result = Modlists.Update(preview with { TargetGameId = gameId, GameProblem = null }, profileName, progress, cancellationToken);
            if (!result.Complete)
            {
                PutSettingsBack();
                return (result, []);
            }

            var fitted = FitModVersions(gameId, profileName, progress, cancellationToken);
            if (definition.Managed)
            {
                try
                {
                    SetUpManagedGame(gameId, progress, cancellationToken);
                    Deploy(gameId, profileName, progress, cancellationToken);
                }
                catch (ModItException)
                {
                    // the mods are in; Set up now and Deploy on its page try again
                }

                if (file is not null)
                {
                    Modlists.ApplySharedFiles(gameId, file);
                }
            }

            return (result, fitted);
        }
        catch (Exception ex)
        {
            SetProfileMods(gameId, profile, mods);
            ImportPluginStates(profile, states);
            ImportPluginOrder(profile, order);
            PutSettingsBack();
            if (ex is OperationCanceledException)
            {
                ForgetUnusedArchivesAfter(mark);
            }

            throw;
        }

        void PutSettingsBack()
        {
            if (changed)
            {
                UpdateGameSettings(gameId, settings);
            }
        }
    }

    /// <summary>Gives a modlist another one's mods, order and load order, and deletes that other one (e.g. one just imported to replace it).</summary>
    public void ReplaceWithModlist(string gameId, string profileName, string with)
    {
        var (profile, other) = (ResolveProfile(gameId, profileName), ResolveProfile(gameId, with));
        SetProfileMods(gameId, profile, Library.ListProfileMods(other.Id));
        ImportPluginStates(profile, ExportPluginStates(other));
        ImportPluginOrder(profile, ExportPluginOrder(other));
        DeleteProfile(gameId, with);
    }

    private void SetProfileMods(string gameId, ProfileRow profile, IReadOnlyList<ProfileModRow> mods)
    {
        var keep = mods.Select(m => m.ModId).ToHashSet();
        foreach (var gone in Library.ListProfileMods(profile.Id).Where(m => !keep.Contains(m.ModId)))
        {
            Library.RemoveProfileMod(profile.Id, gone.ModId);
        }

        foreach (var m in mods)
        {
            Library.UpsertProfileMod(profile.Id, m.ModId, m.StagingId, m.Enabled);
        }

        Library.SetProfileModOrder(profile.Id, mods.OrderBy(m => m.Priority).Select(m => m.ModId).ToList());
        KeepModsFolderInStep(gameId, profile);
    }
}
