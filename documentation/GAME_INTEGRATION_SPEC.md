# Game Integration Specification

> Status: Design. Contract version: Plugin API v1 (draft). No game plugin is implemented yet.

A **game plugin** teaches ModIt everything game-specific. The core supplies storage, staging, deployment, journaling, profiles, downloads, and the UI renderer. The game plugin supplies *knowledge*.

## 1. Survey: how games are modded

The plugin contract has to cover all of these patterns without special-casing any of them in the core.

| Pattern | Examples | Install location | Load order? | Typical source | Isolation approach |
|---|---|---|---|---|---|
| **Unity + BepInEx / MelonLoader** | R.E.P.O., Lethal Company, Valheim, Content Warning | `BepInEx/plugins/*` (DLL), `BepInEx/config/*.cfg` | No (dependency order is handled by the loader) | Thunderstore, Nexus | Launch-redirect via Doorstop (`--doorstop-target`) |
| **Bethesda Creation Engine** | Skyrim SE/AE, Fallout 4, Starfield | `Data/` (loose files + BSA/BA2 archives + ESP/ESM/ESL plugins) | **Yes**: `plugins.txt` and file timestamps, plus asset priority | Nexus | Hardlink deploy, or VFS (MO2) |
| **Java mod loaders** | Minecraft (Forge, NeoForge, Fabric, Quilt) | Instance `mods/`, `resourcepacks/`, `shaderpacks/`, `config/`, world `datapacks/` | No (loader resolves it) | Modrinth, CurseForge | Separate game directory per instance |
| **Pak/archive override** | Unreal games (`~mods` paks), Cyberpunk 2077 (`archive/pc/mod`), KCD2 (`Mods/` + `mod_order.txt`) | Game-specific folders | Sometimes (name order / order file) | Nexus | Hardlink/copy |
| **Script extenders / ASI / DLL proxies** | SKSE, F4SE, Ultimate ASI Loader, ReShade | Game root (executable folder) | n/a | Nexus, GitHub, official sites | Copy/hardlink. Backed up; often game-version-sensitive. |
| **Workshop-native** | Many Steam games | Managed by Steam | n/a | Steam Workshop | **Read-only awareness only** (no circumvention of Workshop) |
| **Engine-native mod folders with in-game manager** | Paradox games, RimWorld, Stardew (SMAPI) | Documents or game `Mods/` | Yes (mod list file) | Nexus, Workshop, Paradox Mods | Copy/hardlink + generated mod list |

Takeaways for the contract:
1. **Targets** are not one folder. A plugin declares several named *deploy roots* (game root, data dir, documents dir, instance dir).
2. **Ordering** has two independent axes. *Asset priority* (which file wins) is handled generically by the core. *Load order* (an ordered list of plugin files the game reads) is game-specific, and the plugin manages it through a generated file.
3. **Isolation** strategy is per game, so the plugin declares supported deployment strategies.
4. Some games have **version-sensitive** native components (script extenders). The plugin needs diagnostics hooks.

## 2. Contract (host → plugin methods)

All methods are optional except `game/describe` and `game/detect`. Unimplemented methods return `MIT-NOT-SUPPORTED`, and the UI hides or disables the related features.

### 2.1 Identity and detection

| Method | Returns |
|---|---|
| `game/describe` | Static info: roots, supported strategies, default strategy, file-type taxonomy, profile terminology ("Profile" vs "Instance"), required/optional components |
| `game/detect {storeCandidates[]}` | Installations found: root, store, version, edition, warnings. The core's platform layer pre-scans Steam (`libraryfolders.vdf` + `appmanifest_*.acf`), GOG (registry/Galaxy DB), Epic (`LauncherInstalled.dat`), and Xbox (where accessible), and passes candidates in. Plugins don't scan disks themselves. |
| `game/validateInstallation {installationId}` | Is this folder really the game? Which version? Is it writable? Is it a Game Pass/UWP install with restrictions? |

### 2.2 Deploy roots

