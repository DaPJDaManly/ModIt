using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>A tool on a game's Tools page: what it is, whether ModIt has it (and which version), and what can be done.</summary>
public sealed partial class ToolRowViewModel(GameTool tool) : ObservableObject
{
    public GameTool Tool { get; } = tool;

    public string Name => Tool.Name;

    public string Description => Tool.Description;

    /// <summary>ModIt can get it: as a tool of its own, or as a mod for the chosen modlist.</summary>
    public bool CanDownload => Tool.CanDownload || Tool.Mod is not null;

    /// <summary>Only on another site for now: people get it from its page.</summary>
    public bool IsManual => !CanDownload && ModCopy is null;

    public bool HasPage => Tool.PageUrl is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalled), nameof(HasOwnCopy), nameof(IsNotInstalled), nameof(StatusText), nameof(DownloadText))]
    public partial InstalledTool? Installed { get; set; }

    /// <summary>The mod in the chosen modlist that brings this tool, e.g. added on Get mods.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalled), nameof(IsNotInstalled), nameof(IsManual), nameof(StatusText))]
    public partial (string Mod, string Version)? ModCopy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(DownloadText), nameof(HasUpdate))]
    public partial string? Latest { get; set; }

    /// <summary>It can run: ModIt has its own copy, or the chosen modlist has it as a mod.</summary>
    public bool IsInstalled => Installed is not null || ModCopy is not null;

    /// <summary>ModIt keeps a copy of its own (a mod's copy is managed with the modlist's mods).</summary>
    public bool HasOwnCopy => Installed is not null;

    public bool IsNotInstalled => CanDownload && !IsInstalled;

    public bool HasUpdate => Installed is { } i && Latest is { } l && l != i.Version;

    public string DownloadText => HasUpdate ? $"Update to {Latest}" : "Download";

    public string StatusText => IsManual ? "Get it from its page: ModIt can't download this one itself yet."
        : Installed is { } i ? (HasUpdate ? $"Version {i.Version} · {Latest} is out" : $"Version {i.Version}")
        : ModCopy is { } mod ? $"In this modlist as a mod ({mod.Version[..(mod.Version.IndexOf('+') is > 0 and var at ? at : mod.Version.Length)]})"
        : Tool.Mod is not null ? "Not in this modlist yet"
        : "Not downloaded yet";
}

/// <summary>
/// A game's Tools: programs people use with it (sorting plugins, cleaning, building animations or LOD). ModIt downloads
/// those with public releases into its own folder, keeps them up to date and starts them for this game; it asks once
/// before a tool's first start, since it runs as a normal program on the PC. Others link to where people get them.
/// </summary>
public sealed partial class ToolsViewModel(AppServices services, string gameId, string? modlist = null) : PageViewModel(services)
{
    public string GameId { get; } = gameId;

    /// <summary>The modlist the page was opened from (Back returns there), if any.</summary>
    public string? FromModlist { get; } = modlist;

