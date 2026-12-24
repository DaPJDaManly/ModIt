using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using ModIt.UI.Skins;

namespace ModIt.Desktop.Services;

/// <summary>The look the user chose, kept between runs: the skin, and the Theme ModIt's own skin follows.</summary>
public sealed record AppearancePreferences(string Skin = SkinCatalog.DefaultId, ThemeChoice Theme = ThemeChoice.Dark);

/// <summary>
/// Applies skins and the Theme to the running application (every window, dialog, menu and popup re-reads its tokens
/// at once; nothing restarts or moves) and remembers them in the data folder (appearance.json).
/// </summary>
public sealed class SkinThemeService(Application app, string home) : IThemeService
{
    private AppearancePreferences _preferences = Load(home);

    public ThemeChoice Current => _preferences.Theme;

    public string Skin => SkinCatalog.Find(_preferences.Skin).Id;

    /// <summary>Puts back the look saved last time (at startup, before the window shows).</summary>
    public void Restore() => ApplyNow();

    public void Apply(ThemeChoice theme)
    {
        _preferences = _preferences with { Theme = theme };
        Save();
        ApplyNow();
    }

    public void ApplySkin(string skinId)
    {
        _preferences = _preferences with { Skin = SkinCatalog.Find(skinId).Id };
        Save();
        ApplyNow();
    }

    public static ThemeVariant VariantOf(ThemeChoice theme) => theme switch
    {
        ThemeChoice.Light => ThemeVariant.Light,
        ThemeChoice.System => ThemeVariant.Default,
        _ => ThemeVariant.Dark,
    };

    private void ApplyNow() => SkinCatalog.Apply(app, SkinCatalog.Find(_preferences.Skin), VariantOf(_preferences.Theme));

    private static string FileIn(string home) => Path.Combine(home, "appearance.json");

    public static AppearancePreferences Load(string home)
    {
        try
        {
            return File.Exists(FileIn(home)) ? JsonSerializer.Deserialize<AppearancePreferences>(File.ReadAllText(FileIn(home))) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(home);
            var temp = FileIn(home) + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_preferences));
            File.Move(temp, FileIn(home), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the look still changes now; it just won't be remembered
        }
    }
}
