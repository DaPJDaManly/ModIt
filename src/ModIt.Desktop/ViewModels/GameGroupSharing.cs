using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Modlists;

namespace ModIt.Desktop.ViewModels;

/// <summary>A modlist someone shared to one of the group's repositories, listed on a game's page.</summary>
public sealed record SharedModlistRow(string SourcePluginId, string PackageId, string Name, string Owner, string Version, string? Summary, string Repository)
{
    public string Details => string.Join(" · ", new[] { Owner.Length > 0 ? $"by {Owner}" : null, $"version {Version}", Repository }.Where(s => s is not null));
}

/// <summary>Where modlists are shared: the mod source that accepts uploads, with the user's repositories.</summary>
public sealed record ModlistUploader(string PluginId, string TokenKey, IReadOnlyList<string> Repositories)
{
    public static ModlistUploader? Find(AppServices services)
    {
        if (services.Plugins is not { } manager || services.ModSources is not { } sources)
        {
            return null;
        }

        foreach (var source in sources.All.Where(s => s.CanPublish).Select(s => s.PluginId).Distinct())
        {
            var info = manager.Get(source);
            if (info?.Settings.FirstOrDefault(s => s.List && !s.Secret) is not null && info.Settings.FirstOrDefault(s => s.Secret) is { } token)
            {
                var text = string.Join('\n', info.Settings.Where(s => !s.Secret && s.Value is not null).Select(s => s.Value));
                var repos = text.Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries).Select(UploadViewModel.NormalizeRepository)
                    .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return new ModlistUploader(source, token.Key, repos);
            }
        }

        return null;
    }

    /// <summary>A token that can upload to <paramref name="repository"/> is saved (its own, or the general one).</summary>
    public bool CanUploadTo(AppServices services, string repository) =>
        services.Plugins is { } p && (p.HasSecret(PluginId, TokenKey) || p.HasSecret(PluginId, $"{TokenKey}:{repository.ToLowerInvariant()}"));
}

/// <summary>A game's page, continued: importing modlists into it, sharing them, and the modlists shared by the group.</summary>
public sealed partial class GameGroupViewModel
{
    /// <summary>The kind of upload a shared modlist is (see the upload source's file types).</summary>
    public const string ModlistFileType = "modlist";

    /// <summary>The key mod sites and repositories know this game by ("plugin:gameType").</summary>
    private string? GameKey => SingleGameId is { } id
        ? Services.Core.Library.FindGame(id) is not null ? Services.Core.GameKey(id) : null
        : Type?.Key;

    // ------------------------------------------------------------------ share

    /// <summary>Share mode: the Share Modlist button is highlighted and each modlist offers to be shared.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShareHint))]
    public partial bool IsSharing { get; set; }

    public string? ShareHint => IsSharing ? "Choose the modlist to share." : null;

    [RelayCommand]
    private void ToggleSharing() => IsSharing = !IsSharing;

    /// <summary>
    /// Uploads one modlist (as a .mwlist: which mods, versions and where to get them; no mod files) to one of the group's
    /// repositories, after asking where and under what name. Share mode ends either way.
    /// </summary>
    [RelayCommand]
    private async Task ShareModlist(GameSummary modlist)
    {
        try
        {
            await ShareAsync(modlist);
        }
        finally
        {
            IsSharing = false;
        }
    }

