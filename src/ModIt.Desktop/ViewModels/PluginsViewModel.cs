using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Desktop.Services;
using ModIt.Plugins.Host;

namespace ModIt.Desktop.ViewModels;

public sealed partial class PermissionItemViewModel : ObservableObject
{
    private readonly PluginItemViewModel _owner;
    private bool _loading = true;

    public PermissionItemViewModel(PluginItemViewModel owner, PermissionInfo info)
    {
        _owner = owner;
        Name = info.Name;
        Description = info.Description;
        Reason = info.Reason;
        Granted = info.Granted;
        ScopeText = info.Scope.Count > 0 ? "Only: " + string.Join(", ", info.Scope) : null;
        _loading = false;
    }

    public string? ScopeText { get; }

    public bool HasScope => ScopeText is not null;

    public string Name { get; }

    public string Description { get; }

    public string? Reason { get; }

    public bool HasReason => !string.IsNullOrWhiteSpace(Reason);

    [ObservableProperty]
    public partial bool Granted { get; set; }

    partial void OnGrantedChanged(bool value)
    {
        if (!_loading)
        {
            _ = _owner.SetPermissionAsync(this, value);
        }
    }

    internal void Reset(bool granted)
    {
        _loading = true;
        Granted = granted;
        _loading = false;
    }
}

/// <summary>One plugin setting. Secret values are typed in, saved to Windows Credential Manager, and never shown again.</summary>
public sealed partial class PluginSettingItemViewModel(PluginSettingInfo info) : ObservableObject
{
    public string Key { get; } = info.Key;

    public string Label { get; } = info.Label;

    public string? Description { get; } = info.Description;

    public bool Secret { get; } = info.Secret;

    public bool IsText => !Secret;

    public bool HasSecret { get; } = info.HasSecret;

    public string SecretStatus => HasSecret ? "Saved in Windows Credential Manager" : "Not set";

    [ObservableProperty]
    public partial string Value { get; set; } = info.Value ?? "";

    [ObservableProperty]
    public partial string NewSecret { get; set; } = "";
}

public sealed partial class PluginItemViewModel : ObservableObject
{
    private readonly PluginsViewModel _owner;
    private bool _loading = true;

    public PluginItemViewModel(PluginsViewModel owner, PluginInfo info, IReadOnlyList<AuditEntry> audit)
    {
        _owner = owner;
        Id = info.Id;
        Name = info.Name;
        Version = info.Version;
        Publisher = info.Publisher;
        Description = info.Description;
        Kind = info.Kind;
        KindLabel = info.Kind == "game" ? "Game plugin" : info.Kind == "source" ? "Source plugin" : info.Kind;
        Problems = info.Revoked is { } revoked ? [.. info.Problems, "Revoked by the plugin registry: " + revoked] : info.Problems;
        Trust = info.Trust;
        IsTrustWarning = !info.Bundled && !info.Trust.StartsWith("Verified", StringComparison.Ordinal);
        Enabled = info.Enabled;
        StateText = info.Revoked is not null ? "Revoked" : info.Problems.Count > 0 ? "Invalid" : info.State switch
        {
            PluginRunState.Running => "Running",
            PluginRunState.Starting => "Starting",
            PluginRunState.Faulted => "Stopped after an error",
            PluginRunState.Disabled => "Turned off after repeated failures",
            _ => info.Enabled ? "Idle (starts when needed)" : "Off",
        };
        IsolationText = info.Isolation switch
        {
            ModIt.Platform.IsolationLevel.Sandboxed => "Sandboxed: no access to your files or the network",
            ModIt.Platform.IsolationLevel.Unsandboxed => "NOT sandboxed (developer mode)",
            _ => "Runs sandboxed when started",
        };
        IsUnsandboxed = info.Isolation == ModIt.Platform.IsolationLevel.Unsandboxed;
        LastError = info.LastError;
        Permissions = info.Permissions.Select(p => new PermissionItemViewModel(this, p)).ToList();
        Settings = info.Settings.Where(s => !s.Hidden).Select(s => new PluginSettingItemViewModel(s)).ToList();
        RecentActivity = audit.Take(8).Select(a => $"{a.At.LocalDateTime:T}  {a.Method}  {a.Outcome}{(a.Detail is null ? "" : "  " + a.Detail)}").ToList();
        _loading = false;
    }

    public string Id { get; }

    public string Name { get; }

    public string Version { get; }

    public string Publisher { get; }

    public string? Description { get; }