`game/describe` returns, for example:

```json
"roots": [
  { "id": "game",  "path": "${installation}",                     "kind": "gameDir" },
  { "id": "data",  "path": "${installation}/Data",                "kind": "gameDir" },
  { "id": "inis",  "path": "${known:Documents}/My Games/Skyrim Special Edition", "kind": "userDir", "deploy": "configOverlay" },
  { "id": "local", "path": "${known:LocalAppData}/Skyrim Special Edition",       "kind": "userDir", "deploy": "generatedOnly" }
]
```

Each staged file is mapped to `root + relativePath` by the install plan. The core enforces that no path escapes its root.

**Modlist folders** (`GameTypeInfo.ModlistFolder`): a plugin whose game folder is one of its roots can let each modlist
play from its own copy of the game folder (`{ executable, link[] }`). The core makes the copy the first time the
modlist is created (its `root` folder, in `Games\<game>\<modlist>`; see DIRECTORY_ARCHITECTURE.md), with hard
links for the `link` patterns (large files that never change; same drive only) and real copies for everything else,
so nothing edited there reaches the store's folder. While a modlist is deployed, the installation's roots that are
relative to the game folder point at its copy, so deploys, launch programs, Play (the `executable` there, not the
store launch) and tool `${root:…}` arguments all use it; roots in known folders (e.g. the load-order file in
LocalAppData) stay shared. Deploying another modlist first returns the current copy to the game's own files. People
can turn it off per game. The host accepts only a plain `.exe` name and simple relative patterns.

**Modlist layout** (`GameTypeInfo.ModlistLayout`): what each modlist's folder in `Games\<game>\<modlist>` holds for this
game. `folders` are created empty (e.g. `profiles`, `overwrite`; for a managed type, `mods`, `config`, …); `modsFolder`
names the folder with one subfolder per mod in the modlist (hard links to the store; none for managed types, whose
modlist folder is the instance); `profileFiles` (`{ root, path, to }`) are copied from a root into the modlist folder
after each deploy (e.g. Skyrim's `Plugins.txt` to `profiles/plugins.txt`); `copyPatterns` are files that are copied,
never linked, both there and when deploying, because the game or its tools rewrite them (`*.ini`, `*.esp`, …). A
pattern without `/` matches a file name anywhere; `*` stays within one folder. The host refuses unsafe relative paths.
Without a layout, a game gets `mods` and `overwrite`.

**Launch programs mods need** (`LaunchProgramDto.requiredAs`): names a launch program goes by in mod pages' requirements
(e.g. a script extender). When an enabled mod needs it and the modlist lacks it, the core warns on the Overview and before
Play, and offers to add it from the library. A mod needs it when `game/generateFiles` returns a `requires` pair of the mod
and the program's `name`, or when its page lists it (unless the note says optional); pages are remembered per mod version.
Files that must name a root's folder (e.g. a config file listing the game's data folder) can: `game/generateFiles`
gives each root view its `path` too, which is the modlist's copy while it plays from one. Plugins only write it into
generated files; reading still goes through the handle. Morrowind uses it to point OpenMW's `openmw.cfg` `data=` line
for `Data Files` at the deployed modlist's copy.

### 2.3 Installing

| Method | Purpose |
|---|---|
| `game/recognize {archiveIndex}` | "Is this a mod for me, and what kind?" Returns confidence plus type (e.g., `fomod`, `bepinex-plugin`, `fabric-mod`, `resourcepack`, `skse-plugin`, `loose-data`). |
| `game/planInstall {archive, analysis, sourceMeta, previousChoices?}` | Returns an `InstallPlan`: file mappings, extracted metadata (name, version, dependencies), and an optional `wizard` (declarative UI) when choices are needed. |
| `game/continueInstall {wizardState}` | Advances a multi-step installer (FOMOD) and returns the next page or the final plan. |
| `game/postStage {stagingId}` | Optional analysis after staging, e.g., index ESP headers. |

**InstallPlan** (abridged):

