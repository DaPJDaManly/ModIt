using System.Reflection;
using System.Text.Json;

namespace ModIt.Desktop.Services;

/// <summary>
/// ModIt's sound settings (Settings → Appearance), all on by default: Sound effects turns every sound off at once; the
/// startup sound and the interface sounds can also be turned off on their own.
/// </summary>
public sealed record SoundPreferences(bool PlayAtStart = true, bool InterfaceSounds = true, bool Enabled = true)
{
    public bool StartupSoundOn => Enabled && PlayAtStart;

    public bool InterfaceSoundsOn => Enabled && InterfaceSounds;
}

/// <summary>
/// ModIt's startup sound ("Neon Awakening", an original synthesized sound in Assets/startup.wav), played once when the
/// startup identity draws its first frame (StartupSplash, which times itself on it), and the shared plumbing of ModIt's sounds: each built-in sound is copied into the data folder
/// (sounds\), so Windows can play it from a file.
/// </summary>
public static class StartupSound
{
    private const string StartupResource = "startup.wav";
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(4.0);
    private static DateTime? _startedAt;

    private static string PreferencesFile(string home) => Path.Combine(home, "sounds.json");

    public static SoundPreferences Preferences(string home)
    {
        try
        {
            return File.Exists(PreferencesFile(home)) ? JsonSerializer.Deserialize<SoundPreferences>(File.ReadAllText(PreferencesFile(home))) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new();
        }
    }

    public static void Save(string home, SoundPreferences preferences)
    {
        var temp = PreferencesFile(home) + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(preferences));
        File.Move(temp, PreferencesFile(home), overwrite: true);
    }

    /// <summary>A built-in sound's bytes ("startup.wav", or "sounds.&lt;file&gt;" for the interface sounds).</summary>
    public static byte[] Bytes(string resource = StartupResource)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ModIt.Desktop." + resource)
                           ?? throw new InvalidOperationException($"The sound '{resource}' isn't built into ModIt.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>A built-in sound as a file in the data folder (written when missing or different, e.g. after an update).</summary>
    public static string SoundFile(string home, string resource = StartupResource, string fileName = "startup.wav")
    {
        var path = Path.Combine(home, "sounds", fileName);
        var bytes = Bytes(resource);
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }

        return path;
    }

    /// <summary>How much longer the startup sound plays (zero when it isn't playing).</summary>
    public static TimeSpan PlayingFor() =>
        _startedAt is { } at && DateTime.UtcNow - at < Length ? Length - (DateTime.UtcNow - at) : TimeSpan.Zero;

    /// <summary>Plays it, unless turned off. Never fails ModIt's start: no sound device or a locked file just means silence.</summary>
    public static void PlayIfOn(string home)
    {
        try
        {
            if (Preferences(home).StartupSoundOn && Platform.Windows.WindowsSound.Play(SoundFile(home)))
            {
                _startedAt = DateTime.UtcNow;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // silence is fine
        }
    }

    /// <summary>Plays it now, whatever the setting (Settings → Appearance → Play).</summary>
    public static void Preview(string home)
    {
        try
        {
            Platform.Windows.WindowsSound.Play(SoundFile(home));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }
    }
}
