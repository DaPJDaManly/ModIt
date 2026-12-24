using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using ModIt.UI.Skins;

namespace ModIt.Desktop.ViewModels;

/// <summary>
/// One skin in Settings → Appearance: its name, description, whether it's in use, and a miniature of ModIt drawn with
/// the skin's own tokens (background art, sidebar, card, shadow, rounding, primary button, text), so the preview is the
/// skin itself rather than a picture of it.
/// </summary>
public sealed partial class SkinOptionViewModel : ObservableObject
{
    private readonly SkinDefinition _skin;

    public SkinOptionViewModel(SkinDefinition skin, bool selected, ThemeVariant themeSetting)
    {
        _skin = skin;
        IsSelected = selected;
        Refresh(themeSetting);
    }

    public string Id => _skin.Id;

    public string Name => _skin.Name;

    public string Description => _skin.Description;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial IBrush? Background { get; private set; }

    [ObservableProperty]
    public partial IBrush? Rail { get; private set; }

    [ObservableProperty]
    public partial IBrush? Card { get; private set; }

    [ObservableProperty]
    public partial IBrush? Selected { get; private set; }

    [ObservableProperty]
    public partial IBrush? Primary { get; private set; }

    [ObservableProperty]
    public partial IBrush? Accent { get; private set; }

    [ObservableProperty]
    public partial IBrush? Text { get; private set; }

    [ObservableProperty]
    public partial IBrush? Muted { get; private set; }

    [ObservableProperty]
    public partial IBrush? Overlay { get; private set; }

    [ObservableProperty]
    public partial BoxShadows CardShadow { get; private set; }

    [ObservableProperty]
    public partial CornerRadius CardRadius { get; private set; }

    [ObservableProperty]
    public partial CornerRadius ButtonRadius { get; private set; }

    /// <summary>
    /// Reads the skin's tokens again (ModIt's own look follows the Theme, so its preview changes with it). Tokens are
    /// made on first use and belong to the thread that made them, so they're only ever read on the UI thread.
    /// </summary>
    public void Refresh(ThemeVariant themeSetting)
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Refresh(themeSetting));
            return;
        }

        if (Application.Current is not { } app)
        {
            return;
        }

        IBrush? Brush(string key) => SkinCatalog.Token(app, _skin, key, themeSetting) as IBrush;
        Background = Brush("WindowBackgroundBrush");
        Rail = Brush("SurfaceRailBrush");
        Card = Brush("SurfaceRaisedBrush");
        Selected = Brush("SurfaceSelectedBrush");
        Primary = Brush("PrimaryButtonBrush");
        Accent = Brush("AccentBrush");
        Text = Brush("TextPrimaryBrush");
        Muted = Brush("TextSecondaryBrush");
        Overlay = Brush("SkinOverlayBrush");
        CardShadow = SkinCatalog.Token(app, _skin, "CardShadow", themeSetting) is BoxShadows shadow ? shadow : default;
        CardRadius = SkinCatalog.Token(app, _skin, "CardCornerRadius", themeSetting) is CornerRadius card ? card : new CornerRadius(12);
        ButtonRadius = SkinCatalog.Token(app, _skin, "ButtonCornerRadius", themeSetting) is CornerRadius button ? button : new CornerRadius(8);
    }
}
