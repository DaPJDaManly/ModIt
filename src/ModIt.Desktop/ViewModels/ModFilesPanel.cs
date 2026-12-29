using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>One file of a mod in the files panel.</summary>
public sealed partial class ModFileViewModel(SiteFile file, bool canInstall) : ObservableObject
{
    public SiteFile File => file;

    public string Name => file.Name;

    /// <summary>Version, size and date, as far as the site gives them.</summary>
    public string Details => string.Join(" · ", new[]
    {
        file.DisplayVersion is { } v ? $"Version {v}" : null,
        file.Size is { } size ? JobItem.Bytes(size) : null,
        file.Uploaded is { } at ? $"{at.ToLocalTime():d MMM yyyy}" : null,
    }.OfType<string>());

    public string? Description => file.Description;

    public bool HasDescription => file.Description is not null;

    public bool HasPage => file.PageUrl is not null;

    public string InstallTip => file.Separate ? "Add this file to the modlist, next to the mod's main file" : "Add this file to the modlist";

    /// <summary>This very file is in the selected modlist.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstall))]
    public partial bool Installed { get; set; }

    public bool ShowInstall => canInstall && !Installed;
}

/// <summary>A kind of file as the site names it (e.g. "Main files") and its files.</summary>
public sealed record ModFileGroup(string Title, IReadOnlyList<ModFileViewModel> Files)
{
    public string Count => Files.Count == 1 ? "1 file" : $"{Files.Count} files";
}

/// <summary>The files panel: every file on a mod's page, by kind, with the chosen ones installed from there.</summary>
public sealed partial class ModFilesPanel : ObservableObject
{
    public const string AllKinds = "All files";

    private readonly List<ModFileGroup> _all;

    public ModFilesPanel(string name, ModSourceInfo source, IReadOnlyList<SiteFile> files)
    {
        Name = name;
        Source = source;
        _all = files.GroupBy(f => f.Category).Select(g => new ModFileGroup(g.Key, g.Select(f => new ModFileViewModel(f, !source.BrowseOnly)).ToList())).ToList();
        Kinds = [AllKinds, .. _all.Select(g => g.Title)];
        SelectedKind = AllKinds;
    }

    public string Name { get; }

    public ModSourceInfo Source { get; }

    public string Title => $"Files of {Name}";

    /// <summary>What can be done here, when installing isn't possible yet.</summary>
    public string? Note => !Source.BrowseOnly ? null
        : Source.MissingSetting is { } setting
            ? $"To install files from here, save your {setting} for {Source.DisplayName} on the Plugins page. Until then, open a file on the site to download it."
            : $"Open a file on {Source.DisplayName} to download it.";

    public bool HasNote => Note is not null;

    public bool IsEmpty => _all.Count == 0;

    public IReadOnlyList<string> Kinds { get; }

    [ObservableProperty]
    public partial string? SelectedKind { get; set; }

    public ObservableCollection<ModFileGroup> Groups { get; } = [];

    public IEnumerable<ModFileViewModel> Files => _all.SelectMany(g => g.Files);

    partial void OnSelectedKindChanged(string? value)
    {
        Groups.Clear();
        foreach (var g in _all.Where(g => value is null or AllKinds || g.Title == value))
        {
            Groups.Add(g);
        }
    }

    /// <summary>Marks the files that are in the modlist (by mod name and version).</summary>
    public void Mark(IEnumerable<(string Name, string Version)> inModlist)
    {
        var rows = inModlist.Select(m => (m.Name.ToUpperInvariant(), m.Version)).ToHashSet();
        foreach (var f in Files)
        {
            f.Installed = rows.Contains((f.File.PackageId.ToUpperInvariant(), f.File.Version))
                          || (f.File.SeparateId is { } id && rows.Contains((id.ToUpperInvariant(), f.File.Version)));
        }
    }
}

public sealed partial class GameWorkspaceViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewingFiles))]
    public partial ModFilesPanel? FilesPanel { get; set; }

    public bool IsViewingFiles => FilesPanel is not null;

    /// <summary>Lists every file on a mod's page (main, optional, miscellaneous…) to look through and install from.</summary>
    [RelayCommand]
    private Task ShowFiles(BrowseItemViewModel item) => OpenFilesAsync(item, item.SourcePluginId ?? _source?.PluginId);

    [RelayCommand]
    private Task ShowModFiles(ModRowViewModel mod) => mod.Info is { } info ? OpenFilesAsync(info, info.SourcePluginId) : Task.CompletedTask;

    private bool ListsFiles(string? sourcePluginId) => _allSources.Any(s => s.PluginId == sourcePluginId && s.ListsFiles);

    private async Task OpenFilesAsync(BrowseItemViewModel item, string? sourcePluginId)
    {
        if (_allSources.FirstOrDefault(s => s.PluginId == sourcePluginId && s.ListsFiles) is not { } source)
        {
            return;
        }

        var listed = await Services.Jobs.Run($"List files of {item.Name}", (core, _, ct) => core.PackageFiles(_gameId, source.PluginId, item.PackageId, ct));
        if (listed.Succeeded && listed.Value is { } files)
        {
            var panel = new ModFilesPanel(item.Name, source, files);
            panel.Mark(Mods.Select(m => (m.Name, m.Version)));
            FilesPanel = panel;
        }
    }

    [RelayCommand]
    private void CloseFiles() => FilesPanel = null;

    /// <summary>Esc: closes whichever panel is open over the page.</summary>
    [RelayCommand]
    private void CloseOverlay()
    {
        ClosePictures();
        CloseFiles();
        CloseRequirements();
        CloseCrashLog();
        IsFiltering = false;
    }

    [RelayCommand]
    private static void OpenFilePage(ModFileViewModel file) => OpenHttps(file.File.PageUrl);

    /// <summary>
    /// Installs one file. Extra files (optional, miscellaneous…) become mods of their own next to the main file. Another
    /// main file asks first whether it replaces the one in the modlist, unless it's another version of the same file.
    /// </summary>
    [RelayCommand]
    private async Task InstallFile(ModFileViewModel file)
    {
        if (FilesPanel is not { } panel)
        {
            return;
        }

        var packageId = file.File.PackageId;
        if (file.File is { Separate: true, SeparateId: { } own })
        {
            packageId = own;
        }
        else if (file.File.SeparateId is { } separate
                 && Mods.FirstOrDefault(m => string.Equals(m.Name, packageId, StringComparison.OrdinalIgnoreCase)) is { } there
                 && panel.Files.FirstOrDefault(f => f.File.Version == there.Version) is { } current && current.Name != file.Name)
        {
            var pick = await Services.Dialogs.ChooseAsync($"Install {file.Name}",
                $"The modlist already has \"{current.Name}\" from {panel.Name}. Some mods are split into several files that are all needed; others offer different versions to choose from. The mod's page says which.",
                ["Keep both", $"Replace \"{current.Name}\""]);
            if (pick is not int choice)
            {
                return;
            }

            packageId = choice == 0 ? separate : packageId;
        }

        if (await InstallFromSiteAsync(file.Name, panel.Source, packageId, file.File.Version, IsBrowse ? BrowseContent : null))
        {
            panel.Mark(Mods.Select(m => (m.Name, m.Version)));
        }
    }
}
