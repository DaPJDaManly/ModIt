| Fluent | `SystemAccentColor` (and its Light/Dark steps; ModIt makes Fluent's toggle, checkbox, radio and slider brushes from it),| Decorations | `RailDecorBrush` (the sidebar's free space), `ContentDecorBrush` (behind the pages: art in a corner, or a veil). Usually an `ImageBrush` with `Stretch="None"`, aligned to a corner. Never hit-tested, under the content |
| Window frame | `SkinDrawsWindowFrame` (True: the skin draws the title bar and frame), `WindowFrameThickness`, `WindowFrameBrush`, `TitleBarBrush`, `TitleBarInactiveBrush`, `TitleBarTextBrush`, `TitleBarShadow`, `TitleBarFontFamily`, `CaptionButton*`, `CaptionClose*`, `CaptionGlyphBrush` |
| Button states | `ButtonHoverShadow`, `ButtonPressedShadow` (if left out, the skin's own `ButtonShadow`) |
# Skins

A skin is ModIt's whole visual identity: palette, surfaces, buttons, shadows, rounding, background art and a finishing
overlay. **A skin changes paint, never layout.** No margins, paddings, sizes or fonts with other metrics: the
rendering tests fail if anything moves.

## How a skin works

- `SkinCatalog.cs` lists the skins (`SkinDefinition`: id, name, description, base variant, token file, backdrop colour).
- Each skin is a theme variant `skin:<id>` that inherits from its base (Dark or Light). Its `.axaml` dictionary overrides
  only the tokens it changes; every other token comes from the base in `Themes/Tokens.axaml`.
- `SkinCatalog.Apply` puts the dictionary in the application's `ThemeDictionaries` and switches
  `RequestedThemeVariant`, so every window, dialog, menu and popup updates at once. The desktop app's
  `SkinThemeService` saves the choice in `appearance.json`.
- The ModIt skin (`default`) has no file: it follows the Theme setting (Dark, Light, System).

## Tokens a skin can set

| Area | Keys |
|---|---|
| Window | `WindowBackgroundBrush` (a colour, a gradient or an `ImageBrush`), `SkinOverlayBrush` (drawn over everything, never hit-tested: scanlines, a tint) |
| Surfaces | `SurfaceBaseBrush`, `SurfaceRailBrush`, `SurfaceRaisedBrush`, `SurfaceOverlayBrush`, `SurfaceSunkenBrush`, `SurfaceHoverBrush`, `SurfaceSelectedBrush`, `BorderSubtleBrush`, `BorderStrongBrush` |
| Text | `TextPrimaryBrush`, `TextSecondaryBrush`, `TextTertiaryBrush`, `TextDisabledBrush`, `OnAccentBrush` |
| Accent and status | `AccentBrush`, `AccentHoverBrush`, `AccentStrongBrush`, `AccentSubtleBrush`, and any status brush in `Tokens.axaml` (`SuccessBrush`, `WarningBrush`, `DangerBrush`, their `…SubtleBrush`) |
| Buttons | `ButtonBrush`, `ButtonHoverBrush`, `ButtonPressedBrush`, `PrimaryButtonBrush`, `PrimaryButtonHoverBrush` |
| Depth and glow | `ButtonShadow`, `PrimaryButtonShadow`, `CardShadow`, `DialogShadow`, `ToastShadow` (BoxShadows: inset gloss, outer glow) |
| Shape | `ButtonCornerRadius`, `CardCornerRadius` |
| Type | `AccentFontFamily` (labels and chips), only a face with the default's metrics |
| Header | `HeroFadeBrush` (the fade under a game's title, which stays white) |
| Fluent | `SystemAccentColor` (and its Light/Dark steps), `ComboBoxDropDown*`, `MenuFlyoutPresenter*`, `ToolTip*`, `ScrollBarThumbBackgroundColor`, `ScrollBarPanningThumbBackground`, `ScrollBarThumbFill*` |

## Adding a skin

1. Copy a skin `.axaml` close to the look you want and change the colours, keeping only the keys you need.
2. Put any art in `Backgrounds/`. Decorations must never sit over text or controls in a way that hurts reading: keep them in corners and free space, or faint. It must be original or freely licensed, a JPEG of about 1920×1200 at no more than
   ~250 KB, and quiet enough under text. The built-in art comes from `scripts/skin-art`.
3. Add a `SkinDefinition` to `SkinCatalog`. Set `Backdrop` to the art's average colour behind content, which the contrast
   test uses.
4. Run the tests. `SkinTests` check that every key exists and that text contrast holds on every surface: primary ≥ 7:1,
   secondary ≥ 4.5:1, tertiary and accent ≥ 3:1, and the primary button's label. `RenderingTests` check that nothing
   moves.

`SkinCatalog.Register` adds a skin at runtime, the hook for community skin packs later. Packs would get the same checks
before they load.