    public string KindLabel { get; }

    public string Trust { get; }

    public bool IsTrustWarning { get; }

    public string StateText { get; }

    public string IsolationText { get; }

    public bool IsUnsandboxed { get; }

    public string? LastError { get; }

    public bool HasError => !string.IsNullOrWhiteSpace(LastError);

    public IReadOnlyList<string> Problems { get; }

    public bool HasProblems => Problems.Count > 0;

    public IReadOnlyList<PermissionItemViewModel> Permissions { get; }

    public IReadOnlyList<PluginSettingItemViewModel> Settings { get; }

    public bool HasSettings => Settings.Count > 0;

    public IReadOnlyList<string> RecentActivity { get; }

    public bool HasActivity => RecentActivity.Count > 0;

    public string Kind { get; }

    public bool IsGame => Kind == "game";

    public bool IsSource => Kind == "source";

    /// <summary>Something the user should look at: invalid, revoked, a recent error, or running without a sandbox.</summary>
    public bool NeedsAttention => HasProblems || HasError || IsUnsandboxed;

    public string PermissionSummary => Permissions.Count == 0
        ? "No permissions"
        : $"{Permissions.Count(p => p.Granted)} of {Permissions.Count} permissions allowed";


    [ObservableProperty]
    public partial bool Enabled { get; set; }

    partial void OnEnabledChanged(bool value)
    {
        if (!_loading)
        {
            _ = _owner.SetEnabledAsync(this, value);
        }
    }

    internal Task SetPermissionAsync(PermissionItemViewModel permission, bool granted) => _owner.SetPermissionAsync(this, permission, granted);

    [RelayCommand]
    private Task SaveSettings() => _owner.SaveSettingsAsync(this);

    [RelayCommand]
    private Task RemoveSecret(PluginSettingItemViewModel setting) => _owner.RemoveSecretAsync(this, setting);

    /// <summary>The source's download-link schemes and whether this ModIt opens each one.</summary>
    public IReadOnlyList<LinkSchemeItemViewModel> Links { get; init; } = [];

    public bool HasLinks => Links.Count > 0;
}

/// <summary>One download-link scheme a source plugin can open ("nxm"), and whether Windows opens it with this ModIt.</summary>
public sealed partial class LinkSchemeItemViewModel(PluginsViewModel owner, string pluginName, string scheme, bool available, bool registered, string? otherProgram) : ObservableObject
{
    public string Scheme { get; } = scheme;

    public string Title => $"{Scheme}:// download links";

    public string Status => !available
        ? "Only the installed ModIt.exe can open download links (not a development build)."
        : registered
            ? $"ModIt opens these links: the site's mod manager download buttons install straight into a modlist you choose."
            : OtherProgram is { } other
                ? $"{other} opens these links now. Let ModIt open them to install from the site's mod manager download buttons."
                : $"Let ModIt open these links to install from {PluginName}'s mod manager download buttons.";

    public bool CanRegister => available && !registered;

    public bool CanUnregister => available && registered;

    public string PluginName { get; } = pluginName;

    public string? OtherProgram { get; } = otherProgram;

    [RelayCommand]
    private Task Register() => owner.RegisterLinksAsync(this);

    [RelayCommand]
    private Task Unregister() => owner.UnregisterLinksAsync(this);
}

