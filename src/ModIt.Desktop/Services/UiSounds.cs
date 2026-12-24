namespace ModIt.Desktop.Services;

/// <summary>ModIt's interface sounds, all from the Neon Awakening family (Assets/sounds, original and synthesized).</summary>
public enum UiSound
{
    /// <summary>A side navigation tab was clicked.</summary>
    TabClick,

    /// <summary>One mod the user chose finished downloading and installing (never for the mods of a modlist import).</summary>
    ModDownloaded,

    /// <summary>A whole modlist finished importing.</summary>
    ModlistImported,

    /// <summary>Share Modlist or Update Modlist on a modlist itself.</summary>
    ModlistAction,

    /// <summary>The What's New window opened after an update.</summary>
    WhatsNew,
}

public interface IUiSounds
{
    void Play(UiSound sound);
}

/// <summary>No sounds (tests, and anywhere ModIt runs without its window).</summary>
public sealed class SilentUiSounds : IUiSounds
{
    public static SilentUiSounds Instance { get; } = new();

    public void Play(UiSound sound)
    {
    }
}

/// <summary>
/// Plays the interface sounds through Windows, unless turned off (Settings → Appearance → Interface sounds). Windows
/// plays one sound at a time, so while the startup sound is playing they stay quiet, except What's New, which waits
/// for it to finish.
/// </summary>
public sealed class UiSoundPlayer(string home) : IUiSounds
{
    public static readonly IReadOnlyDictionary<UiSound, string> Files = new Dictionary<UiSound, string>
    {
        [UiSound.TabClick] = "ui_tab_click.wav",
        [UiSound.ModDownloaded] = "mod_download_complete.wav",
        [UiSound.ModlistImported] = "modlist_import_complete.wav",
        [UiSound.ModlistAction] = "modlist_action_feedback.wav",
        [UiSound.WhatsNew] = "whats_new_notification.wav",
    };

    private DateTime _lastClick = DateTime.MinValue;

    public void Play(UiSound sound)
    {
        try
        {
            if (!StartupSound.Preferences(home).InterfaceSoundsOn)
            {
                return;
            }

            // One gesture can ask for the click twice (a sidebar tab, then its selection): once is enough.
            if (sound == UiSound.TabClick)
            {
                if (DateTime.UtcNow - _lastClick < ClickFeedback.Repeat)
                {
                    return;
                }

                _lastClick = DateTime.UtcNow;
            }

            var wait = StartupSound.PlayingFor();
            if (wait > TimeSpan.Zero)
            {
                if (sound != UiSound.WhatsNew)
                {
                    return; // the startup sound has the floor
                }

                _ = Task.Delay(wait).ContinueWith(_ => PlayNow(sound), TaskScheduler.Default);
                return;
            }

            PlayNow(sound);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // silence is fine
        }
    }

    private void PlayNow(UiSound sound)
    {
        try
        {
            Platform.Windows.WindowsSound.Play(StartupSound.SoundFile(home, "sounds." + Files[sound], Files[sound]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }
    }
}
