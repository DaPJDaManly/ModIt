using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Installation;

namespace ModIt.Desktop.ViewModels;

public abstract partial class PageViewModel(AppServices services) : ObservableObject
{
    protected AppServices Services { get; } = services;

    public abstract string Title { get; }

    /// <summary>Called whenever the page becomes visible.</summary>
    public virtual Task LoadAsync() => Task.CompletedTask;
}

// ====================================================================== Home

public sealed record GameSummary(string GameId, string Name, string Path, string DeployedProfile, int ModCount, int ProfileCount)
{
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
}

public sealed partial class HomeViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Home";

    public ObservableCollection<GameSummary> Games { get; } = [];

    [ObservableProperty]
    public partial int InterruptedCount { get; set; }

    [ObservableProperty]
    public partial bool HasGames { get; set; }

    public bool HasInterrupted => InterruptedCount > 0;

    partial void OnInterruptedCountChanged(int value) => OnPropertyChanged(nameof(HasInterrupted));

    public override async Task LoadAsync()
    {
        var (games, interrupted) = await Task.Run(() => (GameQueries.Summaries(Services.Core), Services.Core.FindInterrupted().Count));
        Games.Clear();
        foreach (var g in games)
        {
            Games.Add(g);
        }

        HasGames = Games.Count > 0;
        InterruptedCount = interrupted;
    }

    [RelayCommand]
    private void OpenGame(GameSummary game) => Services.Navigator.OpenGame(game.GameId);

    [RelayCommand]
    private void GoToGames() => Services.Navigator.GoToGames();
}

internal static class GameQueries
{
    public static List<GameSummary> Summaries(ModItApp core)
    {
        var result = new List<GameSummary>();
        foreach (var g in core.Library.ListGames())
        {
            foreach (var inst in core.Library.ListInstallations(g.Id))
            {
                var deployment = core.Library.FindDeployment(inst.Id);
                var deployed = deployment?.ProfileId is long pid ? core.Library.GetProfile(pid).Name : "Nothing deployed";
                result.Add(new GameSummary(g.GameId, g.DisplayName, inst.RootPath, deployed,
                    core.Library.ListMods(g.Id).Count, core.Library.ListProfiles(inst.Id).Count));
            }
        }

        return result;
    }
}

// ====================================================================== My Games

public sealed partial class GamesViewModel(AppServices services) : PageViewModel(services)
{
    public const string FolderGamePluginId = "user.folder";

    public override string Title => "My Games";

    public ObservableCollection<GameSummary> Games { get; } = [];

    [ObservableProperty]
    public partial bool HasGames { get; set; }

    public override async Task LoadAsync()
    {
        var games = await Task.Run(() => GameQueries.Summaries(Services.Core));
        Games.Clear();
        foreach (var g in games)
        {
            Games.Add(g);
        }

        HasGames = Games.Count > 0;
    }

    [RelayCommand]
    private void OpenGame(GameSummary game) => Services.Navigator.OpenGame(game.GameId);

