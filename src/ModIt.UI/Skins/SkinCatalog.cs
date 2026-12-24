using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;

namespace ModIt.UI.Skins;

/// <summary>
/// A skin: a complete visual identity for ModIt (palette, surfaces, buttons, shadows, rounding, accent type, background
/// art, finishing overlay) that changes nothing about layout or behaviour. It's a theme variant: its token dictionary
/// overrides the design tokens (Themes/Tokens.axaml) and anything it leaves out comes from its base, Dark or Light.
/// </summary>
/// <param name="Id">Stable id, saved in the user's settings (letters, digits, '-').</param>
/// <param name="Name">What the skin picker calls it.</param>
/// <param name="Description">One sentence for the picker.</param>
/// <param name="Base">The variant it builds on (Dark or Light): Fluent's own controls and any token it doesn't set.</param>
/// <param name="Tokens">Its token dictionary (an AXAML ResourceDictionary); null for ModIt's own look.</param>
/// <param name="Backdrop">The colour its background reads as at its least helpful for text: what see-through surfaces are composited
/// over when contrast is checked.</param>
public sealed record SkinDefinition(string Id, string Name, string Description, ThemeVariant Base, Uri? Tokens, Color Backdrop)
{
    /// <summary>ModIt's own look follows the Theme setting (Dark, Light, System) instead of fixing a base.</summary>
    public bool FollowsThemeSetting => Tokens is null;
}

/// <summary>
/// The skins ModIt knows, and applying one at runtime (no restart, no layout change). Built-in skins are listed here;
/// <see cref="Register"/> adds more (e.g. a skin pack later) without changing anything else.
/// </summary>
public static class SkinCatalog
{
    public const string DefaultId = "default";

    private static Uri Skin(string file) => new($"avares://ModIt.UI/Skins/{file}");

    private static readonly List<SkinDefinition> Skins =
    [
        new(DefaultId, "ModIt", "The standard look: calm charcoal (or light) surfaces with one restrained indigo accent.",
            ThemeVariant.Dark, null, Color.Parse("#16181D")),
        new("aero", "Frutiger Aero", "An XP blue title bar and silver frame over glossy glass, sunlit hills, bubbles and fish.",
            ThemeVariant.Light, Skin("Aero.axaml"), Color.Parse("#1F6FE0")),
        new("synthwave", "Synthwave", "Solid midnight glass, neon pink and cyan, over a frosted retro sunset grid.",
            ThemeVariant.Dark, Skin("Synthwave.axaml"), Color.Parse("#7A2A6A")),
        new("cyberhacker", "Cyberhacker", "A green phosphor mainframe: circuits, readouts, hex dumps and CRT scanlines.",
            ThemeVariant.Dark, Skin("Cyberhacker.axaml"), Color.Parse("#020703")),
        new("very-dark", "Very Dark", "Near-black, OLED-friendly and quiet: grey hierarchy, a muted accent, no glow.",
            ThemeVariant.Dark, Skin("VeryDark.axaml"), Color.Parse("#050506")),
        new("light", "Light", "Bright and clean: soft greys instead of glaring white, a clear blue accent, gentle shadows.",
            ThemeVariant.Light, Skin("Light.axaml"), Color.Parse("#F1F3F6")),
        new("kawaii", "Kawaii", "A pastel stationery world full of little chibi girls, kittens, bunnies and doodles.",
            ThemeVariant.Light, Skin("Kawaii.axaml"), Color.Parse("#FCEFF5")),
    ];

    private static readonly Dictionary<string, ThemeVariant> Variants = [];
    private static readonly Dictionary<string, IResourceDictionary> Loaded = [];

    public static IReadOnlyList<SkinDefinition> All => Skins;

    /// <summary>The skin with this id, else ModIt's own (an unknown id, e.g. from a removed skin pack, falls back safely).</summary>
    public static SkinDefinition Find(string? id) =>
        Skins.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Skins[0];

    /// <summary>Adds a skin (or replaces one with the same id). For skin packs; the built-in ones are listed above.</summary>
    public static void Register(SkinDefinition skin)
    {
        lock (Skins)
        {
            Skins.RemoveAll(s => s.Id == skin.Id);
            Skins.Add(skin);
            Variants.Remove(skin.Id);
            Loaded.Remove(skin.Id);
        }
    }

    /// <summary>The theme variant a skin is applied as (ModIt's own look uses the Theme setting's variant instead).</summary>
    public static ThemeVariant VariantOf(SkinDefinition skin)
    {
        lock (Skins)
        {
            if (!Variants.TryGetValue(skin.Id, out var variant))
            {
                Variants[skin.Id] = variant = new ThemeVariant("skin:" + skin.Id, skin.Base);
            }

            return variant;
        }
    }

    /// <summary>Tokens that, when a skin leaves them out, are the same as another of its own (not its base's).</summary>
    private static readonly (string Key, string SameAs)[] Derived =
    [
        ("ButtonHoverShadow", "ButtonShadow"),
        ("ButtonPressedShadow", "ButtonShadow"),
        ("SplashGlowBrush", "AccentBrush"),
        ("SplashSecondaryGlowBrush", "AccentBrush"),
    ];

