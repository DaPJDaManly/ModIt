using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>A modlist's page, continued: which version of the shared modlist it is, and updating to a newer one.</summary>
public sealed partial class GameWorkspaceViewModel
{
    /// <summary>The shared version this modlist is; null when it was never shared or imported from a shared one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionText), nameof(VersionTip))]
    public partial ModlistVersion? Version { get; private set; }

    public string? VersionText => Version?.Text;

    public string? VersionTip => Version is not { } v ? null
        : v.Changed
            ? $"Mods were changed here since version {v.Shared.Version} of \"{v.Shared.Name}\", so this isn't the same as your friends' copies. Share it as a new version to give everyone the changes."
            : $"The same mods as version {v.Shared.Version} of the shared modlist \"{v.Shared.Name}\".";

    /// <summary>A newer version is shared (unless the user dismissed this modlist's updates).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModlistUpdate), nameof(ModlistUpdateText))]
    public partial ModlistUpdate? ModlistUpdate { get; private set; }

    public bool HasModlistUpdate => ModlistUpdate is not null;

    public string? ModlistUpdateText => ModlistUpdate is { } u ? $"Update to {u.NewVersion}" : null;

    /// <summary>When the page opens: asks about a newer shared version, as the game's page does (once per version per session).</summary>
    private async Task OfferModlistUpdatesAsync()
    {
        if (await UpdatePrompts.OfferModlistUpdatesAsync(Services, _gameId) > 0)
        {
            await RefreshProfileAsync();
        }
    }

    /// <summary>The button stays after "Not now", like a mod's update.</summary>
    private async Task FindModlistUpdateAsync()
    {
        var profile = SelectedProfile;
        ModlistUpdate? found = null;
        if (profile is not null && Version is not null)
        {
            try
            {
                found = await Task.Run(() => Services.Core.AreModlistUpdatesDismissed(_gameId, profile.Name)
                    ? null
                    : Services.Core.ModlistUpdates(_gameId).FirstOrDefault(u => u.ProfileName == profile.Name));
            }
            catch (Exception ex) when (ex is ModItException or IOException)
            {
                // it can't be looked up now
            }
        }

        if (ReferenceEquals(profile, SelectedProfile))
        {
            ModlistUpdate = found;
        }
    }

    [RelayCommand]
    private async Task UpdateModlist()
    {
        if (ModlistUpdate is not { } update)
        {
            return;
        }

        if (Version is { Changed: true } && !await Services.Dialogs.ConfirmAsync($"Update to version {update.NewVersion}?",
                $"You changed mods in \"{update.ProfileName}\" since version {update.Followed.Version}. Updating makes it the same as the shared one: mods you added are taken out of the modlist (they stay installed).",
                "Update modlist"))
        {
            return;
        }

        if (await UpdatePrompts.UpdateModlistAsync(Services, update))
        {
            await RefreshProfileAsync();
        }
    }
}
