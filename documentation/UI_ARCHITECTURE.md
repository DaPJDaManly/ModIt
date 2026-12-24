# UI Architecture

> Status: Design. No UI exists yet.

## 1. Requirements recap

- One consistent shell (branding, navigation, accessibility) with **game-specific management environments** inside it.
- Plugins, including third-party ones running out of process, must be able to contribute dashboards, navigation sections, management screens, config panels, install wizards, diagnostics, launch options, and specialized visuals. They do it **without injecting executable code** into the app.
- Must scale to Skyrim-sized data (thousands of rows, live filtering, drag reordering).
- Dark, modern, polished, smooth, and accessible.

## 2. Layers

```
┌──────────────────────────────── Shell (ModIt.Desktop) ────────────────────────────────┐
│ Left rail: Home · My Games · Downloads · Upload Files · Plugins · Community · Settings     │
│ Top bar: search (global), job/progress indicator, notifications, account (optional)    │
│ ┌──────────────────────────── Content host ──────────────────────────────────────────┐ │
│ │  Built-in pages (Home, Library, Downloads…)    OR    Game Workspace                │ │
│ │                                                       ├─ Workspace header (art,     │ │
│ │                                                       │   install, profile picker,  │ │
│ │                                                       │   Launch button, status)    │ │
│ │                                                       ├─ Section nav (plugin-defined)│ │
│ │                                                       └─ Section content            │ │
│ │                                                           (built-in or declarative) │ │
│ └────────────────────────────────────────────────────────────────────────────────────┘ │
└─────────────────────────────────────────────────────────────────────────────────────────┘
```

1. **Design system (`ModIt.UI`):** tokens, theme, and controls. No app logic.
2. **Shell and built-in pages (`ModIt.Desktop`):** MVVM with CommunityToolkit.Mvvm. Pages depend only on `ModIt.Core` service interfaces.
3. **Declarative view renderer:** turns plugin UI documents into design-system controls.
4. **Game workspace framework:** the frame each game lives in. Its sections come from the game plugin, or from the default workspace if the plugin provides none.

## 3. Design system

### 3.1 Tokens

Defined once in `ModIt.UI/Themes/Tokens.axaml`. Plugins can only reference tokens, never raw colors.

| Group | Examples |
|---|---|
| Color (semantic) | `surface.base`, `surface.raised`, `surface.overlay`, `text.primary/secondary/disabled`, `accent`, `success`, `warning`, `danger`, `info`, `border.subtle` |
| Game accent | `accent.game`: each game workspace can set one accent color (from the plugin manifest, contrast-checked by the host; a non-compliant color is adjusted automatically) |
| Typography | Inter (OFL) or the system UI font; scale `display / title / heading / body / caption / mono` |
| Spacing | 4-px grid: `space.1` (4) … `space.8` (48) |
| Radius, elevation, motion | `radius.s/m/l`; `elevation.1–3`; `motion.fast (120ms) / normal (200ms) / slow (320ms)` with standard easing; all motion respects the OS "reduce animations" setting |

Themes: **Dark (default)**, Light, and High Contrast (which follows the Windows contrast themes). Theme switching is live.

**Skins** (`ModIt.UI/Skins`, see its README) sit on top: each is a custom theme variant (`skin:<id>`) built on Dark or
Light, whose dictionary overrides only the tokens it changes (surfaces, text, accents, button fills and hover/pressed
states, shadows and glow as BoxShadows, gradients, corner radii, background art, a finishing overlay, Fluent's popup,
menu, tooltip and scrollbar keys). Everything else comes from the base. Skins change paint only, never layout: no
margins, sizes or fonts with other metrics. `SkinThemeService` applies a skin to the whole application at runtime and
saves it in `appearance.json`. Tests check that every key a skin sets exists, that text meets contrast minimums on every
surface, and that every page lays out identically under every skin.

The **startup identity** (`StartupSplash`, timed by `StartupChoreography`) covers the window once at start: it plays the
startup sound on its first frame and computes every frame from the time since, on the sound's measured beats (the
plucks, the bell, the last chord), so picture and sound can't drift. It hands over once ModIt has loaded (or after
10 s regardless), a click or key skips it, any error ends it, and it then removes itself; What's New and offers wait
for it. Its light comes from the skin (`SplashGlowBrush`, `SplashSecondaryGlowBrush`, `SplashSparkles`); the icon and
the name never change.