    /// <summary>
    /// Adds a game. The kinds of game on offer come from game plugins; with none available, a built-in
    /// "custom folder" fallback (archive contents copied 1:1) keeps ModIt usable.
    /// </summary>
    [RelayCommand]
    private async Task AddGame()
    {
        var types = Services.Core.Integrations.GameTypes;
        GameTypeDescriptor? type = null;
        if (types.Count > 1)
        {
            var choice = await Services.Dialogs.ChooseAsync("Add a game", "What kind of game is it?",
                types.Select(t => t.Description is null ? t.DisplayName : $"{t.DisplayName} — {t.Description}").ToList());
            if (choice is null)
            {
                return;
            }

            type = types[choice.Value];
        }
        else if (types.Count == 1)
        {
            type = types[0];
        }

        // Store detection first (the core scans store libraries; plugins never scan disks).
        string? folder = null;
        if (type?.SteamAppId is { } appId && Services.Core.Stores.FindSteamApp(appId) is { } found &&
            await Services.Dialogs.ConfirmAsync($"Found {type.DisplayName}", $"{type.DisplayName} is installed through Steam at:\n{found}\n\nManage this installation?", "Use this folder"))
        {
            folder = found;
        }

        folder ??= await Services.Dialogs.PickFolderAsync(type is null ? "Choose the game's folder" : $"Choose the {type.DisplayName} folder");
        if (folder is null)
        {
            return;
        }

        var defaultName = type is { AddMode: "detect" } ? type.DisplayName : Path.GetFileName(folder.TrimEnd('\\', '/'));
        var name = await Services.Dialogs.PromptAsync("Name this game", "Display name", defaultName);
        if (name is null)
        {
            return;
        }

        IReadOnlyDictionary<string, string>? settings = null;
        if (type is { Settings.Count: > 0 })
        {
            settings = await AskSettingsAsync(Services, type, null);
            if (settings is null)
            {
                return;
            }
        }

        var outcome = await Services.Jobs.Run($"Add {name}", (core, _, _) =>
        {
            var id = UniqueGameId(core, name);
            if (type is not null)
            {
                core.AddGame(type, name, folder, id, settings);
            }
            else
            {
                core.RegisterGame(id, name, FolderGamePluginId, new GameDefinition
                {
                    Roots = new() { ["game"] = "" },
                    DefaultInstallPlan = InstallPlan.Everything("game"),
                });
                core.AddInstallation(id, folder);
            }

            return id;
        });

        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Game added", $"{name} is ready. Install mods from archives on your computer.");
            await LoadAsync();
        }
    }

    /// <summary>Asks for each setting the game's plugin declares (a choice, or text). Null when the user cancels.</summary>
    internal static async Task<IReadOnlyDictionary<string, string>?> AskSettingsAsync(AppServices services, GameTypeDescriptor type, IReadOnlyDictionary<string, string>? current)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in type.Settings)
        {
            var now = current?.GetValueOrDefault(s.Key) ?? s.Default;
            if (s.Options.Count > 0)
            {
                var labels = s.Options.Select(o => o == now ? $"{o} (current)" : o).ToList();
                var choice = await services.Dialogs.ChooseAsync(type.DisplayName, s.Description is null ? s.Label : $"{s.Label}: {s.Description}", labels);
                if (choice is null)
                {
                    return null;
                }

                result[s.Key] = s.Options[choice.Value];
            }
            else
            {
                var text = await services.Dialogs.PromptAsync(type.DisplayName, s.Description is null ? s.Label : $"{s.Label} ({s.Description})", now ?? "");
                if (text is null)
                {
                    return null;
                }

                result[s.Key] = text.Trim();
            }
        }

        return result;
    }

    internal static string UniqueGameId(ModItApp core, string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length == 0)
        {
            slug = "game";
        }

        slug = slug.Length > 40 ? slug[..40] : slug;
        var id = slug;
        for (var i = 2; core.Library.FindGame(id) is not null; i++)
        {
            id = $"{slug}-{i}";
        }

        return id;
    }
}

// ====================================================================== Downloads

public sealed partial class DownloadsViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Downloads";

    public ObservableCollection<GameSummary> Games { get; } = [];

    public JobsViewModel Jobs => Services.Jobs;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallFromFileCommand))]
    public partial GameSummary? TargetGame { get; set; }

    public override async Task LoadAsync()
    {
        var games = await Task.Run(() => GameQueries.Summaries(Services.Core));
        var previous = TargetGame?.GameId;
        Games.Clear();
        foreach (var g in games)
        {
            Games.Add(g);
        }

        TargetGame = Games.FirstOrDefault(g => g.GameId == previous) ?? Games.FirstOrDefault();
    }

    private bool CanInstall => TargetGame is not null;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallFromFile()
    {
        if (TargetGame is not { } game)
        {
            return;
        }

        var file = await Services.Dialogs.PickArchiveAsync($"Choose a mod archive for {game.Name}");
        if (file is not null)
        {
            await ModActions.InstallArchive(Services, game.GameId, file);
        }
    }
}

