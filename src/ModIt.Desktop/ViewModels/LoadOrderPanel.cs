using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ModIt.Core;

namespace ModIt.Desktop.ViewModels;

/// <summary>Something to know about a plugin, in its opened row.</summary>
public sealed record PluginNoteViewModel(string Severity, string Text)
{
    public bool IsError => Severity == "error";

    public bool IsWarning => Severity == "warning";

    public bool IsInfo => !IsError && !IsWarning;
}

/// <summary>A plugin in the load order: its place, switch, name and problems; its mod and masters once opened.</summary>
public sealed partial class PluginRowViewModel : ExpandableRow
{
    private readonly GameWorkspaceViewModel _owner;
    private LoadOrderPlugin _plugin;
    private bool _loading;

    public PluginRowViewModel(GameWorkspaceViewModel owner, LoadOrderPlugin plugin)
    {
        _owner = owner;
        _plugin = plugin;
        Update(plugin);
    }

    /// <summary>Shows its new state in the same row, so the list keeps its place.</summary>
    public void Update(LoadOrderPlugin plugin)
    {
        _plugin = plugin;
        _loading = true;
        Enabled = plugin.IsActive;
        _loading = false;
        Notes = plugin.Notes.Select(n => new PluginNoteViewModel(n.Severity, n.Text)).ToList();
        OnPropertyChanged(string.Empty);
    }

    public string Name => _plugin.Name;

    protected override string RowName => Name;

    public string Index => _plugin.Index ?? "–";

    public string Kind => _plugin.Kind ?? "";

    public bool HasKind => Kind.Length > 0;

    public bool Required => _plugin.Required;

    public bool Failed => _plugin.State == LoadOrderPlugin.Failed;

    public bool IsOff => _plugin.State == LoadOrderPlugin.Inactive;

    public bool CanToggle => !Required && !Failed;

    public bool CanMove => _plugin.Movable;

    /// <summary>It's being dragged to another place.</summary>
    [ObservableProperty]
    public partial bool IsDragged { get; set; }

    public string ToggleTip => Required ? "The game always loads it" : Failed ? "It can't be loaded" : Enabled ? "Turn off this plugin; its mod's other files stay" : "Turn on this plugin";

    public string ModText => _plugin.Mod is { } mod ? $"From {mod}" : Required ? "Part of the game or its setup" : "Not from a mod in this modlist";

    public string? MastersText => _plugin.Masters.Count == 0 ? null : $"Needs: {string.Join(", ", _plugin.Masters)}";

    public IReadOnlyList<PluginNoteViewModel> Notes { get; private set; } = [];

    public bool HasErrors => Notes.Any(n => n.IsError);

    /// <summary>Only when there's no error, which is said instead.</summary>
    public bool HasWarnings => !HasErrors && Notes.Any(n => n.IsWarning);

    public bool HasProblems => Notes.Any(n => !n.IsInfo);

    /// <summary>The first problem, in sight while the row is collapsed.</summary>
    public string? ProblemText => (Notes.FirstOrDefault(n => n.IsError) ?? Notes.FirstOrDefault(n => n.IsWarning))?.Text;

    public bool ShowProblem => HasProblems && !IsExpanded;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsExpanded))
        {
            OnPropertyChanged(nameof(ShowProblem));
        }
    }

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    partial void OnEnabledChanged(bool value)
    {
        if (!_loading)
        {
            _ = _owner.SetPluginEnabledAsync(this, value);
        }
    }
}

public sealed partial class GameWorkspaceViewModel
{
    private const string AllPlugins = "All plugins";
    private const string EnabledPlugins = "Enabled";
    private const string DisabledPlugins = "Disabled";
    private const string ProblemPlugins = "With problems";

    private readonly List<PluginRowViewModel> _plugins = [];

    /// <summary>The load order the game's plugin worked out, as filtered; the game loads it from top to bottom.</summary>
    public ObservableCollection<PluginRowViewModel> VisiblePlugins { get; } = [];

    public bool HasLoadOrder => _plugins.Count > 0;

    public bool NoVisiblePlugins => VisiblePlugins.Count == 0;

    public string NoPluginsText => HasLoadOrder ? "No plugins match." : "No plugins in this modlist yet.";

    /// <summary>The enabled mods that bring no plugin, so nobody looks for them in this list.</summary>
    private IReadOnlyList<string> _modsWithoutPlugins = [];

    public bool HasModsWithoutPlugins => _modsWithoutPlugins.Count > 0;

    public string ModsWithoutPluginsText => _modsWithoutPlugins.Count == 1
        ? "1 enabled mod has no plugin file, so it isn't listed here. Its other files still go into the game. Point here for its name."
        : $"{_modsWithoutPlugins.Count} enabled mods have no plugin file, so they aren't listed here. Their other files still go into the game. Point here for their names.";