/// <summary>Installed plugins: what they are, whether they run sandboxed, what they may do, and what they did.</summary>
public sealed partial class PluginsViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Plugins";

    public ObservableCollection<PluginItemViewModel> Plugins { get; } = [];

    public bool PluginsUnavailable => Services.Plugins is null;

    /// <summary>The plugins that match the search and filter.</summary>
    public ObservableCollection<PluginItemViewModel> VisiblePlugins { get; } = [];

    public IReadOnlyList<string> Filters { get; } = ["All", "Games", "Sources", "Off", "Issues"];

    [ObservableProperty]
    public partial string SelectedFilter { get; set; } = "All";

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial PluginItemViewModel? SelectedPlugin { get; set; }

    public bool HasSelection => SelectedPlugin is not null;

    public bool NoMatches => Plugins.Count > 0 && VisiblePlugins.Count == 0;

    public string CountText => Plugins.Count == 1 ? "1 plugin installed" : $"{Plugins.Count} plugins installed";

    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var q = SearchText.Trim();
        var keep = SelectedPlugin;
        VisiblePlugins.Clear();
        foreach (var p in Plugins)
        {
            var kindOk = SelectedFilter switch
            {
                "Games" => p.IsGame,
                "Sources" => p.IsSource,
                "Off" => !p.Enabled,
                "Issues" => p.NeedsAttention,
                _ => true,
            };
            var textOk = q.Length == 0 || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
                         || p.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) || (p.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
            if (kindOk && textOk)
            {
                VisiblePlugins.Add(p);
            }
        }

        SelectedPlugin = keep is not null && VisiblePlugins.Contains(keep) ? keep : VisiblePlugins.FirstOrDefault();
        OnPropertyChanged(nameof(NoMatches));
    }

    public override async Task LoadAsync()
    {
        if (Services.Plugins is not { } manager)
        {
            return;
        }

        var items = await Task.Run(() => manager.List().Select(p => (p, manager.Audit.Recent(p.Id))).ToList());
        var selectedId = SelectedPlugin?.Id;
        Plugins.Clear();
        foreach (var (info, audit) in items)
        {
            Plugins.Add(new PluginItemViewModel(this, info, audit) { Links = LinksFor(info) });
        }

        SelectedPlugin = null;
        ApplyFilter();
        SelectedPlugin = VisiblePlugins.FirstOrDefault(p => p.Id == selectedId) ?? VisiblePlugins.FirstOrDefault();
        OnPropertyChanged(nameof(CountText));
    }

    public override void Invoke(string action)
    {
        if (action == "install")
        {
            InstallFromFileCommand.Execute(null);
        }
    }

    [RelayCommand]
    private Task Refresh() => LoadAsync();

    /// <summary>
    /// Installs a .mitplugin the user chose. The package is verified first and the user sees who signed it and what it
    /// asks for; it arrives turned off with nothing granted.
    /// </summary>
    [RelayCommand]
    private async Task InstallFromFile()
    {
        if (Services.Plugins is not { } manager)
        {
            return;
        }

        var file = await Services.Dialogs.PickFileAsync("Install a plugin", "ModIt plugin", ["*.mitplugin"]);
        if (file is null)
        {
            return;
        }

        var inspection = await Task.Run(() => manager.InspectPackage(file));
        if (!inspection.CanInstall)
        {
            Services.Notifications.Show(NotificationLevel.Error, "Can't install this plugin", string.Join(" ", inspection.Problems));
            return;
        }

        var trust = inspection.VerifiedPublisher is { } verified
            ? $"Signed by verified publisher {verified}."
            : inspection.Signed
                ? $"Signed by a publisher ModIt can't verify (key {inspection.PublisherKeyId}). Only install it if you trust where you got it."
                : "NOT signed: anyone could have made or changed this file. Only install it if you trust where you got it.";
        var permissions = inspection.Permissions.Count == 0
            ? "It asks for no permissions."
            : "It asks for: " + string.Join("; ", inspection.Permissions.Select(p => p.Scope.Count > 0 ? $"{p.Description} ({string.Join(", ", p.Scope)})" : p.Description)) + ".";
        var message = $"{inspection.Name} {inspection.Version} by {inspection.PublisherName}{(inspection.IsUpdate ? " (update)" : "")}\n\n{trust}\n\n{permissions}\n\n" +
                      "It runs in a sandbox and is installed turned off; you choose what it may do before turning it on.";
        if (!await Services.Dialogs.ConfirmAsync("Install plugin?", message, "Install", destructive: !inspection.Signed))
        {
            return;
        }

        var outcome = await Services.Jobs.Run($"Install {inspection.Name}", (_, _, _) =>
        {
            var result = manager.InstallPackage(file);
            return result.CanInstall ? result : throw new ModIt.Core.ModItException(string.Join(" ", result.Problems));
        });
        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Plugin installed", $"{inspection.Name} is installed and turned off. Review its permissions below, then turn it on.");
            await Services.RefreshGameTypesAsync();
            await LoadAsync();
        }
    }

    internal async Task SetEnabledAsync(PluginItemViewModel plugin, bool enabled)
    {
        if (Services.Plugins is not { } manager)
        {
            return;
        }

        await Services.Jobs.Run($"{(enabled ? "Turn on" : "Turn off")} {plugin.Name}", (_, _, _) => manager.SetEnabledAsync(plugin.Id, enabled).GetAwaiter().GetResult());
        await Services.RefreshGameTypesAsync();
        await LoadAsync();
    }

    internal async Task SaveSettingsAsync(PluginItemViewModel plugin)
    {
        if (Services.Plugins is not { } manager)
        {
            return;
        }

        var values = plugin.Settings.Where(s => !s.Secret).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        var secrets = plugin.Settings.Where(s => s.Secret && !string.IsNullOrWhiteSpace(s.NewSecret)).Select(s => (s.Key, s.NewSecret)).ToList();
        var outcome = await Services.Jobs.Run($"Save {plugin.Name} settings", (_, _, _) =>
        {
            manager.SetSettingsAsync(plugin.Id, values).GetAwaiter().GetResult();
            foreach (var (key, secret) in secrets)
            {
                manager.SetSecret(plugin.Id, key, secret);
            }
        });
        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Settings saved",
                secrets.Count > 0 ? "Saved. Tokens are kept in Windows Credential Manager and are never shown or given to the plugin." : "Saved.");
            await Services.RefreshGameTypesAsync();
            await LoadAsync();
        }
    }

    /// <summary>The download-link schemes a source plugin declares, with whether this ModIt opens them.</summary>
    private List<LinkSchemeItemViewModel> LinksFor(PluginInfo info)
    {
        var schemes = Services.ModSources?.All.Where(s => s.PluginId == info.Id).SelectMany(s => s.LinkSchemes).Distinct(StringComparer.Ordinal).ToList() ?? [];
        var handlers = Services.LinkHandlers;
        return schemes.Select(s =>
        {
            var registered = false;
            string? other = null;
            try
            {
                registered = handlers?.IsRegistered(s) == true;
                other = handlers?.OtherProgram(s);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
            }

            return new LinkSchemeItemViewModel(this, info.Name, s, handlers is not null, registered, other);
        }).ToList();
    }

    internal async Task RegisterLinksAsync(LinkSchemeItemViewModel link)
    {
        if (Services.LinkHandlers is not { } handlers)
        {
            return;
        }

        var replacing = link.OtherProgram is { } other
            ? $" {other} opens them now; ModIt takes over until you turn this off here or set it up again in {other}."
            : "";
        var ok = await Services.Dialogs.ConfirmAsync($"Open {link.Scheme}:// links with ModIt?",
            $"Clicking a mod manager download button on {link.PluginName}'s site will open ModIt, which shows you the mod and file and asks which modlist to add it to before downloading anything.{replacing}",
            "Open with ModIt");
        if (!ok)
        {
            return;
        }

        var outcome = await Services.Jobs.Run($"Open {link.Scheme}:// links with ModIt", (_, _, _) => handlers.Register(link.Scheme, $"{link.PluginName} download link (ModIt)"));
        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, $"ModIt opens {link.Scheme}:// links", "Use the mod manager download button on the site to install into ModIt.");
        }

        await LoadAsync();
    }

    internal async Task UnregisterLinksAsync(LinkSchemeItemViewModel link)
    {
        if (Services.LinkHandlers is not { } handlers)
        {
            return;
        }

        await Services.Jobs.Run($"Stop opening {link.Scheme}:// links", (_, _, _) => handlers.Unregister(link.Scheme));
        await LoadAsync();
    }

    internal async Task RemoveSecretAsync(PluginItemViewModel plugin, PluginSettingItemViewModel setting)
    {
        if (Services.Plugins is not { } manager)
        {
            return;
        }

        await Services.Jobs.Run($"Remove {setting.Label}", (_, _, _) => manager.SetSecret(plugin.Id, setting.Key, null));
        await Services.RefreshGameTypesAsync(); // a source that needs this credential to install goes back to browse-only
        await LoadAsync();
    }

    internal async Task SetPermissionAsync(PluginItemViewModel plugin, PermissionItemViewModel permission, bool granted)
    {
        if (Services.Plugins is not { } manager)
        {
            return;
        }

        if (granted)
        {
            var ok = await Services.Dialogs.ConfirmAsync($"Allow {plugin.Name} to {permission.Description.ToLowerInvariant()}?",
                (permission.HasReason ? $"The plugin says: \"{permission.Reason}\". " : "") +
                "ModIt still performs and checks every action on the plugin's behalf, and you can take this back at any time.",
                "Allow");
            if (!ok)
            {
                permission.Reset(false);
                return;
            }
        }

        await Services.Jobs.Run($"{(granted ? "Allow" : "Revoke")} {permission.Name}", (_, _, _) =>
            manager.SetPermissionAsync(plugin.Id, permission.Name, granted).GetAwaiter().GetResult());
        await LoadAsync();
    }
}
