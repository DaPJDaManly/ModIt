using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;

namespace ModIt.Desktop.ViewModels;

/// <summary>Upload Files recommends a version, from the last one uploaded with the same name.</summary>
public sealed partial class UploadViewModel
{
    private CancellationTokenSource? _lookup;
    private bool _readAgain = true;

    /// <summary>The version ModIt filled in, or one that's been uploaded: it may be replaced. What the user or the file says isn't.</summary>
    private string? _replaceable;

    /// <summary>The newest version uploaded under the name in the form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionAdvice), nameof(HasVersionAdvice), nameof(CanUseRecommended))]
    public partial string? LastUploaded { get; private set; }

    /// <summary>The source's id for what was uploaded under that name.</summary>
    private string? _lastPackageId;

    /// <summary>An update takes the place of the earlier versions, so the repository doesn't fill up (on by default).</summary>
    [ObservableProperty]
    public partial bool RemoveEarlier { get; set; } = true;

    public string RemoveEarlierText => SelectedRepository is { } repo ? $"Remove earlier versions from {repo.Name}" : "Remove earlier versions";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionAdvice), nameof(CanUseRecommended), nameof(UseRecommendedText))]
    public partial string? RecommendedVersion { get; private set; }

    private bool IsHigher => LastUploaded is { } last && LooseVersion.Newer(last, Version) is not null;

    public bool HasVersionAdvice => LastUploaded is not null;

    public string VersionAdvice => LastUploaded is not { } last ? ""
        : IsHigher || Version.Trim().Length == 0 ? $"Last uploaded: {last}"
        : $"Last uploaded: {last}. Friends only get the update if its version is higher.";

    public bool CanUseRecommended => RecommendedVersion is not null && LastUploaded is not null && !IsHigher;

    public string UseRecommendedText => $"Use {RecommendedVersion}";

    [RelayCommand]
    private void UseRecommended() => FillVersion(RecommendedVersion);

    partial void OnVersionChanged(string value)
    {
        OnPropertyChanged(nameof(VersionAdvice));
        OnPropertyChanged(nameof(CanUseRecommended));
    }

    partial void OnModNameChanged(string value) => LookUpLastVersion();

    partial void OnSelectedFileTypeChanged(GameFileType? value) => LookUpLastVersion();

    private void FillVersion(string? version)
    {
        _replaceable = version;
        Version = version ?? "";
    }

    /// <summary>Finds the last version uploaded under the form's name, shortly after it stops changing.</summary>
    private async void LookUpLastVersion()
    {
        _lookup?.Cancel();
        var lookup = _lookup = new CancellationTokenSource();
        LastUploaded = null;
        _lastPackageId = null;
        RecommendedVersion = null;
        var (source, game, name) = (_pluginId, SelectedGame?.GameKey, ModName.Trim());
        var type = SelectedFileType is { } kind && !ReferenceEquals(kind, ModsOnly) ? kind.Id : null;
        SourcePackage? found = null;
        try
        {
            if (source is not null && game is not null && name.Length > 0)
            {
                await Task.Delay(400, lookup.Token);
                var fresh = _readAgain;
                found = await Task.Run(() => Services.Core.Sources.LastUpload(source, game, name, type, fresh, lookup.Token), lookup.Token);
                _readAgain = false;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ModItException)
        {
            // It can't be looked up now (e.g. offline). Uploading still refuses a version that's there already.
        }

        if (lookup.IsCancellationRequested)
        {
            return; // the form changed meanwhile
        }

        var last = found?.LatestVersion.Trim();
        _lastPackageId = found?.PackageId;
        RecommendedVersion = last is null ? null : UploadVersions.Next(last);
        LastUploaded = last;
        if (Version.Trim().Length == 0 || Version == _replaceable)
        {
            FillVersion(RecommendedVersion);
        }
    }
}
