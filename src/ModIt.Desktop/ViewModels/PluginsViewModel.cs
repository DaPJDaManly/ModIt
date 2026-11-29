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
        KindLabel = info.Kind == "game" ? "Game plugin" : info.Kind == "source" ? "Source plugin" : info.Kind;
        Problems = info.Problems;
        Enabled = info.Enabled;
        StateText = info.Problems.Count > 0 ? "Invalid" : info.State switch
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
        RecentActivity = audit.Take(8).Select(a => $"{a.At.LocalDateTime:T}  {a.Method}  {a.Outcome}{(a.Detail is null ? "" : "  " + a.Detail)}").ToList();
        _loading = false;
    }

    public string Id { get; }

    public string Name { get; }

    public string Version { get; }

    public string Publisher { get; }

    public string? Description { get; }

    public string KindLabel { get; }

    public string StateText { get; }

    public string IsolationText { get; }

    public bool IsUnsandboxed { get; }

    public string? LastError { get; }

    public bool HasError => !string.IsNullOrWhiteSpace(LastError);

    public IReadOnlyList<string> Problems { get; }

    public bool HasProblems => Problems.Count > 0;

    public IReadOnlyList<PermissionItemViewModel> Permissions { get; }

    public IReadOnlyList<string> RecentActivity { get; }

    public bool HasActivity => RecentActivity.Count > 0;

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
}

/// <summary>Installed plugins: what they are, whether they run sandboxed, what they may do, and what they did.</summary>
public sealed partial class PluginsViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Plugins";

    public ObservableCollection<PluginItemViewModel> Plugins { get; } = [];

    public bool PluginsUnavailable => Services.Plugins is null;

    public override async Task LoadAsync()
    {
        if (Services.Plugins is not { } manager)
        {
            return;
        }

        var items = await Task.Run(() => manager.List().Select(p => (p, manager.Audit.Recent(p.Id))).ToList());
        Plugins.Clear();
        foreach (var (info, audit) in items)
        {
            Plugins.Add(new PluginItemViewModel(this, info, audit));
        }
    }

    [RelayCommand]
    private Task Refresh() => LoadAsync();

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
