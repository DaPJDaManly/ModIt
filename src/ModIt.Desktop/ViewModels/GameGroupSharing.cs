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
    /// <summary>The version of it a modlist here has, if any.</summary>
    public string? Yours { get; init; }

    public string Details => string.Join(" · ", new[]
    {
        Owner.Length > 0 ? $"by {Owner}" : null, $"version {Version}", Yours is null ? null : Yours == Version ? "you have this version" : $"you have version {Yours}", Repository,
    }.Where(s => s is not null));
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
        if (modlist.IsImporting)
        {
            return; // still being imported
        }

        // Share Modlist / Update Modlist on the modlist itself (not the button at the top that turns share mode on).
        Services.Sounds.Play(UiSound.ModlistAction);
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
                "Modlists are shared through a GitHub repository. Add one (and a token) on the Repositories page.");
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

        // What's shared now, straight from the repositories: a friend may have updated this modlist since.
        var context = new Dictionary<string, string> { ["contentType"] = ModlistFileType };
        var look = await Services.Jobs.Run("Look up shared versions", (core, _, ct) =>
            core.Sources.Search(uploader.PluginId, gameKey, "", 200, ct, ModSourcesExtensions.Fresh(context)));
        if (!look.Succeeded || look.Value is not { } sharedNow)
        {
            return;
        }

        // Shared before (to a repository still added here): this updates that one, in the same place.
        var previous = Services.Core.SharedAs(modlist.GameId, profile) is { } p && p.Source == uploader.PluginId
                       && uploader.Repositories.Contains(p.Target, StringComparer.OrdinalIgnoreCase) ? p : null;
        var mine = Services.Core.SharedVersionOf(modlist.GameId, profile);

        // Imported from a friend's: the next version of theirs, or a modlist of its own.
        if (previous is null && mine is not null && mine.Source == uploader.PluginId
            && sharedNow.FirstOrDefault(s => s.PackageId == mine.PackageId)?.Categories.FirstOrDefault() is { } theirs
            && uploader.Repositories.Contains(theirs, StringComparer.OrdinalIgnoreCase) && uploader.CanUploadTo(Services, theirs))
        {
            var choice = await Services.Dialogs.ChooseAsync($"Update \"{mine.Name}\" for everyone?",
                $"\"{modlist.Name}\" came from the shared modlist \"{mine.Name}\" in {theirs}. You can share yours as its next version, which everyone who has it is asked to update to, or as a new modlist.",
                [$"Update \"{mine.Name}\"", "Share as a new modlist"]);
            if (choice is null)
            {
                return;
            }

            previous = choice == 0 ? new SharedModlist(uploader.PluginId, theirs, mine.PackageId, mine.Name, mine.Version) : null;
        }

        var latest = previous is null ? null
            : sharedNow.FirstOrDefault(s => s.PackageId == previous.PackageId && string.Equals(s.Categories.FirstOrDefault(), previous.Target, StringComparison.OrdinalIgnoreCase))?.LatestVersion;
        var last = previous is null ? null : latest is not null && LooseVersion.Newer(previous.Version, latest) is not null ? latest : previous.Version;
        var verb = previous is null ? "Share" : "Update";
        var fields = new List<SettingFieldViewModel>
        {
            new(new GameSetting("repository", "Repository", previous is null ? uploader.Repositories : [previous.Target], previous?.Target ?? uploader.Repositories[0],
                previous is null ? "Friends who added this repository in ModIt will see it." : "Where it was shared; the update replaces it there."), null, lockedNow: false),
            new(new GameSetting("name", "Name", previous is null ? [] : [previous.Name], previous?.Name ?? modlist.Name,
                previous is null ? "What friends see it as. It stays the same in later versions." : "The same as before, so friends who have it get the update."), null, lockedNow: false),
            new(new GameSetting("version", "Version", [], UploadVersions.NextForModlist(last, DateTime.Now),
                previous is null ? "Give it a higher one each time you update it." : $"Last shared: {last}. Friends are only asked to update to a higher version."), null, lockedNow: false),
            new(new GameSetting("notes", "What's new", [], "", "Optional, shown on GitHub."), null, lockedNow: false),
        };

        // Recommended memory: set for whoever imports it (within what their PC has).
        if (Type?.Settings.FirstOrDefault(s => s.Kind == "memory") is { } memorySetting)
        {
            fields.Add(new SettingFieldViewModel(memorySetting with { Description = "Set automatically for whoever imports it." },
                Services.Core.SettingsOf(modlist.GameId).GetValueOrDefault(memorySetting.Key), lockedNow: false, SettingFieldViewModel.MachineMemoryBytes()));
        }

        // Small files to include (e.g. game options, mod configs), as the game declares them; only ones that are there.
        var shareable = Services.Core.Modlists.ShareableFiles(modlist.GameId).Where(c => c.Exists).ToList();
        for (var i = 0; i < shareable.Count; i++)
        {
            var c = shareable[i];
            fields.Add(new SettingFieldViewModel(new GameSetting($"file:{i}", i == 0 ? "Include files" : "", [], "", null), null, lockedNow: false)
            {
                IsCheck = true,
                CheckText = $"{c.Entry.Label} · {SizeText(c.Size)}{(c.FileCount > 1 ? $", {c.FileCount} files" : "")}",
                IsChecked = c.Size <= 1024 * 1024,
            });
        }
        if (!await Services.Dialogs.EditSettingsAsync($"{verb} \"{modlist.Name}\"",
                "Uploads the list of mods, their versions and where to get them (no mod files). Friends import it from Community Modlists on this game's page.", fields))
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

        if (last is not null && LooseVersion.Newer(last, version) is null)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Use a higher version",
                $"\"{name}\" {last} is shared already, so friends wouldn't be asked to update to {version}. Use {UploadVersions.NextForModlist(last, DateTime.Now)} or higher.");
            return;
        }

        if (previous is null && sharedNow.Any(s => UploadVersions.SameName(s.Name, name) && string.Equals(s.Categories.FirstOrDefault(), repo, StringComparison.OrdinalIgnoreCase)))
        {
            Services.Notifications.Show(NotificationLevel.Warning, "That name is taken",
                $"{repo} already has a modlist called \"{name}\". Use another name, or import that one from Community Modlists and update it from there.");
            return;
        }

        var replaced = latest is not null && last == latest && LooseVersion.Newer(previous!.Version, latest) is not null
            ? $"Version {latest} was shared after yours ({previous.Version}). Changes in it that your modlist doesn't have are lost for everyone. To keep them, cancel and update your modlist first.\n\n" : "";
        if (previous is not null && !await Services.Dialogs.ConfirmAsync($"Update \"{previous.Name}\"? This can't be undone",
                replaced + $"The shared version {last} on {previous.Target} is deleted and replaced by this one. It can't be brought back, and what you upload now is final " +
                $"for this version: to change anything later, update the modlist again. ModIt asks everyone who has it to update to {version}.",
                "Update modlist", destructive: true))
        {
            return;
        }

        var files = shareable.Where((_, i) => fields.Single(f => f.Key == $"file:{i}").IsChecked).Select(c => c.Entry).ToList();
        var recommended = fields.Where(f => Type?.Settings.FirstOrDefault(s => s.Kind == "memory")?.Key == f.Key).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        if (!uploader.CanUploadTo(Services, repo))
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Add a token first", "Sharing needs a GitHub token that can upload to " + repo + ". Save one on the Repositories page.");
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
                var list = core.Modlists.Export(gameId, profile, file, name, files: files, recommended: recommended);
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
            Services.Notifications.Show(NotificationLevel.Success, previous is null ? $"\"{name}\" {version} shared" : $"\"{name}\" updated to {version}",
                $"{outcome.Value.Count} mod(s), on {repo}" + (previous is null ? "" : $", replacing version {last}") + (previous is null ? ". Friends find it under Community Modlists on this game's page." : ". Friends who have it are asked to update."));
            await LoadAsync(); // it now offers Update Modlist
            if (IsShowingShared)
            {
                await LoadSharedAsync(fresh: true); // the upload just made, not the list from before it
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

    /// <summary>The shared modlists again, straight from the repositories (anything shared since they were listed).</summary>
    [RelayCommand]
    private Task RefreshShared() => LoadSharedAsync(fresh: true);

    /// <summary>Lists the modlists shared for this game in the repositories added in ModIt (with fresh, not from the source's cache).</summary>
    public async Task LoadSharedAsync(bool fresh = false)
    {
        SharedModlists.Clear();
        if (ModlistUploader.Find(Services) is not { } uploader || uploader.Repositories.Count == 0 || GameKey is not { } gameKey)
        {
            SharedStatus = "Add your group's repository on the Repositories page to see the modlists shared there.";
            return;
        }

        SharedStatus = fresh ? "Refreshing…" : "Looking in your repositories…";
        var context = new Dictionary<string, string> { ["contentType"] = ModlistFileType };
        var outcome = await Services.Jobs.Run("Find shared modlists", (core, _, ct) =>
            core.Sources.Search(uploader.PluginId, gameKey, "", 200, ct, fresh ? ModSourcesExtensions.Fresh(context) : context));
        foreach (var p in outcome.Value ?? [])
        {
            SharedModlists.Add(new SharedModlistRow(uploader.PluginId, p.PackageId, p.Name, p.Owner, p.LatestVersion, p.Summary, p.Categories.FirstOrDefault() ?? "")
            {
                Yours = Instances.Select(i => i.Version?.Shared).FirstOrDefault(v => v?.Source == uploader.PluginId && v.PackageId == p.PackageId)?.Version,
            });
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

        IsShowingShared = false;
        var dir = Path.Combine(Services.Core.Paths.TempDir, "shared-" + ModIt.Storage.Ids.New());
        Directory.CreateDirectory(dir);
        try
        {
            var read = await Services.Jobs.Run($"Get {row.Name}", (core, progress, ct) =>
            {
                var release = core.Sources.Resolve(row.SourcePluginId, gameKey, row.PackageId, row.Version, ct);
                var file = core.Sources.Download(row.SourcePluginId, gameKey, release, dir, progress, ct);
                return (List: ModlistFile.Read(file), File: file);
            });
            if (read.Succeeded)
            {
                // Followed: when it's shared again with a newer version, ModIt offers to update this copy.
                await ImportListAsync(read.Value.List, read.Value.File, new FollowedModlist(row.SourcePluginId, row.PackageId, row.Name, row.Version));
            }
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
    }

    // ------------------------------------------------------------------ import

    /// <summary>Import: a modlist (.mwlist) or, where the game has one, another mod manager's pack or profile.</summary>
    [RelayCommand]
    private async Task Import()
    {
        List<string> choices = ["A modlist (.mwlist)"];
        if (CanImport)
        {
            choices.Add($"A {ImportLabel}");
        }

        var manager = IsSingleGame && Type?.ManagerImportLabel is { } label ? $"Mods from {label}" : null;
        if (manager is not null)
        {
            choices.Add(manager);
        }

        // A game whose modlists each have a folder (e.g. instances): one already set up elsewhere, used as it is.
        var folder = !IsSingleGame && Type?.ManagedFolder is not null ? $"An existing {Type.InstanceTerm.ToLowerInvariant()} folder" : null;
        if (folder is not null)
        {
            choices.Add(folder);
        }

        var choice = choices.Count == 1 ? 0 : await Services.Dialogs.ChooseAsync("Import", "What are you importing?", choices);
        if (choice is not { } i)
        {
            return;
        }

        if (choices[i] == manager)
        {
            await ImportFromManagerAsync();
        }
        else if (choices[i] == folder)
        {
            if (await GameAdding.AddFolderAsync(Services, Type, null, null))
            {
                await LoadAsync();
            }
        }
        else if (i == 0)
        {
            await ImportModlistFile();
        }
        else
        {
            await ImportPackCommand.ExecuteAsync(null);
        }
    }

    /// <summary>
    /// Another mod manager's mods (e.g. a Mod Organizer instance) become a new modlist: choose its folder, then the
    /// profile, confirm, and each mod is installed from its folder (nothing in that folder changes). The modlist is
    /// then checked as a deploy would and opened, with what the checks found.
    /// </summary>
    private async Task ImportFromManagerAsync()
    {
        if (SingleGameId is not { } gameId || Type is not { ManagerImportLabel: { } label } type)
        {
            return;
        }

        var folder = await Services.Dialogs.PickFolderAsync(type.ManagerImportHint ?? $"Choose the {label} folder");
        if (folder is null)
        {
            return;
        }

        var read = await Services.Jobs.Run($"Read {label}", (core, _, ct) => core.Modlists.ReadManagerFolder(gameId, folder, ct));
        if (!read.Succeeded || read.Value is not { } found)
        {
            return;
        }

        var profile = found.Profiles[0];
        if (found.Profiles.Count > 1)
        {
            var pick = await Services.Dialogs.ChooseAsync($"Which {found.Format} profile?", "Each becomes its own modlist; pick one to import now.",
                found.Profiles.Select(p => $"{p.Name} ({p.Mods.Count} mods, {p.Mods.Count(m => m.Enabled)} enabled)").ToList());
            if (pick is not { } p)
            {
                return;
            }

            profile = found.Profiles[p];
        }

        var existing = Services.Core.Library.ListProfiles(Services.Core.ResolveInstallation(gameId).Id).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = profile.Name;
        for (var (n, baseName) = (2, name); existing.Contains(name); n++)
        {
            name = $"{baseName} {n}";
        }

        string? replace = null;
        if (name != profile.Name)
        {
            switch (await AskToReplaceAsync(Services, existing.First(e => string.Equals(e, profile.Name, StringComparison.OrdinalIgnoreCase)), name))
            {
                case null:
                    return;
                case true:
                    replace = existing.First(e => string.Equals(e, profile.Name, StringComparison.OrdinalIgnoreCase));
                    break;
            }
        }

        var message = $"{profile.Mods.Count} mods ({profile.Mods.Count(m => m.Enabled)} enabled) " + (replace is null ? $"become the new modlist \"{name}\". " : $"replace the ones in \"{replace}\". ") +
                      $"Each mod's files are copied into ModIt's library; nothing in the {found.Format} folder is changed.\n\n" +
                      string.Join("\n\n", profile.Notes.Concat(found.Notes).Take(5)) +
                      "\n\nAfterwards ModIt checks the modlist (missing masters, file conflicts) without deploying it.";
        if (!await Services.Dialogs.ConfirmAsync($"Import {profile.Mods.Count} mods from {found.Format}?", message, "Import"))
        {
            return;
        }

        var outcome = await Services.Jobs.Run($"Import from {found.Format}", (core, progress, ct) =>
            core.Modlists.ImportManagerProfile(gameId, folder, found, profile, name, progress, ct));
        if (!outcome.Succeeded || outcome.Value is not { } result)
        {
            await LoadAsync();
            return;
        }

        var items = result.Import.Items;
        if (replace is not null)
        {
            name = await FinishReplacingAsync(Services, gameId, replace, name, result.Import);
        }

        var installed = items.Count(i => i.Outcome == ImportOutcome.Installed);
        var checks = result.Problems.Count == 0 && result.Conflicts == 0
            ? "The checks found no problems."
            : $"The checks found {(result.Problems.Count == 1 ? "1 problem" : $"{result.Problems.Count} problems")} and {result.Conflicts} file conflict(s): see the Overview and Conflicts tabs.";
        Services.Sounds.Play(UiSound.ModlistImported);
        Services.Notifications.Show(result.Problems.Any(p => p.Severity == "error") ? NotificationLevel.Warning : NotificationLevel.Success,
            $"Imported \"{name}\"", $"{installed} of {items.Count} mods imported. {checks}");
        if (items.Where(i => i.Outcome != ImportOutcome.Installed).ToList() is { Count: > 0 } left)
        {
            await Services.Dialogs.ShowInfoAsync(left.Count == 1 ? "1 mod wasn't imported" : $"{left.Count} mods weren't imported",
                string.Join("\n", left.Take(25).Select(i => $"• {i.Key}: {i.Detail}")) + (left.Count > 25 ? $"\n…and {left.Count - 25} more" : ""), "OK");
        }

        Services.Navigator.OpenGame(gameId, name);
    }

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
            await ImportListAsync(list, path);
        }
    }

    /// <summary>
    /// Makes a modlist document a new modlist of this game, straight away (when it's here already, asks whether to replace
    /// that one instead): it shows as a tile with its progress (hover it
    /// to cancel; cancelling removes everything the import made and downloaded). For a game whose modlists are separate
    /// setups, it gets the settings the list was made with (mod loader, its version, game version, recommended memory),
    /// asked only when the list doesn't say. Mods are reused from the library or downloaded, versions made for another
    /// loader or game version are swapped for fitting ones when their site has them, and files shared with the list
    /// (e.g. options.txt, configs) are put in place.
    /// </summary>
    private async Task ImportListAsync(Modlist list, string? path, FollowedModlist? follow = null)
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

        // A copy of the file (with its shared files) that lives as long as the import.
        string? kept = null;
        if (path is not null)
        {
            kept = Path.Combine(Services.Core.Paths.TempDir, "import-" + ModIt.Storage.Ids.New() + ModlistFile.Extension);
            File.Copy(path, kept);
        }

        try
        {
            var (go, replace) = await AskAboutExistingAsync(list, kept, follow);
            if (!go)
            {
                return;
            }

            if (replace is not null)
            {
                await ReplaceAsync(list, p, replace, kept, follow);
            }
            else if (SingleGameId is { } gameId)
            {
                await ImportIntoSingleGameAsync(list, p, gameId, kept, follow);
            }
            else if (Type is { } type)
            {
                await ImportAsNewSetupAsync(list, p, type, kept, follow);
            }
        }
        finally
        {
            if (kept is not null)
            {
                try
                {
                    File.Delete(kept);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private async Task ImportIntoSingleGameAsync(Modlist list, ImportPreview preview, string gameId, string? file, FollowedModlist? follow)
    {
        var existing = Services.Core.Library.ListProfiles(Services.Core.ResolveInstallation(gameId).Id).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = list.Name;
        for (var i = 2; existing.Contains(name); i++)
        {
            name = $"{list.Name} {i}";
        }

        var outcome = await Services.Jobs.Run($"Import {name}", (core, progress, ct) =>
        {
            var mark = core.Library.LatestArchiveId();
            try
            {
                var result = core.Modlists.Import(preview with { TargetGameId = gameId, GameProblem = null }, name, null, progress, ct);
                var fitted = core.FitModVersions(gameId, name, progress, ct);
                return (Result: result, Fitted: fitted);
            }
            catch (OperationCanceledException)
            {
                if (core.Library.FindProfile(core.ResolveInstallation(gameId).Id, name) is not null)
                {
                    core.DeleteProfile(gameId, name);
                }

                core.ForgetUnusedArchivesAfter(mark);
                throw;
            }
        }, started: job => ShowImporting(name, gameId, job));
        await LoadAsync();
        if (outcome.Succeeded)
        {
            if (follow is not null)
            {
                Services.Core.Follow(gameId, name, follow);
            }

            Report(outcome.Value.Result, outcome.Value.Fitted, list);
        }
    }

    private async Task ImportAsNewSetupAsync(Modlist list, ImportPreview preview, GameTypeDescriptor type, string? file, FollowedModlist? follow)
    {
        // The settings it was made with, as they are; asked only for what the list doesn't say.
        var made = ModlistService.SettingsIn(list);
        var needed = type.Settings.Where(s => s.Kind != "memory" && !made.ContainsKey(s.Key)).ToList();
        IReadOnlyDictionary<string, string> settings = new Dictionary<string, string>(made, StringComparer.Ordinal);
        if (needed.Count > 0)
        {
            if (await GamesViewModel.AskSettingsAsync(Services, type, made) is not { } asked)
            {
                return;
            }

            settings = asked;
        }

        settings = FitMemory(type, settings);
        var taken = Services.Core.Library.ListGames().Select(g => g.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = list.Name;
        for (var i = 2; taken.Contains(name); i++)
        {
            name = $"{list.Name} {i}";
        }

        var newId = GamesViewModel.UniqueGameId(Services.Core, name);
        var outcome = await Services.Jobs.Run($"Import {name}", (core, progress, ct) =>
        {
            var mark = core.Library.LatestArchiveId();
            try
            {
                core.CreateManagedGame(type, name, newId, settings);
                var result = core.Modlists.Import(preview with { TargetGameId = newId, GameProblem = null }, "Main", null, progress, ct);
                var fitted = core.FitModVersions(newId, "Main", progress, ct);
                try
                {
                    core.SetUpManagedGame(newId, progress, ct);
                    core.Deploy(newId, "Main", progress, ct);
                }
                catch (ModItException)
                {
                    // the modlist is there; Set up now on its page tries again
                }

                if (file is not null)
                {
                    core.Modlists.ApplySharedFiles(newId, file);
                }

                return (Result: result, Fitted: fitted);
            }
            catch (OperationCanceledException)
            {
                // Cancelled: nothing of it stays (its folder, its record, and the files it downloaded).
                if (core.Library.FindGame(newId) is not null)
                {
                    core.RemoveGame(newId, deleteFolder: true);
                }

                core.ForgetUnusedArchivesAfter(mark);
                throw;
            }
        }, started: job => ShowImporting(name, newId, job));
        await LoadAsync();
        if (outcome.Succeeded)
        {
            if (follow is not null)
            {
                Services.Core.Follow(newId, "Main", follow);
            }

            Report(outcome.Value.Result, outcome.Value.Fitted, list);
        }
    }

    /// <summary>The memory the list recommends, limited to what this PC can give (leaving 2 GB for Windows).</summary>
    private static IReadOnlyDictionary<string, string> FitMemory(GameTypeDescriptor type, IReadOnlyDictionary<string, string> settings)
    {
        if (type.Settings.FirstOrDefault(s => s.Kind == "memory") is not { } memory || !settings.TryGetValue(memory.Key, out var wanted)
            || !double.TryParse(wanted, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gb)
            || SettingFieldViewModel.MachineMemoryBytes() is not long total)
        {
            return settings;
        }

        var room = total / (1024.0 * 1024 * 1024) - 2;
        if (gb <= room)
        {
            return settings;
        }

        var fits = memory.Options
            .Select(o => (Option: o, Gb: double.TryParse(o, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : double.NaN))
            .Where(x => x.Gb <= room).OrderByDescending(x => x.Gb).Select(x => x.Option).FirstOrDefault();
        var result = new Dictionary<string, string>(settings, StringComparer.Ordinal);
        if (fits is null)
        {
            result.Remove(memory.Key);
        }
        else
        {
            result[memory.Key] = fits;
        }

        return result;
    }

    private static string SizeText(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} KB" : $"{bytes / (1024.0 * 1024):0.#} MB";

    /// <summary>The import's tile, shown at once with the job's progress (and Cancel on hover).</summary>
    private void ShowImporting(string name, string gameId, Services.JobItem job)
    {
        Instances.Insert(0, new GameSummary(gameId, name, "", "", 0, 0) { Importing = job, StatusOverride = "Importing…", TypeName = "Importing" });
        HasInstances = true;
    }

    private void Report(ModlistImportResult result, IReadOnlyList<string> fitted, Modlist list)
    {
        Services.Sounds.Play(UiSound.ModlistImported); // the whole modlist is in: once, not per mod
        var failed = result.Items.Where(i => i.Outcome != ImportOutcome.Installed).ToList();
        var parts = new List<string> { $"{result.Items.Count - failed.Count} of {result.Items.Count} mod(s) installed." };
        if (fitted.Count > 0)
        {
            parts.Add($"{fitted.Count} swapped for the version made for this loader and game version.");
        }

        if (failed.Count > 0)
        {
            parts.Add(string.Join("; ", failed.Take(4).Select(i => $"{i.Key}: {i.Detail}")));
        }

        Services.Notifications.Show(failed.Count == 0 ? NotificationLevel.Success : NotificationLevel.Warning,
            failed.Count == 0 ? $"\"{list.Name}\" imported" : $"\"{list.Name}\" partly imported", string.Join(" ", parts));
    }
}