A skin may also paint **decoration layers** (`RailDecorBrush` in the sidebar's free space, `ContentDecorBrush` behind
the pages), which are never hit-tested and sit under the content, and may **draw the window frame** itself
(`SkinDrawsWindowFrame`): `MainWindow` then sets `WindowDecorations.BorderOnly`, so Windows keeps the resizable border
and snapping but drops its title bar, and `SkinTitleBar` draws one with real Minimize, Maximize/Restore and Close
buttons (drag to move with Windows' own move, double-click to maximize); the drawn outer frame resizes the window
(`BeginResizeDrag`), and maximized the frame steps in by `OffScreenMargin`. Dialogs are panels inside the window, so
they take the frame's colours, not a second title bar. Fluent's accent brushes (toggles, checkboxes, sliders) are made
from the skin's `SystemAccentColor` when it loads, because Fluent builds them once from its own.

### 3.2 Component catalog (v1)

These are available both to built-in pages and, by name, to plugin UI documents:

- **Layout:** `Stack`, `Grid`, `Split` (resizable), `Tabs`, `Card`, `Section`, `Expander`, `ScrollView`, `Toolbar`, `Spacer`
- **Content:** `Text`, `Heading`, `Markdown` (sanitized), `Image` (plugin assets or permitted remote), `Icon` (built-in set), `Badge`, `Tag`, `KeyValueList`, `Callout` (info/warn/error), `EmptyState`
- **Input:** `Button`, `IconButton`, `Toggle`, `Checkbox`, `Radio`, `Select`, `ComboBox`, `TextField`, `NumberField`, `Slider`, `PathPicker` (host-mediated), `SearchBox`, `Form` (generated from JSON Schema)
- **Data:** `DataTable` (virtualized, sortable, filterable columns, multi-select, row actions, grouping, cell templates from a fixed set), `ReorderableList` (virtualized drag/drop with keyboard reordering), `TreeView` (virtualized, lazy), `FileTree` (with conflict overlays), `ConflictMatrix`, `Timeline`, `LogViewer` (streaming, filterable), `DiffView` (text/config diffs)
- **Feedback:** `ProgressBar`, `ProgressRing`, `JobList`, `StatusPill`, `Toast` (via host API)
- **Visualization:** `Stat` (KPI tile), `BarChart`, `Sparkline`, `DependencyGraph` (force-directed, virtualized)
- **Game-flavored composites:** `ModCard`, `ModRow`, `LoadOrderList` (a ReorderableList with masters, flags, and locks), `ProfilePicker`, `LaunchButton`, `ArtworkHeader`, `InstallWizard`

Each component has documented properties, events, accessibility semantics, and keyboard behavior. Adding a component is a minor API version bump.

## 4. Declarative extension UI

### 4.1 Why declarative

| Option | Isolation | Polish / consistency | Power | Verdict |
|---|---|---|---|---|
| Plugins ship Avalonia assemblies loaded in-process | ✗ (full trust) | Variable | Unlimited | Rejected (violates requirements) |
| Plugins render their own window / embedded web view | Process isolation possible | Inconsistent, poor accessibility, heavy | High | Rejected as default; maybe a sandboxed "web panel" escape hatch later |
| **Plugins send component trees + data; the host renders** | ✓ | ✓ Consistent by construction | High, if the catalog is rich | **Chosen** |

The same model already works at scale in VS Code (contributions plus webviews), Slack Block Kit, and Adaptive Cards. ModIt's catalog is richer and data-oriented.

### 4.2 Contribution points (manifest `contributes.ui` → `ui/index.json`)

```jsonc
{
  "workspace": {
    "game": "skyrimse",
    "accent": "#7AA2F7",
    "header": { "artwork": "assets/hero.jpg", "stats": ["mods.enabled", "plugins.active", "conflicts.count"] },
    "sections": [
      { "id": "mods",        "title": "%mods%",        "icon": "list",     "view": "builtin:mods" },
      { "id": "plugins",     "title": "%plugins%",     "icon": "layers",   "view": "ui/plugins.json" },
      { "id": "conflicts",   "title": "%conflicts%",   "icon": "swap",     "view": "builtin:conflicts" },
      { "id": "data",        "title": "%data%",        "icon": "folder",   "view": "builtin:fileTree" },
      { "id": "ini",         "title": "%ini%",         "icon": "settings", "view": "builtin:config" },
      { "id": "diagnostics", "title": "%diag%",        "icon": "pulse",    "view": "ui/diagnostics.json", "badge": "diagnostics.count" }
    ],
    "defaultSection": "mods"
  },
  "dashboardWidgets": [ { "id": "skyrim.skse", "view": "ui/widget-skse.json", "size": "small" } ],
  "modContextActions": [ { "id": "skyrim.openInXEdit", "title": "Open in SSEEdit", "when": "mod.hasPlugins" } ],
  "launchOptions": "dynamic",
  "settingsPage": "ui/settings.json"
}
```

- `builtin:*` views are first-party, host-implemented, high-performance screens (mods list, conflicts, file tree, config editor, downloads) that a plugin *configures* (columns, filters, terminology) but doesn't reimplement.
- Plugin view documents can mix built-in composites with catalog components.
- Strings use `%key%` placeholders resolved from the plugin's `locales/`.

### 4.3 View document

```jsonc
// ui/plugins.json
{
  "type": "Section",
  "children": [
    { "type": "Toolbar", "children": [
        { "type": "Button", "text": "%sortWithLoot%", "icon": "sparkle", "action": "loot.sort",
          "enabled": "{{ capabilities.loot }}" },
        { "type": "SearchBox", "bind": "state.filter" },
        { "type": "Stat", "label": "%fullPlugins%",  "value": "{{ state.counts.full }} / 254" },
        { "type": "Stat", "label": "%lightPlugins%", "value": "{{ state.counts.light }} / 4096" }
    ]},
    { "type": "LoadOrderList",
      "source": "data:loadOrder",            // host requests ui/data {view, source, range, filter}
      "filter": "{{ state.filter }}",
      "columns": ["index", "name", "flags", "masters", "mod"],
      "onReorder": "loadOrder.move",          // → plugin action with {from, to, ids}
      "locked": "{{ row.implicit }}" }
  ]
}
```

- **Bindings** (`{{ }}`) use a tiny, safe expression language: property paths, comparisons, boolean logic, string formatting, and a fixed set of functions. **No loops, no general computation, no code.** It's evaluated host-side.
- **Actions** are names. Triggering one sends `ui/action {viewInstance, action, args}` to the plugin, which responds with state patches and/or intents.
- **State** is a JSON object per view instance, owned by the host and updated by plugins through JSON Patch (`host/ui.update`). The host diffs and re-renders only what changed.
- Validation: every document is validated against the UI JSON Schema at plugin install and load. Invalid documents render an error panel, not a crash.

### 4.4 Data for large views

Virtualized components request data in windows:

`ui/data {view, source, range:{start, count}, sort, filter}` → `{total, rows:[…], version}`

- Rows are flat records with stable IDs. The host caches and prefetches neighboring windows.
- Changes are pushed as `host/ui.update` with `{source, version, ops:[insert/remove/update/move]}`, so a reorder of 3,000 plugins doesn't re-send everything.
- Filtering and sorting run on the plugin side (or host side for `builtin:` views, which query SQLite directly). Target: < 50 ms per window.

### 4.5 Escape hatch (future, not v1)

A **sandboxed web panel** component (WebView2 / WebKitGTK) with no network, no Node, and a postMessage bridge restricted to the same host API, for genuinely unusual visuals. Deferred. It would only be introduced if the catalog proves insufficient, because it hurts accessibility and consistency.

## 5. Game workspace experiences (reference)

| Game | Feel | Sections |
|---|---|---|
| R.E.P.O. | Light, card-forward, friendly | Installed (cards with toggle/update), Browse (Thunderstore grid), Updates, Config (generated forms from BepInEx cfg), Multiplayer (compare with friends) |
| Skyrim SE | Dense, power-user, keyboard-driven | Mods (priority table with separators), Plugins (load order), Conflicts, Data (merged tree), INI, Diagnostics, Tools, Saves |
| Minecraft | Instance gallery, then instance detail | Instances grid → Overview, Mods, Resource packs, Shaders, Worlds & datapacks, Config, Java & launch, Export |

Each looks different through its section set, composites, density setting (`comfortable` / `compact`), header layout, and accent color. All stay within one visual language.

**As built today:** each game plugin declares its tabs through `views` in its game type (see PLUGIN_SDK.md): R.E.P.O. gets Overview / Mods / Get mods / Files; Skyrim SE gets Overview / Mods / Plugins (load order) / Get mods / Conflicts; Minecraft gets Instance / Mods / Resource packs / Shader packs / Get mods / Files, where the pack tabs filter by folder. The header shows the game's Steam artwork when it's already in the local Steam cache (read only, never downloaded), or a gradient with the game's initial.

## 6. Install wizards (FOMOD and others)

Wizards are view documents returned by `game/planInstall` (`wizard` field): steps → groups → options (radio/checkbox semantics, images, descriptions, conditions evaluated **by the plugin** on `game/continueInstall`). The host provides the frame (back/next, progress, summary page, "remember choices").

**As built today:** FOMOD is a format, not a game, so the host reads it: the game plugin returns `fomod` from `game/planInstall` (where the installer is and which root its paths are in), and the desktop shows the wizard over the main window (step title and "Step n of m", each group as radio buttons or checkboxes with Recommended / Required / Not usable labels, the option's picture and description beside them, Back / Cancel / Next or Install). Conditions are evaluated by the host as choices change.

## 7. Shell pages

| Page | Purpose |
|---|---|
| **Home** | Continue where you left off (recent profiles), updates available, active downloads, diagnostics needing attention, plugin dashboard widgets |
| **My Games** | Library grid of detected and added games with artwork, store badges, and profile count. "Add game" (detect / browse / supported-games catalog). |
| **Downloads** | Queue, history, pending manual downloads (the user-assisted checklist), archive store browser |
| **Plugins** | Installed plugins, health, permissions (view/revoke), updates, registry browser |
| **Community** | Optional online features; shows a clear "not signed in, everything still works locally" state |
| **Settings** | General, storage locations per volume, deployment defaults, sources and accounts, privacy (hash lookups, remote images), appearance, accessibility, advanced (developer mode) |

**As built today** (the pages above are the target; this is what ships now):

- **Shell:** a collapsible sidebar (main pages on top, Plugins and Settings at the bottom, an active-jobs count on Downloads). It collapses to icons on its own below 1120 px.
- **Home:** recent games, recent activity (from the library's own timestamps), quick actions, and an empty state for a first run.
- **My Games:** grid or list with search, sorting, Steam artwork, and an add panel listing games found through Steam.
- **A game's page (its modlists):** every game opens a page of its modlists with New modlist, Import… (a modlist file or another manager's pack), Community Modlists (what the group shared, to import) and Share Modlist (a mode: pick a modlist; Update Modlist for one shared before). Imports appear at once as a tile with progress and Cancel on hover.
- **Repositories:** where the group shares (a section per storage provider plugin; GitHub today), with each provider's repositories and token.
- **Downloads:** install from a file (choose or drop, then confirm the game), plus Active, Completed and Failed tabs. Running jobs show size and speed while downloading; failed or cancelled jobs can be retried.
- **Upload Files:** see USER_GUIDE.md.
- **Community:** honest cards for what works now (shared modlists, group mods) and what's planned.
- **Plugins:** a searchable, filterable list with details (permissions as toggles, settings, recent activity, technical details).
- **Settings:** categories with search: Appearance, Storage, Plugins & security, Troubleshooting, About.

## 8. Progress, notifications, and errors

- One global **Jobs** indicator in the top bar opens a flyout with all running jobs, each with a stage, determinate progress where possible, and cancel.
- Toasts for completion and errors, plus a notification center with history. Critical prompts (crash recovery, permission changes) are modal and never auto-dismiss.
- Errors show plain language first, then "Details", then a "Copy diagnostic info" action.

## 9. Accessibility

- Every interactive control has an automation name and role (Avalonia automation peers). Declarative components get these automatically from required `label` properties, and the UI schema rejects unlabeled inputs.
- Full keyboard operation: focus visuals, logical tab order, shortcuts (documented, rebindable), and keyboard reordering in lists (Alt+↑/↓).
- Contrast meets WCAG 2.2 AA in all themes, checked in CI against the token pairs.
- Respect OS text scaling, reduced motion, and high-contrast settings.
- Screen reader testing with Narrator (Windows) and later Orca (Linux).

## 10. Performance budgets

| Interaction | Budget |
|---|---|
| Cold start to interactive shell | < 1.5 s (plugins start lazily) |
| Open a game workspace (plugin cold start included) | < 800 ms to header, < 1.5 s to first data |
| Scroll a 5,000-row list | 60 fps, no blank rows beyond one frame |
| Search filter in a large list | < 100 ms for visible update |
| Profile switch (hardlink, 500 mods) | < 10 s with progress |

## 11. Customizable layouts

Users can resize splits, choose columns, set density, pin sections, and reorder dashboard widgets. Layout state is saved per game workspace in the app DB (`ui_layout_state`).