    /// <summary>Loads a skin's dictionary and completes its derived tokens.</summary>
    private static IResourceDictionary Load(SkinDefinition skin)
    {
        if (skin.Tokens is not { } uri)
        {
            return new ResourceDictionary();
        }

        var tokens = (IResourceDictionary)AvaloniaXamlLoader.Load(uri);
        foreach (var (key, sameAs) in Derived)
        {
            if (!tokens.ContainsKey(key) && tokens.TryGetValue(sameAs, out var value))
            {
                tokens[key] = value;
            }
        }

        AccentBrushes(tokens);
        return tokens;
    }

    /// <summary>
    /// Fluent makes its accent brushes (toggles, checkboxes, radio buttons, sliders, focused text boxes) once, from
    /// the accent colour it loaded with, so a skin's SystemAccentColor alone wouldn't reach them: they're made here from
    /// the skin's accent (pointer-over from its Light1 step, pressed from its Dark1), unless the skin sets them itself.
    /// </summary>
    private static void AccentBrushes(IResourceDictionary tokens)
    {
        if (!tokens.TryGetValue("SystemAccentColor", out var value) || value is not Color accent)
        {
            return;
        }

        var light = tokens.TryGetValue("SystemAccentColorLight1", out var l) && l is Color lc ? lc : accent;
        var dark = tokens.TryGetValue("SystemAccentColorDark1", out var d) && d is Color dc ? dc : accent;
        void Set(Color color, params string[] keys)
        {
            foreach (var key in keys)
            {
                if (!tokens.ContainsKey(key))
                {
                    tokens[key] = new SolidColorBrush(color);
                }
            }
        }

        Set(accent, "SystemControlHighlightAccentBrush", "SystemControlBackgroundAccentBrush", "SystemControlForegroundAccentBrush",
            "SystemControlHighlightAltAccentBrush", "ToggleSwitchFillOn", "ToggleSwitchStrokeOn", "CheckBoxCheckBackgroundFillChecked",
            "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke", "SliderTrackValueFill", "SliderThumbBackground",
            "TextControlBorderBrushFocused");
        Set(light, "ToggleSwitchFillOnPointerOver", "ToggleSwitchStrokeOnPointerOver", "CheckBoxCheckBackgroundFillCheckedPointerOver",
            "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "RadioButtonOuterEllipseCheckedFillPointerOver",
            "RadioButtonOuterEllipseCheckedStrokePointerOver", "SliderTrackValueFillPointerOver");
        Set(dark, "ToggleSwitchFillOnPressed", "ToggleSwitchStrokeOnPressed", "CheckBoxCheckBackgroundFillCheckedPressed",
            "CheckBoxCheckBackgroundStrokeCheckedPressed");
    }

    /// <summary>
    /// A skin's token dictionary, loaded once (empty for ModIt's own look). Its brushes belong to the UI thread, so
    /// only a load there is kept; another thread (e.g. a view model built in the background) gets a copy of its own.
    /// </summary>
    public static IResourceDictionary TokensOf(SkinDefinition skin)
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            return Load(skin);
        }

        lock (Skins)
        {
            if (!Loaded.TryGetValue(skin.Id, out var tokens))
            {
                tokens = Load(skin);
                Loaded[skin.Id] = tokens;
            }

            return tokens;
        }
    }

    /// <summary>
    /// Applies a skin to the whole application at once: every window, dialog, menu and popup re-reads its tokens. Only
    /// colours, brushes, shadows, rounding and the accent font change, so nothing moves.
    /// </summary>
    /// <param name="themeSetting">The Theme setting's variant (Dark, Light or Default), used by ModIt's own look.</param>
    public static void Apply(Application app, SkinDefinition skin, ThemeVariant themeSetting)
    {
        if (skin.FollowsThemeSetting)
        {
            app.RequestedThemeVariant = themeSetting;
            return;
        }

        var variant = VariantOf(skin);
        if (!app.Resources.ThemeDictionaries.ContainsKey(variant))
        {
            // A dictionary of its own: a dictionary has one owner, and the cached one serves previews.
            app.Resources.ThemeDictionaries[variant] = (IThemeVariantProvider)Load(skin);
        }

        app.RequestedThemeVariant = variant;
    }

    /// <summary>
    /// A token as the skin defines it, else as its base variant does (for previews of skins not applied). Null when the
    /// key is unknown.
    /// </summary>
    public static object? Token(Application app, SkinDefinition skin, string key, ThemeVariant? themeSetting = null)
    {
        if (!skin.FollowsThemeSetting && TokensOf(skin).TryGetResource(key, VariantOf(skin), out var own))
        {
            return own;
        }

        var baseVariant = skin.FollowsThemeSetting ? Resolve(themeSetting ?? skin.Base) : skin.Base;
        return app.TryGetResource(key, baseVariant, out var inherited) ? inherited : null;
    }

    /// <summary>"Default" (follow Windows) as the variant Windows uses now.</summary>
    private static ThemeVariant Resolve(ThemeVariant variant) =>
        variant == ThemeVariant.Default ? Application.Current?.ActualThemeVariant ?? ThemeVariant.Dark : variant;
}