internal static class ModActions
{
    public static async Task<InstallResult?> InstallArchive(AppServices services, string gameId, string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var outcome = await services.Jobs.Run($"Install {name}", (core, _, ct) => core.InstallMod(gameId, file, cancellationToken: ct));
        if (!outcome.Succeeded || outcome.Value is null)
        {
            return null;
        }

        var r = outcome.Value;
        var unmapped = r.UnmappedFiles.Count > 0 ? $" {r.UnmappedFiles.Count} file(s) were skipped by the install plan." : "";
        var notes = r.Notes.Count > 0 ? " " + string.Join(" ", r.Notes) : "";
        services.Notifications.Show(NotificationLevel.Success, r.ReusedExistingStaging ? "Already installed" : "Mod installed",
            $"{r.Mod.Name} ({r.Staging.FileCount:N0} files).{unmapped}{notes}");
        return r;
    }
}

// ====================================================================== Settings

public sealed partial class SettingsViewModel : PageViewModel
{
    public SettingsViewModel(AppServices services) : base(services)
    {
        SelectedTheme = services.Theme.Current;
    }

    public override string Title => "Settings";

    public string DataDirectory => Services.Core.Paths.Home;

    public string Version => ModItApp.AppVersion;

    public IReadOnlyList<ThemeChoice> Themes { get; } = Enum.GetValues<ThemeChoice>();

    [ObservableProperty]
    public partial ThemeChoice SelectedTheme { get; set; }

    partial void OnSelectedThemeChanged(ThemeChoice value) => Services.Theme.Apply(value);

    /// <summary>Writes a redacted diagnostics zip where the user chooses. Nothing is uploaded.</summary>
    [RelayCommand]
    private async Task CreateDiagnostics()
    {
        var target = await Services.Dialogs.SaveFileAsync("Save diagnostics bundle", $"modit-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip", ".zip");
        if (target is null)
        {
            return;
        }

        var plugins = Services.Plugins;
        var outcome = await Services.Jobs.Run("Create diagnostics bundle", (core, _, _) =>
        {
            var extra = new List<(string, string)>();
            if (plugins is not null)
            {
                var list = plugins.List();
                extra.Add(("plugins.txt", string.Join("\n", list.Select(p =>
                    $"{p.Id} {p.Version} ({p.Kind}) enabled={p.Enabled} state={p.State} isolation={p.Isolation} trust={p.Trust}" +
                    $"{(p.Revoked is null ? "" : " REVOKED")} granted=[{string.Join(",", p.Permissions.Where(x => x.Granted).Select(x => x.Name))}]" +
                    $"{(p.LastError is null ? "" : " lastError=" + p.LastError)}{(p.Problems.Count == 0 ? "" : " problems=" + string.Join(" | ", p.Problems))}"))));
                extra.Add(("plugin-activity.txt", string.Join("\n", list.SelectMany(p => plugins.Audit.Recent(p.Id).Take(100))
                    .Select(a => $"{a.At:u} {a.PluginId} {a.Method} {a.Outcome} {a.Detail}"))));
            }

            return DiagnosticsBundle.Write(core, target, extra);
        });
        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Diagnostics bundle saved",
                $"Saved to {target}. Your user folder, account name, e-mail addresses and keys were removed. Nothing was sent; attach the file to a bug report if you choose.");
        }
    }

    [RelayCommand]
    private void OpenDataDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{DataDirectory}\"") { UseShellExecute = false });
        }
    }
}

// ====================================================================== Not-yet-implemented areas

/// <summary>Honest placeholder for navigation areas whose milestone hasn't arrived.</summary>
public sealed class PlaceholderViewModel(AppServices services, string title, string description, string milestone) : PageViewModel(services)
{
    public override string Title { get; } = title;

    public string Description { get; } = description;

    public string Milestone { get; } = milestone;
}
