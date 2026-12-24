namespace ModIt.Desktop.Services;

/// <summary>
/// The click sound for selecting anything (buttons, tabs, list items, menu items, choices), as the side tabs have. It
/// plays only right after the user's own click or key press, so selections ModIt makes by itself (a page loading, a
/// list changing while someone types) stay quiet; and at most once per gesture.
/// </summary>
public sealed class ClickFeedback(IUiSounds sounds, Func<DateTime>? clock = null)
{
    /// <summary>How long after a click or key press a selection still counts as the user's.</summary>
    public static readonly TimeSpan InputWindow = TimeSpan.FromMilliseconds(400);

    /// <summary>One gesture can select several things at once (a tab and its list); one click is enough.</summary>
    public static readonly TimeSpan Repeat = TimeSpan.FromMilliseconds(90);

    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private DateTime _lastInput = DateTime.MinValue;
    private DateTime _lastPlayed = DateTime.MinValue;

    /// <summary>The user clicked, or pressed a key that selects (Enter, Space, arrows).</summary>
    public void Input() => _lastInput = _now();

    /// <summary>Something was selected or pressed: the click, when it was the user's doing.</summary>
    public void Selected()
    {
        var now = _now();
        if (now - _lastInput > InputWindow || now - _lastPlayed < Repeat)
        {
            return;
        }

        _lastPlayed = now;
        sounds.Play(UiSound.TabClick);
    }
}