```json
{
  "mappings": [ { "from": "Data/**", "root": "data", "to": "" } ],
  "metadata": { "name": "SkyUI", "version": "5.2SE", "kind": "loose-data",
                "provides": ["SkyUI_SE.esp"], "requires": [{ "ref": "skse64", "range": ">=2.2" }] },
  "choices": { "fomod": { "page1": ["Option A"] } },
  "notes": ["Requires SKSE64"]
}
```

### 2.4 Deployment rules and generated files

| Method | Purpose |
|---|---|
| `game/deployRules {profileId}` | Rules the core applies when building the desired state: ignore patterns (e.g., `*.txt` readmes at the root), files that must be copied rather than linked (some games or anti-tamper systems reject hardlinks), and case-folding. |
| `game/generateFiles {profileId, desiredStateSummary}` | Generated outputs (e.g., `plugins.txt`, `mod_order.txt`, `doorstop_config.ini`, Minecraft `options.txt` defaults). The core writes them transactionally. |
| `game/preDeploy` / `game/postDeploy` | Hooks for validation and warnings. They can't write files directly. |

**Implemented in M6:** `game/generateFiles {gameType, profileName, roots:[{rootId, handle}], mods:[{name, priority}], files:[{rootId, relPath, modName}]}` → `{files:[{rootId, relPath, content}], diagnostics:[{severity, code, message}], order:[…]}`. Each root handle is a read-only **merged view**: the deploy root as it will look after this deploy (disk, plus staged files, minus files of mods being removed). The core packs the generated files into a deterministic `[generated]` mod and deploys it through the normal journal, always as copies. Errors from the plugin fail the preview and the deploy with a clear message. Diagnostics are shown, not enforced.

### 2.5 Load order (optional)

| Method | Purpose |
|---|---|
| `game/loadOrder.get {profileId}` | The current ordered entries: id, file, enabled, flags (ESM/ESL/master), required masters, group |
| `game/loadOrder.validate {order}` | Problems: missing masters, masters after dependents, limit exceeded (254 full + 4096 light for Skyrim SE) |
| `game/loadOrder.sort {profileId}` | An auto-sort proposal (e.g., via LOOT), returned as a diff for the user to accept |
| `game/loadOrder.set {order}` | Validated and persisted by the core as profile state, then emitted through `generateFiles` |

### 2.6 Configuration

`game/config.documents` returns config files (root, path, format, schema, per-profile or global). The core handles parsing, overlays, editing, and the journal. Plugins provide schemas and presets.

### 2.7 Dependencies and compatibility

`game/resolve {profileId, intent}` returns the dependencies to add, conflicts, and version incompatibilities. It uses dependency data from the install metadata and the source metadata. The core runs the generic solver, and the plugin supplies the edges and comparators (e.g., Thunderstore `Author-Name-1.2.3` strings, Minecraft loader/version constraints).

### 2.8 Diagnostics

`game/diagnose {profileId}` returns `Finding[]`, each with severity, code, title, explanation, affected items, and fix actions. A fix action is an intent such as "disable mod X", "install dependency Y", or "open URL".

### 2.9 Launch

`game/launchOptions {profileId}` returns the available launch targets (game, script extender loader, tools). `game/launchPlan {profileId, targetId}` returns a `LaunchPlan` (TECHNICAL_DESIGN.md §8). `game/onExit {exitCode, runtime}` handles post-run tasks, e.g., collecting crash logs for diagnostics.

### 2.10 UI contribution

Declared in the manifest (`contributes.ui`). The plugin answers `ui/*` data requests for its views. See UI_ARCHITECTURE.md.

### 2.11 Import from other managers (optional)

`game/import.scan` and `game/import.plan` detect existing setups (r2modman/Thunderstore Mod Manager profiles, a Vortex staging folder, an MO2 instance, a Prism/CurseForge/Modrinth App instance) and propose importing them as a ModIt profile. The plugin can only read the foreign manager's folders through `fs.known.read` scopes, and the import *copies* data. It never modifies the other manager's files.