    private async Task ShareAsync(GameSummary modlist)
    {
        var profile = modlist.ProfileName ?? modlist.ActiveProfile;
        if (profile is null || GameKey is not { } gameKey)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Nothing to share", $"\"{modlist.Name}\" has no mods list yet.");
            return;
        }

        if (ModlistUploader.Find(Services) is not { Repositories.Count: > 0 } uploader)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Add a repository first",
                "Modlists are shared through a GitHub repository. Add one (and a token) on the Upload Files page.");
            return;
        }

        // Every mod must be downloadable by friends: from the group's repositories or the game's mod sites.
        var gameIdToCheck = modlist.GameId;
        var check = await Services.Jobs.Run("Check the mods can be downloaded", (core, _, _) => core.Modlists.NotDownloadable(gameIdToCheck, profile));
        if (!check.Succeeded || check.Value is not { } stuck)
        {
            return;
        }

        if (stuck.Count > 0)
        {
            var names = string.Join("\n", stuck.Take(25).Select(n => "• " + n)) + (stuck.Count > 25 ? $"\n…and {stuck.Count - 25} more" : "");
            if (await Services.Dialogs.ConfirmAsync(stuck.Count == 1 ? "1 mod can't be downloaded by friends" : $"{stuck.Count} mods can't be downloaded by friends",
                    $"These were added from files on your PC, so nobody else can get them from your repositories or the game's mod sites:\n\n{names}\n\n" +
                    "Upload them on the Upload Files page (with \"Also add it\" to this modlist) and take out the copies from files, or remove them, then share again.",
                    "Copy list"))
            {
                await Services.Dialogs.CopyTextAsync(string.Join(Environment.NewLine, stuck));
            }

            return;
        }

        // Shared before (to a repository still added here): this updates that one, in the same place.
        var previous = Services.Core.SharedAs(modlist.GameId, profile) is { } p && p.Source == uploader.PluginId
                       && uploader.Repositories.Contains(p.Target, StringComparer.OrdinalIgnoreCase) ? p : null;
        var verb = previous is null ? "Share" : "Update";
        var fields = new List<SettingFieldViewModel>
        {
            new(new GameSetting("repository", "Repository", previous is null ? uploader.Repositories : [previous.Target], previous?.Target ?? uploader.Repositories[0],
                previous is null ? "Friends who added this repository in ModIt will see it." : "Where it was shared; the update replaces it there."), null, lockedNow: false),
            new(new GameSetting("name", "Name", [], previous?.Name ?? modlist.Name, "What friends see it as."), null, lockedNow: false),
            new(new GameSetting("version", "Version", [], DateTime.Now.ToString("yyyy.M.d-HHmm", System.Globalization.CultureInfo.InvariantCulture),
                previous is null ? "Share it again later to update it." : $"The shared version now is {previous.Version}."), null, lockedNow: false),
            new(new GameSetting("notes", "What's new", [], "", "Optional, shown on GitHub."), null, lockedNow: false),
        };
        if (!await Services.Dialogs.EditSettingsAsync($"{verb} \"{modlist.Name}\"",
                "Uploads the list of mods, their versions and where to get them (no mod files). Friends import it from Shared modlists on this game's page.", fields))
        {
            return;
        }

        if (previous is not null && !await Services.Dialogs.ConfirmAsync($"Update \"{previous.Name}\"? This can't be undone",
                $"The shared version {previous.Version} on {previous.Target} is deleted and replaced by this one. It can't be brought back, and what you upload now is final " +
                "for this version: to change anything later, update the modlist again. Friends who already imported it keep their copy.",
                "Update modlist", destructive: true))
        {
            return;
        }

        string Field(string key) => fields.Single(f => f.Key == key).Value.Trim();
        var (repo, name, version, notes) = (Field("repository"), Field("name"), Field("version"), Field("notes"));
        if (name.Length == 0 || version.Length == 0)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Name and version needed", "Give the modlist a name and a version.");
            return;
        }

        if (!uploader.CanUploadTo(Services, repo))
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Add a token first", "Sharing needs a GitHub token that can upload to " + repo + ". Save one on the Upload Files page.");
            return;
        }

        var gameId = modlist.GameId;
        var outcome = await Services.Jobs.Run($"Share {name}", (core, progress, ct) =>
        {
            var dir = Path.Combine(core.Paths.TempDir, "share-" + ModIt.Storage.Ids.New());
            Directory.CreateDirectory(dir);
            try
            {
                var file = Path.Combine(dir, string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ModlistFile.Extension);
                var list = core.Modlists.Export(gameId, profile, file, name);
                var posted = core.Sources.Publish(uploader.PluginId, gameKey,
                    new ModToPublish(file, name, version, notes.Length == 0 ? null : notes) { Target = repo, FileType = ModlistFileType, Replaces = previous?.PackageId }, progress, ct);
                core.RecordShared(gameId, profile, new SharedModlist(uploader.PluginId, repo, posted.PackageId, name, posted.Version));
                return (list.Mods.Count, posted.Url);
            }
            finally
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        });
        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, previous is null ? $"\"{name}\" shared" : $"\"{name}\" updated",
                $"{outcome.Value.Count} mod(s), on {repo}" + (previous is null ? "" : $", replacing version {previous.Version}") + ". Friends see it under Shared modlists on this game's page.");
            await LoadAsync(); // it now offers Update Modlist
            if (IsShowingShared)
            {
                await LoadSharedAsync();
            }
        }
    }

    // ------------------------------------------------------------------ shared by the group

    [ObservableProperty]
    public partial bool IsShowingShared { get; set; }

    public ObservableCollection<SharedModlistRow> SharedModlists { get; } = [];

    [ObservableProperty]
    public partial string? SharedStatus { get; set; }

    [RelayCommand]
    private async Task ToggleShared()
    {
        IsShowingShared = !IsShowingShared;
        if (IsShowingShared)
        {
            await LoadSharedAsync();
        }
    }

    /// <summary>Lists the modlists shared for this game in the repositories added in ModIt.</summary>
    public async Task LoadSharedAsync()
    {
        SharedModlists.Clear();
        if (ModlistUploader.Find(Services) is not { } uploader || uploader.Repositories.Count == 0 || GameKey is not { } gameKey)
        {
            SharedStatus = "Add your group's GitHub repository on the Upload Files page to see the modlists shared there.";
            return;
        }

        SharedStatus = "Looking in your repositories…";
        var outcome = await Services.Jobs.Run("Find shared modlists", (core, _, ct) =>
            core.Sources.Search(uploader.PluginId, gameKey, "", 200, ct, new Dictionary<string, string> { ["contentType"] = ModlistFileType }));
        foreach (var p in outcome.Value ?? [])
        {
            SharedModlists.Add(new SharedModlistRow(uploader.PluginId, p.PackageId, p.Name, p.Owner, p.LatestVersion, p.Summary, p.Categories.FirstOrDefault() ?? ""));
        }

        SharedStatus = !outcome.Succeeded ? "Couldn't read the repositories right now." : SharedModlists.Count == 0
            ? "No modlists for this game have been shared in your repositories yet. Use Share Modlist to add one."
            : null;
    }

    /// <summary>Downloads a shared modlist and imports it as a new modlist of this game.</summary>
    [RelayCommand]
    private async Task ImportShared(SharedModlistRow row)
    {
        if (GameKey is not { } gameKey)
        {
            return;
        }

        var read = await Services.Jobs.Run($"Get {row.Name}", (core, progress, ct) =>
        {
            var dir = Path.Combine(core.Paths.TempDir, "shared-" + ModIt.Storage.Ids.New());
            Directory.CreateDirectory(dir);
            try
            {
                var release = core.Sources.Resolve(row.SourcePluginId, gameKey, row.PackageId, row.Version, ct);
                return ModlistFile.Read(core.Sources.Download(row.SourcePluginId, gameKey, release, dir, progress, ct));
            }
            finally
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        });
        if (read.Succeeded && read.Value is { } list)
        {
            await ImportListAsync(list);
        }
    }

    // ------------------------------------------------------------------ import a modlist file

    [RelayCommand]
    private async Task ImportModlistFile()
    {
        var path = await Services.Dialogs.PickFileAsync("Open a modlist", "Modlists", ["*.mwlist", "*.json", "*.zip"]);
        if (path is null)
        {
            return;
        }

        var read = await Services.Jobs.Run("Read modlist", (_, _, _) => ModlistFile.Read(path));
        if (read.Succeeded && read.Value is { } list)
        {
            await ImportListAsync(list);
        }
    }

    /// <summary>
    /// Makes a modlist document a new modlist of this game: for a game whose modlists are separate setups, a new one with
    /// the settings it was made with (shown to confirm); for a game with one folder, a new profile. Mods already in the
    /// library are reused, the rest downloaded; ones the sharer added from files are reported to install by hand.
    /// </summary>
    private async Task ImportListAsync(Modlist list)
    {
        if (GameKey is not { } gameKey || list.Game.Id != gameKey)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "That modlist is for another game",
                $"\"{list.Name}\" is for {list.Game.DisplayName ?? list.Game.Id}. Open that game's page to import it.");
            return;
        }

        var preview = await Services.Jobs.Run("Check modlist", (core, _, _) => core.Modlists.Preview(list));
        if (!preview.Succeeded || preview.Value is not { } p)
        {
            return;
        }

        var have = p.Items.Count(i => i.Availability == ImportAvailability.InLibrary);
        var download = p.Items.Count(i => i.Availability == ImportAvailability.Download);
        var byHand = p.Items.Where(i => i.Availability == ImportAvailability.NeedsFile).Select(i => i.Mod.Name).ToList();
        var summary = $"{list.Mods.Count} mod(s): {have} already installed, {download} to download." +
                      (byHand.Count == 0 ? "" : $"\n\n{byHand.Count} were added from files on the sharer's PC, so they can't be downloaded; install them from a file afterwards: {string.Join(", ", byHand.Take(10))}{(byHand.Count > 10 ? ", …" : "")}.");

        if (SingleGameId is { } gameId)
        {
            var existing = Services.Core.Library.ListProfiles(Services.Core.ResolveInstallation(gameId).Id).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = list.Name;
            for (var i = 2; existing.Contains(name); i++)
            {
                name = $"{list.Name} {i}";
            }

            if (!await Services.Dialogs.ConfirmAsync($"Import \"{name}\"?", summary + "\n\nIt becomes a new modlist; deploy it to use it.", "Import"))
            {
                return;
            }

            var target = p with { TargetGameId = gameId, GameProblem = null };
            var outcome = await Services.Jobs.Run($"Import {name}", (core, progress, ct) => core.Modlists.Import(target, name, null, progress, ct));
            if (outcome.Value is { } result)
            {
                Report(result);
                Services.Navigator.OpenGame(gameId, name);
            }

            return;
        }

        if (Type is not { } type)
        {
            return;
        }

        // A separate setup: made with the settings the modlist was made with (confirmed, or chosen when it didn't say).
        var settings = await GamesViewModel.AskSettingsAsync(Services, type, ModlistService.SettingsIn(list));
        if (settings is null)
        {
            return;
        }

        var listName = await Services.Dialogs.PromptAsync($"Name the new {type.InstanceTerm.ToLowerInvariant()}", "Name", list.Name);
        if (string.IsNullOrWhiteSpace(listName) || !await Services.Dialogs.ConfirmAsync($"Import \"{listName}\"?",
                summary + $"\n\nModIt creates it, sets it up, installs the mods and deploys them.", "Import"))
        {
            return;
        }

        string? newId = null;
        var made = await Services.Jobs.Run($"Import {listName}", (core, progress, ct) =>
        {
            newId = GamesViewModel.UniqueGameId(core, listName);
            core.CreateManagedGame(type, listName.Trim(), newId, settings);
            var result = core.Modlists.Import(p with { TargetGameId = newId, GameProblem = null }, "Main", null, progress, ct);
            try
            {
                core.SetUpManagedGame(newId, progress, ct);
                core.Deploy(newId, "Main");
            }
            catch (ModItException)
            {
                // the modlist is there; Set up now on its page tries again
            }

            return result;
        });
        if (made.Value is { } done)
        {
            Report(done);
        }

        if (newId is not null && Services.Core.Library.FindGame(newId) is not null)
        {
            Services.Navigator.OpenGame(newId);
        }
    }

    private void Report(ModlistImportResult result)
    {
        var failed = result.Items.Count(i => i.Outcome != ImportOutcome.Installed);
        Services.Notifications.Show(failed == 0 ? NotificationLevel.Success : NotificationLevel.Warning,
            failed == 0 ? "Modlist imported" : "Modlist partly imported",
            $"{result.Items.Count - failed} of {result.Items.Count} mod(s) installed." +
            (failed == 0 ? "" : " " + string.Join("; ", result.Items.Where(i => i.Outcome != ImportOutcome.Installed).Take(4).Select(i => $"{i.Key}: {i.Detail}"))));
    }
}