    /// <summary>The game's modlists: a tool runs with exactly the chosen one's mods.</summary>
    public ObservableCollection<string> Modlists { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModlistNote))]
    public partial string? SelectedModlist { get; set; }

    partial void OnSelectedModlistChanged(string? value) => _ = FindModCopiesAsync();

    /// <summary>Which tools the chosen modlist has as mods.</summary>
    private async Task FindModCopiesAsync()
    {
        var modlist = SelectedModlist;
        var rows = Tools.ToList();
        var found = await Task.Run(() => rows.Select(r => modlist is null ? null : Services.Core.Tools.InModlist(GameId, modlist, r.Tool)).ToList());
        if (modlist == SelectedModlist)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                rows[i].ModCopy = found[i];
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModlistNote))]
    public partial string? DeployedModlist { get; set; }

    public bool HasModlists => Modlists.Count > 0;

    /// <summary>What a tool will see: the chosen modlist, deployed first when it isn't already.</summary>
    public string ModlistNote => SelectedModlist is null ? "Make a modlist first: tools run with a modlist's mods."
        : SelectedModlist == DeployedModlist ? $"Tools see the mods in \"{SelectedModlist}\" and no others."
        : $"Tools see the mods in \"{SelectedModlist}\" and no others. Running one deploys it first{(DeployedModlist is { } d ? $", in place of \"{d}\"" : "")}.";

    private GameTypeDescriptor? Type
    {
        get
        {
            var core = Services.Core;
            return core.Library.FindGame(GameId) is { } game && GameDefinition.FromJson(game.DefinitionJson).GameType is { } gameType
                ? core.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == gameType)
                : null;
        }
    }

    public override string Title => "Tools";

    public string BackText => FromModlist ?? Services.Core.Library.FindGame(GameId)?.DisplayName ?? "Back";

    public ObservableCollection<ToolRowViewModel> Tools { get; } = [];

    [ObservableProperty]
    public partial string? Status { get; set; }

    public bool HasStatus => Status is not null;

    partial void OnStatusChanged(string? value) => OnPropertyChanged(nameof(HasStatus));

    public static bool HasTools(ModItApp core, string gameId) =>
        core.Library.FindGame(gameId) is { } game && GameDefinition.FromJson(game.DefinitionJson).GameType is { } gameType &&
        core.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == gameType) is { Tools.Count: > 0 };

    public override async Task LoadAsync()
    {
        if (Type is not { } type)
        {
            return;
        }

        Tools.Clear();
        foreach (var tool in type.Tools)
        {
            Tools.Add(new ToolRowViewModel(tool) { Installed = Services.Core.Tools.Installed(type, tool) });
        }

        // The modlists: the one the page was opened from, else the one deployed, else the first.
        var (names, deployed) = await Task.Run(() =>
        {
            var core = Services.Core;
            var inst = core.ResolveInstallation(GameId);
            var profiles = core.Library.ListProfiles(inst.Id).Select(p => p.Name).ToList();
            var deployedName = core.Library.FindDeployment(inst.Id)?.ProfileId is long id ? core.Library.GetProfile(id).Name : null;
            return (profiles, deployedName);
        });
        Modlists.Clear();
        foreach (var name in names)
        {
            Modlists.Add(name);
        }

        DeployedModlist = deployed;
        SelectedModlist = FromModlist is { } from && names.Contains(from) ? from : deployed ?? names.FirstOrDefault();
        OnPropertyChanged(nameof(HasModlists));
        await FindModCopiesAsync();

        Status = Services.Core.Tools.SourceFor(type) is null && type.Tools.Any(t => t.CanDownload)
            ? "To download tools, turn on Tool downloads in Plugins."
            : null;
        await CheckUpdatesAsync(type);
    }

    /// <summary>The newest version of each tool ModIt has, to offer an update (quietly skipped when offline).</summary>
    private async Task CheckUpdatesAsync(GameTypeDescriptor type)
    {
        foreach (var row in Tools.Where(r => r.HasOwnCopy).ToList())
        {
            try
            {
                row.Latest = await Task.Run(() => Services.Core.Tools.Latest(type, row.Tool));
            }
            catch (ModItException)
            {
            }
        }
    }

    [RelayCommand]
    private void Back()
    {
        if (FromModlist is { } modlist)
        {
            Services.Navigator.OpenGame(GameId, modlist);
        }
        else
        {
            Services.Navigator.OpenGameGroup(GameGroupViewModel.SingleGamePrefix + GameId);
        }
    }

    /// <summary>
    /// Makes the game folder hold exactly the chosen modlist before a tool runs: tools look at the game folder, so it must
    /// be the one deployed, with nothing waiting. Asks first when that means deploying. False when it can't (or is cancelled).
    /// </summary>
    private async Task<bool> PrepareModlistAsync(string toolName)
    {
        if (SelectedModlist is not { } modlist)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "No modlist yet", "Make a modlist first: tools run with a modlist's mods.");
            return false;
        }

        var state = await Services.Jobs.Run("Check the game folder", (core, _, _) => core.Tools.GameFolderState(GameId, modlist));
        if (!state.Succeeded)
        {
            return false;
        }

        var (deployed, pending) = state.Value;
        DeployedModlist = deployed;
        if (deployed == modlist && pending == 0)
        {
            return true;
        }

        var instead = deployed is { } other && other != modlist ? $" It replaces \"{other}\" in the game folder; you can deploy that again any time." : "";
        if (!await Services.Dialogs.ConfirmAsync($"Deploy \"{modlist}\" first?",
                $"{toolName} reads the game folder, so ModIt deploys \"{modlist}\" first. {toolName} then sees exactly its mods and no others.{instead}", "Deploy and run"))
        {
            return false;
        }

        var outcome = await Services.Jobs.Run($"Deploy {modlist}", (core, progress, ct) => core.Deploy(GameId, modlist, progress, ct));
        if (!outcome.Succeeded)
        {
            return false;
        }

        DeployedModlist = modlist;
        return true;
    }

    [RelayCommand]
    private async Task Download(ToolRowViewModel row)
    {
        if (Type is not { } type)
        {
            return;
        }

        if (!row.Tool.CanDownload && row.Tool.Mod is { } mod)
        {
            await InstallAsModAsync(row, mod.Source, mod.Package);
            return;
        }

        // A tool that comes as a setup program: ModIt runs that program, so the person agrees first (once).
        if (row.Tool.IsInstaller && !Services.Core.Tools.IsTrusted(type, row.Tool))
        {
            var from = row.Tool.Package is { } p ? $" from the {p} project's official releases" : "";
            if (!await Services.Dialogs.ConfirmAsync($"Install {row.Name}?",
                    $"{row.Name} comes as a setup program. ModIt downloads it{from}, checks it, and runs it to install {row.Name} into ModIt's own tools folder. " +
                    $"Windows may ask you to allow it. {row.Name} then runs on your PC like any other program, outside ModIt's plugin sandbox.",
                    "Install"))
            {
                return;
            }

            Services.Core.Tools.Trust(type, row.Tool);
        }

        var done = await Services.Jobs.Run($"Download {row.Name}", (core, progress, ct) => core.Tools.Install(type, row.Tool, progress, ct), source: "Tools");
        if (done.Succeeded && done.Value is { } installed)
        {
            row.Installed = installed;
            row.Latest = installed.Version;
            Services.Notifications.Show(NotificationLevel.Success, $"{row.Name} {installed.Version} is ready", "Click Run to start it.");
        }
    }

    /// <summary>
    /// A tool that's published as a mod: installs it into the chosen modlist. Without a way to download from its site here
    /// (no key saved, or an account that may only download from the site itself), opens its page and says what to do.
    /// </summary>
    private async Task InstallAsModAsync(ToolRowViewModel row, string source, string package)
    {
        if (SelectedModlist is not { } modlist)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "No modlist yet", $"Make a modlist first: {row.Name} is installed into it.");
            return;
        }

        var info = Services.Core.GameKey(GameId) is { } key ? Services.Core.Sources.SourcesFor(key).FirstOrDefault(s => s.PluginId == source) : null;
        var blocked = info is { BrowseOnly: false } ? null
            : info?.MissingSetting is { } setting ? $"ModIt can download from {info.DisplayName} once your {setting} is saved on the Plugins page."
            : "ModIt can't download from its site right now.";
        if (blocked is null)
        {
            var done = await Services.Jobs.Run($"Download {row.Name}", (core, progress, ct) =>
            {
                try
                {
                    core.InstallWithRequirements(GameId, source, package, null, modlist, progress, ct);
                    return "";
                }
                catch (ModItException ex) when (ex.SiteOnly)
                {
                    return $"{info!.DisplayName} only lets your account download from its own pages.";
                }
            }, source: info!.DisplayName);
            if (!done.Succeeded)
            {
                return;
            }

            if (done.Value is not { Length: > 0 } reason)
            {
                await FindModCopiesAsync();
                Services.Notifications.Show(NotificationLevel.Success, $"{row.Name} is in \"{modlist}\"", "Click Run to start it.");
                return;
            }

            blocked = reason;
        }

        if (row.Tool.PageUrl is not { } page)
        {
            Services.Notifications.Show(NotificationLevel.Warning, $"Couldn't download {row.Name}", blocked);
            return;
        }

        if (await Services.Dialogs.ConfirmAsync($"Get {row.Name} from its page?",
                $"{blocked} On the page's Files tab, use its download button for mod managers (or download the file and use Install from file on the modlist). {row.Name} then shows here, ready to run.", "Open its page"))
        {
            Services.Dialogs.OpenWebPage(page + "?tab=files");
        }
    }

    /// <summary>Starts the tool for this game; the first time, says what it is and asks.</summary>
    [RelayCommand]
    private async Task Run(ToolRowViewModel row)
    {
        if (Type is not { } type || !row.IsInstalled)
        {
            return;
        }

        if (row.Installed is { } own ? !own.Trusted : !Services.Core.Tools.IsModCopyTrusted(type, row.Tool))
        {
            var from = row.Installed is null ? $" It comes from the mod {row.ModCopy?.Mod} in this modlist."
                : row.Tool.Package is { } p ? $" It was downloaded from the {p} project's releases." : "";
            if (!await Services.Dialogs.ConfirmAsync($"Run {row.Name}?",
                    $"{row.Name} is a program that runs on your PC like any other, outside ModIt's plugin sandbox.{from} " +
                    "Files it writes into the game folder (e.g. generated animations or LOD) aren't managed by ModIt: they stay when you undo a deploy.",
                    "Run"))
            {
                return;
            }

            if (row.Installed is { } installed)
            {
                Services.Core.Tools.Trust(type, row.Tool);
                row.Installed = installed with { Trusted = true };
            }
            else
            {
                Services.Core.Tools.TrustModCopy(type, row.Tool);
            }
        }

        if (!await PrepareModlistAsync(row.Name))
        {
            return;
        }

        try
        {
            Services.Dialogs.StartProgram(Services.Core.Tools.CommandFor(GameId, row.Tool));
            if (SelectedModlist is { } modlist)
            {
                Services.Core.MarkToolRun(GameId, modlist, row.Tool); // its reminders on the Overview are done with
            }
        }
        catch (Exception ex) when (ex is ModItException or System.ComponentModel.Win32Exception or IOException)
        {
            Services.Notifications.Show(NotificationLevel.Error, $"Couldn't start {row.Name}", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenPage(ToolRowViewModel row)
    {
        if (row.Tool.PageUrl is { } url)
        {
            Services.Dialogs.OpenWebPage(url);
        }
    }

    [RelayCommand]
    private void OpenFolder(ToolRowViewModel row)
    {
        if (row.Installed is { } installed && Path.GetDirectoryName(installed.ExePath) is { } folder)
        {
            Services.Dialogs.OpenFolder(folder);
        }
    }

    [RelayCommand]
    private async Task Remove(ToolRowViewModel row)
    {
        var modlist = SelectedModlist;
        var mod = modlist is null ? null : row.ModCopy?.Mod;
        var what = mod is null ? "Its folder in ModIt is deleted. You can download it again any time."
            : (row.HasOwnCopy ? "Its folder in ModIt is deleted, and " : "") + $"the mod \"{mod}\" is taken out of \"{modlist}\". The mod stays in your library, and other modlists keep it. Deploy afterwards to take its files out of the game folder.";
        if (Type is not { } type || !await Services.Dialogs.ConfirmAsync($"Remove {row.Name}?", char.ToUpperInvariant(what[0]) + what[1..], "Remove"))
        {
            return;
        }

        var done = await Services.Jobs.Run($"Remove {row.Name}", (core, _, _) =>
        {
            if (row.HasOwnCopy)
            {
                core.Tools.Remove(type, row.Tool);
            }

            if (mod is not null)
            {
                core.RemoveModFromProfile(GameId, modlist!, mod);
            }

            return true;
        });
        row.Installed = Services.Core.Tools.Installed(type, row.Tool);
        if (done.Succeeded)
        {
            row.Latest = null;
        }

        await FindModCopiesAsync();
    }
}