## 3. Reference design: R.E.P.O.

**Character:** a simple, approachable, multiplayer, Thunderstore-centric game.

| Aspect | Design |
|---|---|
| Detection | Steam app ID (expected `3241660`; to be verified against the local `appmanifest`) |
| Loader | BepInEx 5 via the Thunderstore package `BepInEx-BepInExPack` (version pinned per profile) |
| Strategy | **Launch-redirect (default):** each profile is a folder containing `BepInEx/`. The only files placed in the game dir are the Doorstop proxy (`winhttp.dll`) and `doorstop_config.ini`, both tracked and reversible. Launch passes `--doorstop-enable true --doorstop-target "<profile>\BepInEx\core\BepInEx.Preloader.dll"`. This is the proven r2modman approach, and it means profile switching never touches the game folder. **Hardlink** strategy available as a fallback. |
| Install mapping | Thunderstore package → `BepInEx/plugins/<Namespace-Name>/…`. Respect the package layout conventions (`BepInEx/`, `plugins/`, `patchers/`, `config/` subfolders). |
| Dependencies | Thunderstore `dependencies` strings (`Namespace-Name-Version`). Auto-install missing dependencies, with the minimum version satisfied by default (configurable to "latest"). |
| Config | BepInEx `.cfg` files in `BepInEx/config/` are parsed by the core's BepInEx CFG parser, giving a generated settings form per mod (sections, keys, descriptions, acceptable values from comments). |
| Multiplayer | A "Multiplayer compatibility" panel. It compares the profile with a friend's modlist code or `.mwlist` and highlights mods that all players need. Client-only vs all-players classification comes from Thunderstore categories or tags where the community provides them, plus a curated override file shipped with the plugin. **We don't invent classifications.** Unknown mods are shown as "unknown". |
| Profile sharing | Export/import `.mwlist`. Import r2modman/Thunderstore profile **codes and files** for interoperability. |
| UI | Clean card-based workspace: *Installed*, *Browse (Thunderstore)*, *Updates*, *Config*, *Multiplayer*. No load-order screen. |
| Diagnostics | BepInEx missing or the wrong version, dependency missing, duplicate plugin GUIDs (parsed from `LogOutput.log` after a run), game updated since the profile was last validated. |

## 4. Reference design: Skyrim Special Edition / Anniversary Edition

**Character:** advanced, with hundreds to thousands of mods. It needs the strongest tooling.