    public string ModsWithoutPluginsNames => string.Join("\n", _modsWithoutPlugins);

    public IReadOnlyList<string> PluginFilters { get; } = [AllPlugins, EnabledPlugins, DisabledPlugins, ProblemPlugins];

    [ObservableProperty]
    public partial string PluginFilter { get; set; } = AllPlugins;

    partial void OnPluginFilterChanged(string value) => ApplyPluginFilter();

    [ObservableProperty]
    public partial string PluginSearch { get; set; } = "";

    partial void OnPluginSearchChanged(string value) => ApplyPluginFilter();

    public int EnabledPluginCount => _plugins.Count(p => p.Enabled);

    public int DisabledPluginCount => _plugins.Count(p => p.IsOff);

    public int PluginErrorCount => _plugins.Count(p => p.HasErrors);

    public int PluginWarningCount => _plugins.Count(p => p.HasWarnings);

    private void ShowLoadOrder(GeneratedFiles? generated, IReadOnlyList<string> modsWithoutPlugins)
    {
        // A game plugin that only gives the names in order: they're listed, without switches.
        var plugins = generated is { Plugins.Count: > 0 } ? generated.Plugins
            : (generated?.Order ?? []).Select((name, i) => new LoadOrderPlugin(name, LoadOrderPlugin.Active) { Index = $"{i:X2}", Required = true }).ToList();
        // A plugin keeps its row wherever it goes, so it stays open and picked.
        var rows = _plugins.DistinctBy(p => p.Name).ToDictionary(p => p.Name, StringComparer.Ordinal);
        _plugins.Clear();
        foreach (var plugin in plugins)
        {
            if (rows.Remove(plugin.Name, out var row))
            {
                row.Update(plugin);
            }

            _plugins.Add(row ?? new PluginRowViewModel(this, plugin));
        }

        _modsWithoutPlugins = modsWithoutPlugins;
        HasPluginOrder = CanMovePlugins && SelectedProfile is { } profile && Services.Core.HasPluginOrder(_gameId, profile.Name);
        ApplyPluginFilter();
        foreach (var name in new[] { nameof(HasModsWithoutPlugins), nameof(ModsWithoutPluginsText), nameof(ModsWithoutPluginsNames), nameof(HasLoadOrder), nameof(HasPluginOrder), nameof(CanMovePlugins), nameof(EnabledPluginCount), nameof(DisabledPluginCount), nameof(PluginErrorCount), nameof(PluginWarningCount) })
        {
            OnPropertyChanged(name);
        }
    }

    private void ApplyPluginFilter()
    {
        var search = PluginSearch.Trim();
        var wanted = _plugins.Where(p => PluginFilter switch
            {
                EnabledPlugins => p.Enabled,
                DisabledPlugins => p.IsOff,
                ProblemPlugins => p.HasProblems,
                _ => true,
            })
            .Where(p => search.Length == 0 || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || p.ModText.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!VisiblePlugins.SequenceEqual(wanted))
        {
            // Only what changed, so the list stays where it's scrolled to. The list drops moved rows from the picked ones.
            var picked = SelectedPlugins.ToList();
            var keep = wanted.ToHashSet();
            for (var i = VisiblePlugins.Count - 1; i >= 0; i--)
            {
                if (!keep.Contains(VisiblePlugins[i]))
                {
                    VisiblePlugins.RemoveAt(i);
                }
            }

            for (var i = 0; i < wanted.Count; i++)
            {
                if (i < VisiblePlugins.Count && ReferenceEquals(VisiblePlugins[i], wanted[i]))
                {
                    continue;
                }

                if (VisiblePlugins.IndexOf(wanted[i]) is >= 0 and var from)
                {
                    VisiblePlugins.RemoveAt(from);
                }

                VisiblePlugins.Insert(i, wanted[i]);
            }

            foreach (var gone in SelectedPlugins.Where(p => !keep.Contains(p)).ToList())
            {
                SelectedPlugins.Remove(gone);
            }

            foreach (var plugin in picked.Where(p => keep.Contains(p) && !SelectedPlugins.Contains(p)))
            {
                SelectedPlugins.Add(plugin);
            }
        }

        OnPropertyChanged(nameof(NoVisiblePlugins));
        OnPropertyChanged(nameof(NoPluginsText));
    }

    internal async Task SetPluginEnabledAsync(PluginRowViewModel plugin, bool enabled)
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        await Services.Jobs.Run($"{(enabled ? "Enable" : "Disable")} {plugin.Name}", (core, _, _) => core.SetPluginEnabled(_gameId, profile.Name, plugin.Name, enabled));
        await RefreshProfileAsync();
    }
}
