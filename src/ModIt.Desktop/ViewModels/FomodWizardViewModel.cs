using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Installation.Fomod;

namespace ModIt.Desktop.ViewModels;

/// <summary>
/// A FOMOD installer as a wizard: one step at a time (steps show or hide by earlier choices), its groups of options as
/// radio buttons or checkboxes, and the chosen option's description and picture. Install finishes with the choices in the
/// session; Cancel installs nothing.
/// </summary>
public sealed partial class FomodWizardViewModel : ObservableObject
{
    private readonly FomodSession _session;
    private readonly Func<string, string?> _imagePath;
    private readonly Stack<int> _history = new();
    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FomodWizardViewModel(FomodSession session, Func<string, string?> imagePath)
    {
        _session = session;
        _imagePath = imagePath;
        ModuleName = session.Config.ModuleName;
        ModuleImage = session.Config.ModuleImage is { } image ? imagePath(image) : null;
        var first = session.VisibleSteps();
        Show(first.Count > 0 ? first[0] : 0);
    }

    public string ModuleName { get; }

    public string? ModuleImage { get; }

    public Task<bool> Result => _result.Task;

    public ObservableCollection<FomodGroupViewModel> Groups { get; } = [];

    [ObservableProperty]
    public partial int Step { get; private set; }

    [ObservableProperty]
    public partial string StepTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string StepCaption { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; private set; }

    public bool HasProblem => Problem is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextText))]
    public partial bool IsLastStep { get; private set; }

    public string NextText => IsLastStep ? "Install" : "Next";

    [ObservableProperty]
    public partial bool CanGoBack { get; private set; }

    /// <summary>The option whose description and picture are shown (the last one changed, else the first chosen).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHighlight), nameof(PreviewImage), nameof(HasPreviewImage))]
    public partial FomodOptionViewModel? Highlight { get; set; }

    public bool HasHighlight => Highlight is not null;

    public string? PreviewImage => Highlight?.ImagePath ?? ModuleImage;

    public bool HasPreviewImage => PreviewImage is not null;

    private void Show(int step)
    {
        Step = step;
        Problem = null;
        Groups.Clear();
        if (step >= _session.Config.Steps.Count)
        {
            StepTitle = ModuleName;
            StepCaption = "";
            IsLastStep = true;
            return;
        }

        _session.UseDefaults(step);
        var config = _session.Config.Steps[step];
        StepTitle = config.Name;
        for (var g = 0; g < config.Groups.Count; g++)
        {
            Groups.Add(new FomodGroupViewModel(this, step, g, config.Groups[g]));
        }

        Refresh();
        Highlight = Groups.SelectMany(g => g.Options).FirstOrDefault(o => o.IsChosen) ?? Groups.SelectMany(g => g.Options).FirstOrDefault();
        CanGoBack = _history.Count > 0;
    }

    /// <summary>Puts every option of the step back in line with the session (choosing one may clear others; later steps may appear).</summary>
    internal void Refresh()
    {
        foreach (var option in Groups.SelectMany(g => g.Options))
        {
            option.Update();
        }

        var visible = _session.VisibleSteps();
        var position = visible.ToList().IndexOf(Step);
        IsLastStep = position < 0 || position == visible.Count - 1;
        StepCaption = visible.Count > 1 && position >= 0 ? $"Step {position + 1} of {visible.Count}" : "";
        Problem = null;
    }

    internal FomodSession Session => _session;

    internal string? ImageOf(string? path) => path is null ? null : _imagePath(path);

    [RelayCommand]
    private void Next()
    {
        if (Step < _session.Config.Steps.Count && _session.Problem(Step) is { } problem)
        {
            Problem = problem;
            return;
        }

        var next = _session.VisibleSteps().FirstOrDefault(s => s > Step, -1);
        if (next < 0)
        {
            _result.TrySetResult(true);
            return;
        }

        _history.Push(Step);
        Show(next);
    }

    [RelayCommand]
    private void Back()
    {
        if (_history.Count > 0)
        {
            Show(_history.Pop());
        }
    }

    [RelayCommand]
    public void Cancel() => _result.TrySetResult(false);
}

public sealed class FomodGroupViewModel
{
    public FomodGroupViewModel(FomodWizardViewModel wizard, int step, int group, FomodGroup config)
    {
        Name = config.Name;
        Hint = config.Type switch
        {
            FomodGroupType.SelectExactlyOne => "Choose one",
            FomodGroupType.SelectAtMostOne => "Choose one or none",
            FomodGroupType.SelectAtLeastOne => "Choose one or more",
            FomodGroupType.SelectAll => "All of these are installed",
            _ => "Choose any",
        };
        IsSingle = config.Type is FomodGroupType.SelectExactlyOne or FomodGroupType.SelectAtMostOne;
        RadioGroup = $"fomod-{step}-{group}";
        Options = config.Options.Select((o, i) => new FomodOptionViewModel(wizard, this, step, group, i, o)).ToList();
    }

    public string Name { get; }

    public string Hint { get; }

    /// <summary>Radio buttons (one at most) rather than checkboxes.</summary>
    public bool IsSingle { get; }

    public string RadioGroup { get; }

    public IReadOnlyList<FomodOptionViewModel> Options { get; }
}

public sealed partial class FomodOptionViewModel : ObservableObject
{
    private readonly FomodWizardViewModel _wizard;
    private readonly int _step;
    private readonly int _group;
    private readonly int _option;
    private bool _updating;

    public FomodOptionViewModel(FomodWizardViewModel wizard, FomodGroupViewModel group, int step, int groupIndex, int option, FomodOption config)
    {
        _wizard = wizard;
        Group = group;
        _step = step;
        _group = groupIndex;
        _option = option;
        Name = config.Name;
        Description = config.Description.Length > 0 ? config.Description : "No description.";
        ImagePath = wizard.ImageOf(config.Image);
    }

    public FomodGroupViewModel Group { get; }

    public string Name { get; }

    public string Description { get; }

    public string? ImagePath { get; }

    public bool IsSingle => Group.IsSingle;

    public bool IsMultiple => !Group.IsSingle;

    public string RadioGroup => Group.RadioGroup;

    [ObservableProperty]
    public partial bool IsChosen { get; set; }

    [ObservableProperty]
    public partial bool CanChange { get; private set; }

    /// <summary>"Recommended", "Required" or "Not usable", when the installer says so.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLabel))]
    public partial string? Label { get; private set; }

    public bool HasLabel => Label is not null;

    partial void OnIsChosenChanged(bool value)
    {
        if (_updating)
        {
            return;
        }

        _wizard.Session.Choose(_step, _group, _option, value);
        _wizard.Highlight = this;
        _wizard.Refresh();
    }

    internal void Update()
    {
        _updating = true;
        try
        {
            IsChosen = _wizard.Session.Chosen(_step, _group).Contains(_option);
            CanChange = _wizard.Session.CanChange(_step, _group, _option);
            Label = _wizard.Session.TypeOf(_step, _group, _option) switch
            {
                FomodOptionType.Recommended => "Recommended",
                FomodOptionType.Required => "Required",
                FomodOptionType.NotUsable => "Not usable",
                _ => null,
            };
        }
        finally
        {
            _updating = false;
        }
    }

    [RelayCommand]
    private void Preview() => _wizard.Highlight = this;
}