| Aspect | Design |
|---|---|
| Detection | Steam `489830`, GOG (product ID TBD); detect the AE content (Creation Club files `cc*.esm/esl`) and the executable version from PE version info. |
| Strategy | **Hardlink (default)** into `Data/` (and root for SKSE). Copy fallback. A VFS strategy is a future option. The game dir is fully restorable via baseline + manifest. |
| Load order | Plugin header parsing (TES4 record: ESM flag `0x1`, ESL/light flag `0x200`, master list) through `host/fs.readBytes`. Enforce masters-before-dependents and the limits (254 full plugins; 4096 light plugins in the FE slot). Generated `plugins.txt` (`*` = active) in `%LOCALAPPDATA%\Skyrim Special Edition\`, written per profile at deploy. Implicit/official masters (Skyrim.esm, Update.esm, DLC, CC) are fixed at the top. |
| Asset conflicts | The core's generic file-conflict data, presented Skyrim-style: per-mod "winning / losing" counts, a conflict matrix, and per-file drill-down. BSA/BA2 contents are indexed, because loose files override archives, so conflicts inside archives matter. The BSA index parser lives in the plugin (via `readBytes`). |
| INI management | `Skyrim.ini`, `SkyrimPrefs.ini`, `SkyrimCustom.ini` as per-profile config overlays. They're located via the OS Documents known folder, **which on this dev machine is redirected to OneDrive**, and that case is tested explicitly. Presets and a schema with descriptions for common keys. |
| Script extender | Recognize SKSE64 archives and map their root files to `game`. Diagnostics compare the game executable version with the SKSE build and Address Library version, and flag mismatches after a Steam update. Launch target "SKSE" → `skse64_loader.exe`. |
| FOMOD | A declarative XML FOMOD installer (ModuleConfig.xml: steps, groups, plugin types, condition flags, file dependencies) rendered as a host wizard. **C#-script FOMODs are not executed.** They're shown as unsupported, with a manual mapping fallback. |
| LOOT | Optional. A LOOT helper (a GPL-3 out-of-process tool, either a separate plugin or bundled as a separate binary) runs libloot with the masterlist to propose sort order and messages. The masterlist's license (it's community data) must be checked and attributed. The proposal is shown as a diff, never auto-applied. |
| Scale | Must stay responsive with 2,000 mods / 3,500 plugins / 1.5 M files: virtualized lists, server-side (plugin-side) filtering, and incremental conflict recomputation. |
| UI sections | *Mods* (priority list with categories, separators, and search), *Plugins* (load order), *Conflicts*, *Data* (merged virtual tree view of what the game will see), *INI*, *Diagnostics*, *Tools* (SSEEdit, BodySlide, etc. as registered tools), *Saves* (optional, per-profile save folders through the `SLocalSavePath` INI setting). |
| Diagnostics | Missing masters, plugin limit, SKSE mismatch, Address Library missing, BSA/plugin version mismatch (form 43 vs 44), "dirty edits" info via LOOT messages, unmanaged files in `Data/`. |

**M6 implementation:** see `plugins/games/ModIt.Game.SkyrimSE`. Detection uses Steam only. The roots are `game`, `data` and `local` (`${known:LocalAppData}/Skyrim Special Edition`). **Modlist folders:** the plugin declares `ModlistFolder` (`SkyrimSE.exe`, linking `Data/*.bsa` and `Data/Video/*`), so each modlist deploys into its own copy of the game folder and Steam's stays unmodded (see §2.2). Load order is computed automatically and isn't editable yet. FOMOD archives: the plugin returns `fomod` (the folder holding `fomod/`, root `data`); the host reads ModuleConfig.xml, shows its wizard and installs the chosen files (src/ModIt.Installation/Fomod.cs). INI overlays, BSA indexing, conflicts, LOOT, SKSE launch and GOG come later (DEVELOPMENT_ROADMAP.md, M6 status).

## 5. Reference design: Minecraft (Java Edition)

**Character:** instance-based. Each profile is an independent game directory.

| Aspect | Design |
|---|---|
| Terminology | Profiles are called **Instances** in this game's UI (`game/describe.terminology`). |
| Detection | Not store-based. Detects the official launcher (`%APPDATA%\.minecraft`, and the Microsoft Store/Xbox app variant) and offers to import existing launcher installations and modpack instances (Prism, CurseForge, Modrinth App) read-only. |
| Instance contents | `instances/<id>/` (owned by ModIt): `mods/`, `resourcepacks/`, `shaderpacks/`, `config/`, `saves/` (+ per-world `datapacks/`), `options.txt`. Strategy **launch-redirect**: files are hardlinked or copied into the instance dir, and the game runs with that `gameDir`. |
| Versions | Minecraft version list from Mojang's version manifest (piston-meta). Game jars and libraries are downloaded from Mojang's servers only when launching natively (see below). **They're never redistributed.** |
| Loaders | Fabric (meta.fabricmc.net), Quilt (meta.quiltmc.org), NeoForge and Forge (official Maven installers). Forge/NeoForge installers are Java programs that run "processors". Running them means executing downloaded code, so they run sandboxed (`process.launch.tool` with network allowed only to the official Maven hosts) and only from official URLs with hash verification. |
| Java runtimes | Pick the correct major version per Minecraft version (from the version JSON's `javaVersion`). Download from Mojang's runtime manifest (when launching natively) or Eclipse Adoptium's API, verify hashes, and store under `runtimes/`. Allow user-specified Java. |
| Launch (v1) | **Through the official Minecraft Launcher.** The plugin writes or updates a launcher profile (`launcher_profiles.json`) with `gameDir` = the instance folder, plus the loader's version ID. That avoids handling Microsoft account tokens. The user signs in through Mojang's own launcher. |
| Launch (later) | A native launch needs Microsoft/Xbox Live authentication with an Azure app that Mojang has **allow-listed** for the Minecraft Services API (new apps get HTTP 403 until approved). We must apply first. Until approval, native launch isn't offered. |
| Content types | `mod` (jar: parse `fabric.mod.json`, `quilt.mod.json`, `META-INF/mods.toml`, `META-INF/neoforge.mods.toml` for id/version/dependencies/environment), `resourcepack`, `shaderpack` (requires Iris/OptiFine, diagnosed), `datapack` (per world), `config`. |
| Client/server | Side compatibility from mod metadata (`environment` in Fabric, `side` in mods.toml, Modrinth `client_side`/`server_side`). "Export server pack" produces a server instance with client-only mods removed. |
| Modpacks | Import/export **Modrinth `.mrpack`** (open format) and **CurseForge modpack zip** (`manifest.json`). CurseForge entries whose projects disallow third-party distribution are resolved through the user-assisted flow (MOD_SOURCE_INTEGRATION_SPEC.md §4). Native `.mwlist` too. |
| UI sections | *Instances* (grid with version and loader badges), and per instance: *Overview*, *Mods*, *Resource packs*, *Shaders*, *Worlds & datapacks*, *Config*, *Java & launch*, *Export*. |
| Diagnostics | Missing dependencies, wrong loader, mod for the wrong Minecraft version, duplicate mod IDs, client-only mod in a server pack, Java version mismatch, crash-report parsing (`crash-reports/*.txt`). |

**M7 implementation (`plugins/games/ModIt.Game.Minecraft`):**
- **Instances:** an instance is a folder the user picks, with one root `instance`. Its settings are `loader` (fabric/quilt/neoforge/forge) and `gameVersion`.
- **What goes where:**
  - **Mods:** `.jar` files are identified from `fabric.mod.json`, `quilt.mod.json`, `META-INF/neoforge.mods.toml` or `mods.toml` (with a `MANIFEST.MF` version fallback), then deployed **whole** (`keepArchive`) into `mods/`. A mod for a different loader gets a warning note.
  - **Resource packs:** zips with `pack.mcmeta` and `assets/` go to `resourcepacks/`.
  - **Shader packs:** zips with `shaders/` go to `shaderpacks/`.
  - **Data packs:** refused, because they belong to a single world.
  - **Bundles:** archives of jars or instance folders (mods/, config/, …) are mapped folder by folder.
- **Not done yet:**
  - **Loader and Java:** loader installation, Java management, and launcher profile integration. The user points an official-launcher installation's game directory at the instance folder. Writing `launcher_profiles.json` would change a file the launcher owns, so it waits for the owner's decision.
  - **Diagnostics:** dependency and version checks.
  - **Export and import:** server packs and `.mrpack` export. CurseForge zips import by finding the same mods on Modrinth (no exact CurseForge versions, no overrides yet).

## 6. Adding a new game: checklist

1. Classify the game against the §1 survey. Pick roots, strategies, and load-order needs.
2. Implement `describe`, `detect`, `recognize`, and `planInstall`. That's enough for a working "mods list" experience using the core's **default game workspace**.
3. Add `generateFiles`/`loadOrder` if the game reads an order file.
4. Add config documents and schemas.
5. Add diagnostics.
6. Add a custom UI (optional). Start from the default workspace and add or replace sections.
7. Write fixture-based tests with a fake game tree, plus a manual verification pass on a real install.

**Default game workspace:** a game plugin that contributes no UI still gets a functional environment: Overview, Mods (priority list), Files/Conflicts, Config (if declared), Launch. That keeps new integrations cheap. Custom UI is an enhancement, not a requirement.
