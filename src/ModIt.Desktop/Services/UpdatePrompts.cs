using ModIt.Core;

namespace ModIt.Desktop.Services;

/// <summary>
/// Asks the user whether to update when a followed modlist (imported from a shared one) or a mod in a modlist has a
/// newer version. Each new version is offered once per session: "Not now" isn't asked again until ModIt restarts.
/// </summary>
public static class UpdatePrompts
{
    /// <summary>The choice that hides an update notice for good (Settings on the modlist brings it back).</summary>
    public const string DontNotify = "Don't notify me again";

    private static readonly HashSet<string> Offered = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Whether this version was already offered this session (and marks it offered).</summary>
    public static bool FirstTime(string key)
    {
        lock (Offered)
        {
            return Offered.Add(key);
        }
    }

    /// <summary>Brings a modlist to the newer shared version, and says how it went. True when it ran (also when some mods couldn't be installed).</summary>
    public static async Task<bool> UpdateModlistAsync(AppServices services, ModlistUpdate update)
    {
        var outcome = await services.Jobs.Run($"Update {update.ProfileName}", (core, progress, ct) => core.UpdateFollowedModlist(update, progress, ct));
        if (!outcome.Succeeded || outcome.Value is not { } result)
        {
            return false;
        }

        var failed = result.Items.Where(i => i.Outcome != ImportOutcome.Installed).ToList();
        services.Notifications.Show(failed.Count == 0 ? NotificationLevel.Success : NotificationLevel.Warning,
            failed.Count == 0 ? $"\"{update.ProfileName}\" updated" : $"\"{update.ProfileName}\" partly updated",
            failed.Count == 0
                ? $"It now matches version {update.NewVersion}. Deploy to apply it."
                : $"{failed.Count} mod(s) couldn't be installed ({string.Join(", ", failed.Take(3).Select(f => f.Key))}), so the mods the old version had were kept. Try again later.");
        return true;
    }

    /// <summary>
    /// Looks for newer versions of followed modlists (one game's, or all) and asks about each new one. Quiet when the
    /// sites can't be reached. Returns how many were updated.
    /// </summary>
    public static async Task<int> OfferModlistUpdatesAsync(AppServices services, string? gameId = null, bool fresh = false)
    {
        if (!await Gate.WaitAsync(0))
        {
            return 0; // a check is already running
        }

        try
        {
            IReadOnlyList<ModlistUpdate> updates;
            try
            {
                updates = await Task.Run(() => services.Core.ModlistUpdates(gameId, fresh));
            }
            catch (Exception ex) when (ex is ModItException or IOException)
            {
                return 0;
            }

            var updated = 0;
            foreach (var update in updates.Where(u => !services.Core.AreModlistUpdatesDismissed(u.GameId, u.ProfileName) && FirstTime($"modlist|{u.GameId}|{u.ProfileName}|{u.NewVersion}")))
            {
                var changed = await Task.Run(() => services.Core.ModlistVersionOf(update.GameId, update.ProfileName) is { Changed: true });
                var choice = await services.Dialogs.ChooseAsync($"\"{update.Followed.Name}\" was updated",
                    $"Version {update.NewVersion} of the shared modlist \"{update.Followed.Name}\" is out (yours, \"{update.ProfileName}\", is version {update.Followed.Version}).\n\n" +
                    "Update it now? Its mods are installed, updated or taken out to match, in its order. Deploy afterwards to apply it to the game." +
                    (changed ? "\n\nYou changed mods in yours since. Updating makes it the same as the shared one, so mods you added are taken out of the modlist (they stay installed)." : ""),
                    ["Update now", "Not now", DontNotify]);
                if (choice == 2)
                {
                    await Task.Run(() => services.Core.DismissModlistUpdates(update.GameId, update.ProfileName, update.Followed.Name));
                }

                if (choice != 0)
                {
                    continue;
                }

                if (await UpdateModlistAsync(services, update))
                {
                    updated++;
                }
            }

            return updated;
        }
        finally
        {
            Gate.Release();
        }
    }
}
