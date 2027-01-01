using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Modlists;

namespace ModIt.Desktop.ViewModels;

/// <summary>A game's page, continued: importing a modlist that's here already asks whether to replace it, copy it or cancel.</summary>
public sealed partial class GameGroupViewModel
{
    /// <summary>
    /// The modlist here an import would be another copy of: the same shared modlist (also when renamed here), or one with its
    /// name. Go is false when the user cancels; Replace is null for a new modlist.
    /// </summary>
    private async Task<(bool Go, GameSummary? Replace)> AskAboutExistingAsync(Modlist list, string? file, FollowedModlist? follow)
    {
        var here = Instances.Where(i => !i.IsWorking && (i.ProfileName ?? i.ActiveProfile) is { Length: > 0 }).ToList();
        var found = here.FirstOrDefault(i => follow is not null && i.Version?.Shared is { } v && v.Source == follow.Source && v.PackageId == follow.PackageId)
                    ?? here.FirstOrDefault(i => string.Equals(i.Name, list.Name, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            return (true, null);
        }

        // Settings fixed when a modlist is made (e.g. its game version) can't be replaced.
        var made = ModlistService.SettingsIn(list);
        var mine = Services.Core.SettingsOf(found.GameId);
        var fixedOnes = IsSingleGame ? [] : Type?.Settings.Where(s => s.Locked && made.GetValueOrDefault(s.Key) is { } v && mine.GetValueOrDefault(s.Key) is { } m && v != m).ToList() ?? [];
        if (fixedOnes.Count > 0)
        {
            return (await Services.Dialogs.ConfirmAsync($"You already have \"{found.Name}\"",
                $"The one you're importing is for {string.Join(" and ", fixedOnes.Select(s => $"{s.Label.ToLowerInvariant()} {made[s.Key]}"))}, and yours is for {string.Join(" and ", fixedOnes.Select(s => mine[s.Key]))}, " +
                "so it can't take its place. It can be added next to it as a copy.", "Make a copy"), null);
        }

        var versions = follow is not null && found.Version is { } have ? $" Yours is version {have.Shared.Version}{(have.Changed ? " with changes of your own" : "")}; this is version {follow.Version}." : "";
        var files = !IsSingleGame && file is not null && ModlistFile.ReadFiles(file).Count > 0 ? " The settings files shared with the import replace yours." : "";
        return await AskToReplaceAsync(Services, found.Name, null, versions, files) switch
        {
            null => (false, null),
            true => (true, found),
            false => (true, null),
        };
    }

    /// <summary>Replace (true), a copy next to it (false), or cancel (null).</summary>
    internal static async Task<bool?> AskToReplaceAsync(AppServices services, string existing, string? copy, string versions = "", string files = "") =>
        await services.Dialogs.ChooseAsync("Replace your modlist?",
            $"You already have a modlist called \"{existing}\".{versions}\n\n" +
            $"Replacing makes its mods exactly the imported ones. Mods that aren't in the import are taken out of the modlist, but stay installed in ModIt. Its folder and saves stay.{files}\n\n" +
            "A copy is added next to it, and yours stays as it is.",
            [$"Replace \"{existing}\"", copy is null ? "Make a copy" : $"Make a copy called \"{copy}\""]) switch
        {
            0 => true,
            1 => false,
            _ => null,
        };

    private async Task ReplaceAsync(Modlist list, ImportPreview preview, GameSummary target, string? file, FollowedModlist? follow)
    {
        var profile = (target.ProfileName ?? target.ActiveProfile)!; // AskAboutExistingAsync only offers ones with mods lists
        var outcome = await Services.Jobs.Run($"Replace {target.Name}", (core, progress, ct) => core.ReplaceWithImport(target.GameId, profile, preview, file, progress, ct),
            started: job =>
            {
                if (Instances.IndexOf(target) is >= 0 and var at)
                {
                    Instances[at] = target with { Importing = job, StatusOverride = "Replacing…" };
                }
            });
        if (outcome.Succeeded && follow is not null && outcome.Value.Result.Complete)
        {
            Services.Core.Follow(target.GameId, profile, follow);
        }

        await LoadAsync();
        if (!outcome.Succeeded)
        {
            return;
        }

        if (outcome.Value.Result.Complete)
        {
            Services.Sounds.Play(UiSound.ModlistImported);
            Services.Notifications.Show(NotificationLevel.Success, $"\"{target.Name}\" replaced", $"It has the {outcome.Value.Result.Items.Count} imported mod(s) now.{(IsSingleGame ? " Deploy to apply it." : "")}");
        }
        else
        {
            ShowNotReplaced(Services, target.Name, outcome.Value.Result, "The mods it had were kept. Import it again to retry.");
        }
    }

    /// <summary>
    /// An import made next to a modlist takes its place, when all of its mods are in; else both stay. Returns the modlist to open.
    /// </summary>
    internal static async Task<string> FinishReplacingAsync(AppServices services, string gameId, string replace, string imported, ModlistImportResult result)
    {
        if (!result.Complete)
        {
            ShowNotReplaced(services, replace, result, $"What could be imported is in \"{imported}\", and yours is as it was.");
            return imported;
        }

        var outcome = await services.Jobs.Run($"Replace {replace}", (core, _, _) => core.ReplaceWithModlist(gameId, replace, imported));
        return outcome.Succeeded ? replace : imported;
    }

    private static void ShowNotReplaced(AppServices services, string name, ModlistImportResult result, string what)
    {
        var failed = result.Items.Where(i => i.Outcome != ImportOutcome.Installed).ToList();
        services.Notifications.Show(NotificationLevel.Warning, $"\"{name}\" wasn't fully replaced",
            $"{failed.Count} mod(s) couldn't be installed ({string.Join(", ", failed.Take(3).Select(f => f.Key))}). {what}");
    }
}
