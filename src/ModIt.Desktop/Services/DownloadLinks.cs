using ModIt.Core;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Services;

/// <summary>Which download-link schemes Windows opens with this ModIt, and changing that (only when the user asks).</summary>
public interface ILinkHandlers
{
    bool IsRegistered(string scheme);

    /// <summary>The program that opens the scheme now ("Vortex.exe"), when it isn't this ModIt; null when none does.</summary>
    string? OtherProgram(string scheme);

    void Register(string scheme, string description);

    void Unregister(string scheme);
}

/// <summary>The current user's Windows registration, for this ModIt.exe and data folder.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class WindowsLinkHandlers(string exePath, string? home) : ILinkHandlers
{
    private readonly ModIt.Platform.Windows.UrlSchemeRegistration _registry = new();

    public bool IsRegistered(string scheme) => _registry.IsRegistered(scheme, exePath, home);

    public string? OtherProgram(string scheme) =>
        IsRegistered(scheme) ? null : ModIt.Platform.Windows.UrlSchemeRegistration.ProgramIn(_registry.CurrentCommand(scheme)) ?? (_registry.CurrentCommand(scheme) is null ? null : "another program");

    public void Register(string scheme, string description) => _registry.Register(scheme, exePath, home, description);

    public void Unregister(string scheme) => _registry.Unregister(scheme, exePath, home);
}

/// <summary>
/// Opens a download link a site sent to ModIt: asks the source what it is, shows the user the mod and file and lets them
/// pick the modlist, and installs only when they confirm. Nothing happens without that confirmation.
/// </summary>
public sealed class DownloadLinkOpener(AppServices services)
{
    public async Task OpenAsync(string url)
    {
        if (services.Core.Sources is not { } sources)
        {
            return;
        }

        var read = await services.Jobs.Run("Open download link", (_, _, ct) => sources.OpenLink(url, ct));
        if (!read.Succeeded || read.Value is not { } link)
        {
            return;
        }

        // Every modlist of every installation of the link's game.
        var core = services.Core;
        var targets = new List<(string GameId, string GameName, string Modlist)>();
        foreach (var game in core.Library.ListGames().Where(g => core.GameKey(g.GameId) == link.GameKey))
        {
            var modlists = core.Library.ListProfiles(game.Id).Select(p => p.Name).ToList();
            foreach (var modlist in modlists.Count > 0 ? modlists : ["Default"])
            {
                targets.Add((game.GameId, game.DisplayName, modlist));
            }
        }

        var what = link.Label is { } label ? $"{link.Name} ({label})" : link.Name;
        if (targets.Count == 0)
        {
            await services.Dialogs.ShowInfoAsync("Add the game first",
                $"{link.SourceName} asked ModIt to install {what}, but that game isn't in My Games yet. Add it from Supported Games, then click the download button again.", "OK");
            return;
        }

        var choice = await services.Dialogs.ChooseAsync($"Install from {link.SourceName}?",
            $"{what}\n\nChoose the modlist to add it to. Nothing is downloaded until you continue.",
            targets.Select(t => targets.Count(o => o.GameId != t.GameId) > 0 ? $"{t.GameName} › {t.Modlist}" : t.Modlist).ToList());
        if (choice is not int index || index < 0 || index >= targets.Count)
        {
            return;
        }

        var target = targets[index];
        if (core.Library.ListProfiles(core.ResolveInstallation(target.GameId).Id).All(p => p.Name != target.Modlist))
        {
            var created = await services.Jobs.Run("Create modlist", (c, _, _) => c.CreateProfile(target.GameId, target.Modlist));
            if (!created.Succeeded)
            {
                return;
            }
        }

        var outcome = await services.Jobs.Run($"Install {link.Name}", (c, progress, ct) =>
            c.InstallWithRequirements(target.GameId, link.SourcePluginId, link.PackageId, link.Version, target.Modlist, progress, ct, linkContext: link.Context),
            source: link.SourceName);
        if (outcome.Succeeded)
        {
            services.Sounds.Play(UiSound.ModDownloaded);
            services.Notifications.Show(NotificationLevel.Success, $"Installed {link.Name}", $"Added to \"{target.Modlist}\" — deploy to apply.");
            if (outcome.Value.Requirements.NotInstalled is { Count: > 0 } missing)
            {
                services.Notifications.Show(NotificationLevel.Warning, $"{link.Name} needs {(missing.Count == 1 ? "another mod" : $"{missing.Count} more mods")}",
                    $"{string.Join(", ", missing.Take(5).Select(m => m.Need.Name))}{(missing.Count > 5 ? ", …" : "")}. The Overview has a link to each.");
            }

            services.Navigator.OpenGame(target.GameId, target.Modlist);
        }
    }
}
