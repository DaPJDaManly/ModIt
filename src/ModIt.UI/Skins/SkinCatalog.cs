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
/// <param name="Backdrop">The colour its background reads as on average: what see-through surfaces are composited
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
        new("aero", "Frutiger Aero", "Glossy glass, sky blue and fresh green: a sunny early-2000s desktop, with bubbles.",
            ThemeVariant.Light, Skin("Aero.axaml"), Color.Parse("#BFE3F7")),
        new("synthwave", "Synthwave", "Midnight purple glass with neon pink and electric cyan over a retro sunset grid.",
            ThemeVariant.Dark, Skin("Synthwave.axaml"), Color.Parse("#170A2E")),
        new("cyberhacker", "Cyberhacker", "Phosphor green on black, a terminal glyph field and faint CRT scanlines.",
            ThemeVariant.Dark, Skin("Cyberhacker.axaml"), Color.Parse("#020703")),
        new("very-dark", "Very Dark", "Near-black, OLED-friendly and quiet: grey hierarchy, a muted accent, no glow.",
            ThemeVariant.Dark, Skin("VeryDark.axaml"), Color.Parse("#050506")),
        new("light", "Light", "Bright and clean: soft greys instead of glaring white, a clear blue accent, gentle shadows.",
            ThemeVariant.Light, Skin("Light.axaml"), Color.Parse("#F1F3F6")),
        new("kawaii", "Kawaii", "Pastel pink, lavender and baby blue, glossy candy buttons, stars, hearts and ribbons.",
            ThemeVariant.Light, Skin("Kawaii.axaml"), Color.Parse("#F3E3F8")),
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

    /// <summary>
    /// A skin's token dictionary, loaded once (empty for ModIt's own look). Its brushes belong to the UI thread, so
    /// only a load there is kept; another thread (e.g. a view model built in the background) gets a copy of its own.
    /// </summary>
    public static IResourceDictionary TokensOf(SkinDefinition skin)
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            return skin.Tokens is { } own ? (IResourceDictionary)AvaloniaXamlLoader.Load(own) : new ResourceDictionary();
        }

        lock (Skins)
        {
            if (!Loaded.TryGetValue(skin.Id, out var tokens))
            {
                tokens = skin.Tokens is { } uri ? (IResourceDictionary)AvaloniaXamlLoader.Load(uri) : new ResourceDictionary();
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
            app.Resources.ThemeDictionaries[variant] = (IThemeVariantProvider)AvaloniaXamlLoader.Load(skin.Tokens!);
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
