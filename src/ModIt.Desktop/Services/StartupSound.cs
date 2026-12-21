using System.Reflection;
using System.Text.Json;

namespace ModIt.Desktop.Services;

/// <summary>Whether ModIt plays its startup sound (on by default; Settings → Appearance).</summary>
public sealed record SoundPreferences(bool PlayAtStart = true);

/// <summary>
/// ModIt's startup sound ("Neon Awakening", an original synthesized sound in Assets/startup.wav), played once when the
/// window opens. It's copied from the app into the data folder the first time, so Windows can play it from a file.
/// </summary>
public static class StartupSound
{
    private const string Resource = "ModIt.Desktop.startup.wav";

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

    /// <summary>The sound's bytes as built into ModIt.</summary>
    public static byte[] Bytes()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource)
                           ?? throw new InvalidOperationException("The startup sound isn't built into ModIt.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>The sound as a file in the data folder (written when missing or different, e.g. after an update).</summary>
    public static string SoundFile(string home)
    {
        var path = Path.Combine(home, "sounds", "startup.wav");
        var bytes = Bytes();
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }

        return path;
    }

    /// <summary>Plays it, unless turned off. Never fails ModIt's start: no sound device or a locked file just means silence.</summary>
    public static void PlayIfOn(string home)
    {
        try
        {
            if (Preferences(home).PlayAtStart)
            {
                Platform.Windows.WindowsSound.Play(SoundFile(home));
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
