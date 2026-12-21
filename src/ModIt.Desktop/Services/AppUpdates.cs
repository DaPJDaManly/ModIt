using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using ModIt.Core;
using ModIt.Setup;

namespace ModIt.Desktop.Services;

/// <summary>What the user chose about ModIt updates: check when ModIt starts (default), and a version they skipped.</summary>
public sealed record UpdatePreferences(bool CheckAtStart = true, string? Skipped = null);

/// <summary>
/// Updates of ModIt itself: when it starts (unless turned off in Settings → About), it looks for a newer release of
/// ModIt and asks whether to update. Updating runs ModIt Setup (kept with the installed app), which waits for ModIt to
/// close, downloads and checks the release, puts it in place and opens ModIt again; What's New then shows what changed.
/// A copy not installed by Setup (a portable zip or a build) is pointed to the download page instead.
/// </summary>
public static class AppUpdates
{
    public const string ReleasesPage = "https://github.com/" + Releases.Repository + "/releases/latest";

    private static string PreferencesFile(string home) => Path.Combine(home, "app-updates.json");

    public static UpdatePreferences Preferences(string home)
    {
        try
        {
            return File.Exists(PreferencesFile(home)) ? JsonSerializer.Deserialize<UpdatePreferences>(File.ReadAllText(PreferencesFile(home))) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new();
        }
    }

    public static void Save(string home, UpdatePreferences preferences)
    {
        var temp = PreferencesFile(home) + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(preferences));
        File.Move(temp, PreferencesFile(home), overwrite: true);
    }

    /// <summary>The newest release when it's newer than <paramref name="current"/> (tags look like "v0.9.0-alpha"), else null.</summary>
    public static ReleaseInfo? NewerThan(string releasesJson, string current) =>
        Releases.Newest(releasesJson) is { } release && LooseVersion.Newer(current, release.Tag.TrimStart('v', 'V')) is not null ? release : null;

    /// <summary>The folder ModIt Setup installs to, and its copy of Setup there, when this ModIt is that installed copy.</summary>
    public static string? InstalledSetup(string? processPath = null)
    {
        var exe = processPath ?? Environment.ProcessPath;
        var installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ModIt");
        var setup = Path.Combine(installDir, "ModIt Setup.exe");
        return exe is not null && string.Equals(Path.GetDirectoryName(Path.GetFullPath(exe)), installDir, StringComparison.OrdinalIgnoreCase) && File.Exists(setup)
            ? setup
            : null;
    }

    private static async Task<ReleaseInfo?> FindNewerAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ModIt", ModItApp.AppVersion));
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return NewerThan(await http.GetStringAsync(Releases.ListUrl, cancellationToken), ModItApp.AppVersion);
    }

    /// <summary>
    /// Looks for a newer ModIt and asks whether to update. At start (askedByUser false) it says nothing when there's no
    /// update, the check is off, it can't connect, or the user skipped that version; from Settings it always answers.
    /// </summary>
    public static async Task OfferAsync(AppServices services, bool askedByUser)
    {
        var home = services.Core.Paths.Home;
        var preferences = Preferences(home);
        if (!askedByUser && !preferences.CheckAtStart)
        {
            return;
        }

        ReleaseInfo? release;
        try
        {
            release = await FindNewerAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (askedByUser)
            {
                services.Notifications.Show(NotificationLevel.Warning, "Couldn't check for updates", "ModIt couldn't reach its download page. Check your internet connection and try again.");
            }

            return;
        }

        if (release is null)
        {
            if (askedByUser)
            {
                services.Notifications.Show(NotificationLevel.Success, "ModIt is up to date", $"You have the newest version, {ModItApp.AppVersion}.");
            }

            return;
        }

        var version = release.Tag.TrimStart('v', 'V');
        if (!askedByUser && preferences.Skipped == release.Tag)
        {
            return;
        }

        var setup = InstalledSetup();
        var choice = await services.Dialogs.ChooseAsync($"ModIt {version} is available",
            $"You have ModIt {ModItApp.AppVersion}. " + (setup is not null
                ? "Update now? ModIt closes, ModIt Setup downloads and checks the new version, and ModIt opens again with a summary of what's new. Your modlists, library and settings stay."
                : "This copy wasn't installed with ModIt Setup, so it can't update itself: get the new version from the download page."),
            [setup is not null ? "Update now" : "Open the download page", "Not now", "Skip this version"]);
        switch (choice)
        {
            case 0 when setup is not null:
                var start = new ProcessStartInfo(setup) { UseShellExecute = false };
                start.ArgumentList.Add("--wait-for");
                start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Process.Start(start);
                (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
                break;
            case 0:
                services.Dialogs.OpenWebPage(ReleasesPage);
                break;
            case 2:
                Save(home, preferences with { Skipped = release.Tag });
                break;
        }
    }
}
