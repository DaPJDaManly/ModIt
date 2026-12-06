# Development Roadmap

> Status: Proposed. Durations are rough estimates for one primary developer working with AI assistance. Each milestone ends with working, tested software. It doesn't end with "UI mockups wired to nothing".

## Guiding order

**Safety core → shell → plugin platform → one simple game end-to-end → sharing → hard games → public release.**

The riskiest, least-visible parts come first: the transactional installation engine and the plugin sandbox. Everything else depends on them being right.

```
M0 Setup ─► M1 Core engine ─► M2 Desktop shell ─► M3 Plugin platform ─► M4 R.E.P.O. + Thunderstore
                                                                             │
                                          M5 Modlists & sharing ◄────────────┘
                                                  │
                         M6 Skyrim SE + Nexus ◄───┤
                         M7 Minecraft + Modrinth ◄┘
                                                  │
                                    M8 Public alpha ─► M9 Online services, CurseForge, Linux
```

---

## M0 — Environment and decisions (≈ 1–2 days)

- [x] Install Git (2.56.1), and create the repository with `.gitignore`, `.gitattributes`, and `global.json` pinning SDK 10.0.4xx.
- [~] **Move the project out of OneDrive.** Owner's decision: keep the source in OneDrive, but build output is redirected to `%LOCALAPPDATA%\ModIt-build` (Directory.Build.props). The repo can still move later.
- [x] License decided: **MPL-2.0** (`LICENSE`, package metadata).
- [ ] Decide the modlist file extension (`.mwlist` or an alternative). Not needed until M5.
- [ ] CI: not set up. The repository has no remote yet. Needs a decision on hosting (e.g., GitHub).

**Exit:** a clean, empty solution builds in CI from the new location.

## M1 — Core foundation and installation engine (≈ 3–4 weeks) ← *proposed first implementation milestone*

See the detailed proposal at the end of this document.

**Exit:** a headless `modit` CLI can register a folder-based test game, import archives, create profiles, deploy, switch profiles, purge back to a byte-identical baseline, and recover from a kill at any point. All of this is covered by automated tests.

## M2 — Desktop shell and design system (≈ 3 weeks)

- Avalonia 12 app with the shell (navigation rail, top bar, jobs flyout, notifications), dark, light, and high-contrast themes, and tokens.
- Built-in pages wired to real M1 services: My Games (manual game add), Profiles, Mods list (`builtin:mods`), Downloads (local imports), Settings (storage locations), crash-recovery dialog.
- Default game workspace (GAME_INTEGRATION_SPEC.md §6), driven through a temporary *in-process* game adapter interface that M3 replaces with the RPC bridge.
- Accessibility baseline: automation names, keyboard navigation, contrast tests.

**Exit:** a non-technical tester can add a folder game, install a zip, switch profiles, and undo everything, using only the UI.

### M2 status (2026-11-28): implemented, pending a human usability pass

- **Done:**
  - **Shell:** navigation rail with all seven areas, activity panel (running and recent jobs, with cancel), toasts and history, modal dialogs, and a blocking crash-recovery prompt (undo or finish).
  - **Design system** (`ModIt.UI`): dark and light tokens, original icon set, control styles.
  - **Pages:**
    - Home and My Games, with "Add custom folder".
    - Game workspace (default sections: Overview, Mods, Files & conflicts) with profile picker, new profile, install from file, enable/disable, reorder (buttons and Alt+↑/↓), remove/re-add, deploy, verify/repair, and restore game folder (confirmed).
    - Downloads (local archives) and Settings (theme, data folder, about).
    - Modlists, Plugins and Community are labelled placeholders naming the milestone each arrives in.
  - **Engine work stays off the UI thread:** every disk-touching action runs as a tracked background job.
- **Tests:** 11 desktop tests covering view models (full add → install → deploy → reorder → disable → purge lifecycle, failure notifications, crash recovery, navigation) and headless Skia rendering of every page in dark and light themes. The rendering tests also check that every visible button, checkbox, combo box and text box exposes an accessible name.
- **Not verified yet:**
  - No human usability test has been run (the exit criterion).
  - No Narrator pass, and no WCAG contrast measurement in CI.
- **Deferred:**
  - Drag-and-drop reordering and drag-and-drop archive install.
  - A high-contrast theme.
  - Layout persistence (`ui_layout_state`).
  - Multiple installations per game in the UI.

## M3 — Plugin platform (≈ 4–5 weeks)

- `ModIt.Plugins.Protocol` + JSON Schemas; `ModIt.Plugins.Host` (discovery, manifest validation, compatibility, process supervision, StreamJsonRpc over stdio).
- **Spike first (week 1):** a .NET plugin running in an AppContainer with no capabilities plus a Job Object. Confirm the runtime starts, stdio works, and file and network access are actually denied. If this fails, choose the fallback (restricted token + low integrity), and document it.
- Brokers: fs (handles), net (allowlist + rate limit), secrets, kv, ui.notify/prompt, intents.
- Permission UI: install prompt, Plugins page, revoke, audit log.
- `ModIt.Plugins.Sdk` + fake-host test kit + `dotnet new` templates.
- Declarative UI renderer v1: core layout, content, and input components, `DataTable`, `Form`, bindings, actions, JSON Patch state.
- Port the M2 folder-game adapter to a first-party plugin, `modit.game.generic` (generic "copy these folders into the game dir" support). Add `modit.source.local`.
- Archive extraction moved into the sandboxed worker.

**Exit:** all game- and source-specific behavior lives in sandboxed plugins. Misbehaving test plugins can't crash the app or escape their permissions. Plugin API frozen as **v1.0-preview**.

### M3 status (2026-11-28): core of the platform implemented; several items deferred

- **Done and tested:**
  - **AppContainer sandbox** (`ModIt.Platform.Windows/AppContainerSandbox.cs`, the spike passed): no capabilities, an explicit inherited-handle list, minimal environment, a child-process ban and a Job Object (kill-on-close, memory limit, single process, UI limits). A real .NET probe process proves it can't read user files, list the profile or Documents, write outside its data folder (including its own code folder), connect to the internet or localhost, or start processes. The memory limit stops runaway allocation, and a hard-killed ModIt takes its plugins down with it.
  - **Protocol:** in-house JSON-RPC 2.0 over stdio with LSP framing, a 16 MiB limit, cancellation, timeouts and an incoming-concurrency cap (see DEPENDENCIES.md for why not StreamJsonRpc).
  - **Plugin host:**
    - Bundled-plugin install into the data folder (content-hashed).
    - Manifest validation: id, kind, SemVer, API range, entry-path containment, known permissions.
    - On-demand sandboxed start, a handshake with timeout, timeout-as-fault (the process is killed), a crash counter (disabled after 3 crashes, re-enable resets it), and stderr/log capture with size caps.
    - Brokers: archive read/list through unguessable, per-plugin, per-request handles; per-plugin key-value storage with quotas; a 200 requests/second rate limit.
    - An audit log; grants are effective only if declared, known and user-granted.
    - Third-party bundled plugins are not enabled automatically.
  - **SDK:** `GamePlugin`, `PluginRuntime`, and an in-memory `FakeHost` for plugin unit tests.
  - **First real plugin:** `modit.game.generic`, the "custom folder" game moved out of the core. It plans installs, removes wrapper folders, and reads READMEs through the broker.
  - **Core seam:** `IGameIntegrations` (the core never references plugins), with a fallback to saved install rules when a plugin is unavailable.
  - **Desktop:** "Add game" offers plugin game types. The Plugins page shows state, isolation, on/off, per-permission grant (with confirmation) and revoke, and recent activity.
  - **Tests:** 32 plugin/protocol/sandbox tests (escape attempts, forged/foreign/expired handles, path traversal, revoked and undeclared permissions, hang, crash loop, no-handshake/garbage/early-exit startups, flooding, invalid manifests) and 3 desktop plugin tests.
- **Deferred (not done):**
  - **Declarative UI renderer** (UI_ARCHITECTURE.md §4): plugins can't contribute screens yet.
  - **Moving archive extraction into the sandboxed worker:** still in-process, though validated.
  - **Brokered network access** and source plugins.
  - **Plugin signing**, registry, updates and revocation.
  - **SDK tooling:** `dotnet new` templates and `modit plugin pack/run`.
  - **Plugin process lifecycle:** idle shutdown, plus process mitigation policies (CFG, image-load restrictions, win32k lockdown).
  - **First-run consent:** a permission prompt for third-party plugins at install (today they start disabled and are enabled on the Plugins page).
  - **API freeze:** the plugin API is **not frozen** yet. It stays "v1 draft" until the UI and source contracts exist.

## M4 — First real game: R.E.P.O. + Thunderstore (≈ 3–4 weeks)

- `modit.source.thunderstore`: package index (cached, incremental), search, details, dependency strings, direct download with verification.
- `modit.game.repo`: detection, BepInExPack management, launch-redirect via Doorstop, install mapping, dependency auto-install, BepInEx cfg config forms, diagnostics.
- R.E.P.O. workspace: Installed, Browse, Updates, Config, Multiplayer (compare against a modlist).
- Import r2modman / Thunderstore Mod Manager profiles (read-only, copy-in) from the locally installed managers.
- Real-install validation on the dev machine's R.E.P.O.

**Exit:** a user can go from nothing to a modded R.E.P.O. session with a few clicks, switch profiles instantly, and remove everything cleanly.

### M4 status (2026-11-28): core flow implemented and validated on a real install

**Real-install validation (with the owner's approval, 2026-11-28):**
- **Setup:** used a scratch ModIt data folder; the game was never launched.
- **Detection and index:** Steam found R.E.P.O. at `steamapps\common\REPO`. The live Thunderstore index loaded through the sandboxed plugin (3 chunks, each hash-verified).
- **Download:** BepInExPack 5.4.2305 (669,238 bytes) was downloaded by the host.
- **Deploy:** a 22-file hard-link deployment (3 folders created). It took 0.12 s of operations, and verify reported it healthy. r2modman's pre-existing `winhttp.dll`, `doorstop_config.ini` and `.doorstop_version` were backed up first, even though they were byte-identical to BepInExPack's.
- **Purge:** run in a separate process. All 22 files and 3 folders were removed and the 3 originals restored.
- **Result:** a before/after fingerprint of all 895 files (2.1 GB) matched exactly, including path, size, SHA-256 and modified time, plus every folder.
- **Found and fixed during this pass:** test suites left AppContainer profiles in `%LOCALAPPDATA%\Packages`; tests now delete them.

- **Done and tested:**
  - **`modit.source.thunderstore`:**
    - Uses Thunderstore's `package-listing-index`: a gzipped list of content-addressed chunks. Each chunk is verified against the SHA-256 in its URL and cached by hash, and the index is refreshed at most every 30 minutes.
    - Search, resolve and download tickets. NSFW packages are hidden in Browse, and community categories (Client-side / Server-side) are shown as-is.
  - **`modit.game.repo`:**
    - Steam app 3241660 and `REPO.exe` check.
    - BepInExPack goes to the game root. Mods go to `BepInEx/plugins/<Owner-Name>/`, patchers to `BepInEx/patchers/<Owner-Name>/`, and config to `BepInEx/config/`, matching r2modman's layout.
    - Identifies local archives named `Owner-Name-x.y.z.zip`.
    - Launches with `steam://rungameid/3241660`.
  - **Host:**
    - `host/net.fetch`: HTTPS only, hosts limited to the manifest's `net.http` scope, redirects followed manually with every hop re-checked, size caps, at most 4 concurrent requests per plugin, audited.
    - Source adapter: the plugin returns a download ticket, the host downloads and checks the size, and the plugin never writes mod files.
  - **Core:**
    - Steam library detection (`libraryfolders.vdf` / `appmanifest`).
    - Install-from-source with dependency closure (dependencies first; one already installed at the pinned version or newer is reused) and provenance recorded.
    - Launch through an allow-listed URI launcher.
  - **Desktop:** Add Game finds R.E.P.O. through Steam. The workspace has a Browse section (search, Install with dependencies, auto-created "Default" profile), and Play offers to deploy first. The Plugins page shows each network permission's allowed hosts.
  - **Tests:** end to end through the real sandboxed plugins against a fake Thunderstore with the real response shapes:
    - dependency order and the BepInEx layout
    - backup and restore of a pre-existing `winhttp.dll`
    - no re-download of installed dependencies
    - chunk caching across restarts
    - corrupt-chunk rejection
    - a redirect to an unlisted host is blocked before any request is made
    - local-archive identification
    - Steam parsing
  - **Desktop:** Browse, Install and Play tests.
- **Differences from the design** (GAME_INTEGRATION_SPEC.md §3):
  - **Deployment:** R.E.P.O. mods are hard-linked into the game folder rather than launch-redirected per profile. The engine backs up existing loader files (for example from r2modman) and restores them on purge. Launch-redirect remains a possible later strategy.
  - **Thunderstore:** the listing index doesn't provide file hashes, so ModIt computes SHA-256 on download.
- **Not done yet:**
  - **Mod-load test:** check in-game that a mod deployed by ModIt actually loads. This needs a manual run of the game; the validation above didn't launch it.
  - **Uninstall cleanup:** removing a plugin's AppContainer profile when the plugin is uninstalled (there's no uninstall flow yet).
  - **r2modman import:** importing r2modman / Thunderstore Mod Manager profiles (format studied: `mods.yml`).
  - **Config forms:** BepInEx `.cfg` config forms, which need plugin UI contributions.
  - **Workspace extras:** an Updates view and the Multiplayer compare panel (with modlists in M5).
  - **Diagnostics:** for example duplicate plugin GUIDs from `LogOutput.log`.
  - **Browse polish:** icons and package pages in Browse.
  - **Thunderstore contact:** the courtesy contact before a public release (MOD_SOURCE_INTEGRATION_SPEC.md §5.1).

## M5 — Modlists and sharing (≈ 2–3 weeks)

- `.mwlist` 0.1 reader/writer, schema, exporter (config patching + secret stripping + preview), importer (resolution summary, manual checklist, flexible/exact), diff, revision history.
- Bundling with license enforcement.
- `modit://import?url=` deep links (with confirmation).
- Multiplayer compare (R.E.P.O.) via `.mwlist`.

**Exit:** two machines can reproduce the same R.E.P.O. profile from a shared file, with hash-verified results.

### M5 status (2026-11-28): core sharing implemented; links and bundling deferred

- **Done and tested:**
  - **`ModIt.Modlists`:** the `.mwlist` 0.1 model, reader and writer (plain JSON, or a zip with `modlist.json`), strict validation for untrusted files (size, counts, keys, SHA-256, plain file names, known dependencies and order entries, source references), a canonical `sha256:` hash and a diff.
  - **Export:** a profile is written with exact versions, archive SHA-256s and sizes, source references taken from the recorded provenance (local archives get none), the install-plan hash, enabled flags and the priority order. Re-exporting creates the next revision, chained to the previous one by hash.
  - **Import:**
    - Archives already in the store (matched by SHA-256) are reused. Others are downloaded from their original source through the source plugin and must match the listed SHA-256 when the listed version is used; a mismatch fails that mod and nothing different is installed.
    - Anything else needs a file from the user, and that file is checked against the listed hash.
    - Exact and flexible modes. A new profile is created, the import is recorded in history, and the profile is linked to the list.
  - **Compare:** a profile against a modlist (only in the list, only in the profile, different version, enabled differs, order differs). Useful for multiplayer.
  - **r2modman / Thunderstore Mod Manager import** (deferred from M4): the user picks a `mods.yml` or exported `.r2z`. Only that file is copied (or extracted with the usual safety checks) into a private temp folder, and the source plugin reads it through a one-request handle. Packages are then installed with their dependencies and disabled flags are kept. Parsed correctly against a real r2modman profile on the dev machine (18 mods), read-only.
  - **Desktop Modlists page:** save as modlist, open and import with a per-mod preview ("in your library / will be downloaded / needs a file" with **Choose file…**), import from another manager (label and file types supplied by the source plugin), compare, and history.
  - **Tests:** 18 format tests; 6 two-machine tests, including a byte-for-byte identical game folder after export → import → deploy on a second "machine", reuse without downloading, a file silently changed at the source being rejected, wrong/missing manual files, revision chaining, and "add the game first"; r2modman import through the real sandboxed plugin; a Modlists page view-model test.
- **Learned:** the Thunderstore plugin's permissions grew (it can now read a user-chosen profile file), so its version went to 1.1.0. Existing installs keep their old grants, and the new permission stays **denied until approved** on the Plugins page; this was verified on the dev machine.
- **Not done yet:**
  - **`modit://import?url=…` links:** these need a per-user protocol handler registration, which changes system configuration and so needs the owner's go-ahead, plus single-instance forwarding.
  - **Bundling mod files:** ModIt has no license data for archives, so every file is marked `redistribution: unknown` and nothing is bundled. Bundling waits for sources that provide license information.
  - **Unused format sections:** config files, optional component groups and instructions are defined in the format but not produced or applied yet.
  - **Update and diff in the app:** "update from newer revision" and a diff view on the page (the diff engine exists).
  - **Extension name:** `.mwlist` is still provisional (PROJECT_OVERVIEW.md §5).

## M6 — Skyrim Special Edition + Nexus Mods (≈ 6–8 weeks)

- `modit.game.skyrimse`: detection (Steam/GOG, AE content), hardlink deployment, plugin header parsing, load order (masters, ESL, limits), `plugins.txt` generation, INI overlays (with the OneDrive-redirected Documents case tested), SKSE/Address Library diagnostics, FOMOD XML wizard, BSA/BA2 indexing, conflict views, Data tree, tools launching, MO2/Vortex import.
- Built-in high-performance `LoadOrderList`, `ConflictMatrix`, `FileTree`. Performance budgets verified with a synthetic 2,000-mod / 3,500-plugin profile.
- Optional LOOT helper (GPL, out of process) after a license review of libloot and the masterlist data.
- `modit.source.nexus`: personal-key development mode, metadata, update checks, rate-limit compliance, `nxm://` hand-off flow, browser-assisted downloads, MD5 identify. **Start the Nexus app-registration conversation at the beginning of this milestone.**

**Exit:** a 300+ mod real Skyrim setup can be imported from MO2 or Vortex, managed, and purged safely. Load order validation and conflict views are correct against fixtures.

### M6 status (2026-11-29): Skyrim SE game plugin implemented; Nexus and the heavy tooling deferred

- **Done and tested:**
  - **`modit.game.skyrimse`** (sandboxed, permissions `fs.archive.read`, `fs.game.read`, `fs.game.deploy`):
    - Found through Steam (489830); `SkyrimSE.exe` required; launch through `steam://rungameid/489830`.
    - Three deploy roots: the game folder, `Data`, and `%LOCALAPPDATA%\Skyrim Special Edition` (via `${known:LocalAppData}`).
    - **Install mapping:** a `Data/` folder maps into Data, and wrapper folders (`MyMod_v2/Data/…`) are recognized. SKSE archives send their `Data` contents into Data and the loader and DLLs next to the game executable. Loose archives map into Data.
    - **FOMOD:** XML installers run in a host-rendered wizard (steps, groups, flags, file dependencies, priorities); C# script installers aren't run.
  - **Load order:** TES4 headers (ESM `0x1`, light `0x200`, `MAST`, `XXXX`) are read through the host. Implicit masters (Skyrim.esm, Update.esm, the DLC, and `Skyrim.ccc` entries that are present) come first, then masters, then other plugins by mod priority, with every plugin's masters moved before it.
  - **`Plugins.txt`** is generated at deploy time, always copied and never linked, so the game rewriting it can't change a staged file. It is deterministic (redeploying is a no-op), and purge restores the user's original file.
  - **Diagnostics:** missing master, master loaded after dependent, more than 254 full or 4,096 light plugins, unmanaged plugins, SKSE files missing or not used by the Steam launch, unreadable plugin. They appear in the deploy preview, as deploy warnings, and on the game Overview.
  - **New host contract:** `game/generateFiles` with **merged view handles** (the deploy root as it will look: disk + staged mods − removed mods), and `host/fs.readBytes` / `host/fs.readBytesMany`. The core stages generated files as a `[generated]` mod (a deterministic zip) through the normal journal, so they get crash recovery, verify and purge for free. `DesiredFile.ForceCopy` marks files that must not be hardlinked.
  - **Desktop:** a Load order section with indexes and diagnostics callouts on the Overview.
  - **Tests:** a full deploy, order, `Plugins.txt` and purge round trip through the real sandboxed plugin (fake game folder and fake LocalAppData), a FOMOD install with choices, and the 254-plugin limit with 255 plugins (this exposed the host's 200 req/s rate limit, hence the batched `fs.readBytesMany`).
  - **Validated on a real install (2026-11-29, with the owner's approval):** a vanilla Steam Skyrim SE/AE (build 24914197; 10 official and Creation Club plugins), using the opt-in `RealSkyrimValidation` test (`MODIT_REAL_SKYRIM=1`) and a generated test mod with no downloads. The implicit order came out as the official masters followed by the `Skyrim.ccc` entries that are present, including `_ResourcePack.esl`, with no diagnostics. The test plugins were hardlinked into Data and listed in `Plugins.txt`, and redeploying was a no-op. After purge the game folder matched exactly (files ≤ 32 MiB compared by SHA-256, larger ones by size and timestamp), and `Plugins.txt` was byte-identical with its original timestamp.
- **Not done yet:**
  - **Nexus Mods source:** this needs the owner to register an application with Nexus, or to use a personal API key in development mode. Either way ModIt never automates premium-only downloads; free users go through `nxm://` and the browser, and registering that handler needs the owner's go-ahead.
  - **FOMOD choices:** recorded per install (`staging_choices`), exported as `install.choices.fomod` and replayed on import; the wizard opens only when they no longer fit the installer.
  - **Load order editing:** manual reordering in the app, and LOOT (a GPL review is pending).
  - **Other Skyrim tooling:** BSA/BA2 indexing, the conflict matrix and Data tree, INI overlays, GOG detection, and executable-version checks for SKSE and Address Library.
  - **Launch:** SKSE launch (the host only allows `steam://` today) and MO2/Vortex import.
  - **Performance budget:** the 2,000-mod / 3,500-plugin budget is unverified.

## M7 — Minecraft + Modrinth (≈ 5–6 weeks)

- `modit.source.modrinth` (User-Agent, rate limits, hash lookup).
- `modit.game.minecraft`: instances, version manifest, Fabric/Quilt/NeoForge/Forge loader installation (sandboxed installers), Java runtime management, mod metadata parsing, resource/shader/data packs, side awareness, server pack export, `.mrpack` and CurseForge-zip import/export, launch through the official launcher profile.
- Submit the Minecraft Services API access application (for a possible native launch later).

**Exit:** create a Fabric instance with 50 Modrinth mods, export it as `.mrpack` and `.mwlist`, and launch it through the official launcher.

### M7 status (2026-11-29): Minecraft instances and Modrinth implemented; loader installation and launch deferred

- **Done and tested:**
  - **Core: whole-archive installs.** A plan's `keepArchive` deploys the archive file itself (a .jar or pack zip) instead of its contents. It's left out of the canonical plan JSON when unused, so existing plan hashes are unchanged.
  - **Core: game settings.** Game types declare settings (`GameTypeInfo.settings`); the user picks them when adding the game and can change them on the Overview. They're validated against the declared options and passed to `game/planInstall` and, as `context`, to `source/search|resolve|download`.
  - **Core: dependency handling.** Unpinned dependencies (`""`) are satisfied by any installed version. A source may name a package differently from the requested id (project id → slug).
  - **Core: download integrity.** The host verifies a download against the source's published SHA-512, when there is one.
  - **Core: import notes.** Foreign profiles carry notes about what wasn't imported.
  - **`modit.game.minecraft`:** instance folders; Fabric/Quilt/NeoForge/Forge jar metadata; loader-mismatch notes; resource and shader packs; data packs refused with an explanation; bundles.
  - **`modit.source.modrinth`:** filtered search with compatible version numbers; resolve with required dependencies (by slug); downloads from the CDN with SHA-512 checks; `.mrpack` import, and CurseForge app exports (`.zip` with `manifest.json` + `modlist.html`): each mod is found on Modrinth by its CurseForge slug (confirmed by title) or exact title, only if it has builds for the pack's loader and version, at the newest compatible version. CurseForge is never contacted; unmatched mods, resource packs and overrides are listed in import notes.
  - **Desktop:** settings prompts when adding a game, and a **Game settings** card with **Change…** on the Overview. Search uses the game's settings.
  - **Tests:** 5 end-to-end tests through the real sandboxed plugins against a fake Modrinth (filtering, dependencies, whole-jar hardlink deploy, purge, Quilt→Fabric builds, missing-version message, SHA-512 mismatch rejection, local jars, resource packs, data packs, `.mrpack` import). Also a desktop settings test and an opt-in read-only live Modrinth check, which passed against the real API.
- **Not done yet (some need the owner's decision):**
  - **Loader installation and launch:** done for instances ModIt creates. The owner approved all four loaders (2026-11-29). ModIt keeps its own `Minecraft/Install` folder as the official launcher's `--workDir` and never touches `.minecraft`. Still to do: picking loader versions other than the newest stable, and setting up existing instance folders.
  - **Export, import and diagnostics:** `.mrpack` export, server packs, applying modpack overrides, exact CurseForge file versions (would need the CurseForge API), and dependency/version diagnostics.
  - **CurseForge:** deferred by the owner. It needs an approved API key and a terms review (MOD_SOURCE_INTEGRATION_SPEC.md §5.4).
  - **Modrinth requirements before public release:** a public User-Agent with a project URL or contact, and honoring `X-Ratelimit-*` headers.
  - **Exit criterion:** the 50-mod launch criterion hasn't been demonstrated on a real launcher. No Minecraft instance on this PC was touched.

## M8 — Public alpha hardening (≈ 4 weeks)

- Code signing, Velopack (or an equivalent) signed updater, installer.
- Plugin registry v0 (a static, signed index is enough) + plugin updates + revocation list.
- Nexus app registration completed, or the Nexus plugin excluded from public builds.
- Fuzzing pass, threat-model review, diagnostics bundle, crash reporting (opt-in).
- User documentation, SDK documentation site, sample third-party plugin.

**Exit:** signed public alpha with R.E.P.O., Skyrim SE, and Minecraft support.

### Alpha reached (2026-11-29): a modded game client runs through ModIt

The owner defined the alpha as "a game successfully runs a modded client". It was proven on the real R.E.P.O. install with the opt-in `RealRepoValidation` test (`MODIT_REAL_REPO=1`), which uses the real services end to end:
- **Detect:** Steam detection of the game.
- **Download and install:** Thunderstore download of **REPOLib 4.5.1**, with **BepInExPack 5.4.2305** pulled in as its dependency.
- **Deploy:** 28 files hardlinked, and r2modman's 3 loader files backed up.
- **Launch:** through Steam, exactly like the Play button.
- **Proof:** BepInEx's own log showed `Loading [REPOLib 4.5.1]` and `Chainloader startup complete` 8 seconds after launch.
- **Restore:** the game was then closed politely and the folder restored. All 895 original files were byte-identical, including r2modman's `winhttp.dll` and `doorstop_config.ini`.

**Known gap:** restoring leaves the files the game itself created while modded (`BepInEx\LogOutput.log`, `BepInEx\config\*.cfg`, `BepInEx\cache\*`). That's deliberate, because ModIt never deletes data it didn't put there. Offering to tidy them up is a possible follow-up.

**Release decision:** the owner has decided ModIt stays private (shared with friends), so code signing, an updater, a public registry and CI are not needed.

### M8 status (2026-11-29): hardening done; signing, updates and hosting wait on owner decisions

- **Done and tested:**
  - **Plugin packages (`.mitplugin`):** the CLI creates keys, packs and verifies (`modit plugin keygen|pack|verify`). Packages are signed with ECDSA P-256 over a file manifest, and any added, missing or changed file fails verification. Installing from a file shows a consent dialog with the signature state and permissions, and installs the plugin turned off. Updates are pinned to the publisher's key, packages can't replace bundled plugins, and integrity is re-checked at every load.
  - **Registry v0 (client and tools):** a signed static index, verified against pinned root keys, with expiry and rollback protection and a cache used offline. It provides verified-publisher trust and hash-checked installs (`PluginRegistry`). Revocation by plugin version or publisher key stops plugins immediately and persists offline. `modit registry sign` signs an index.
  - **Hardening:** strict reading of all plugin messages, so `null`s can't crash the host. A fuzzing pass over 12 parsers found and fixed 7 bugs, and the dependency vulnerability scan is clean. Findings are in SECURITY_MODEL.md §12.
  - **Diagnostics:** a redacted diagnostics bundle (Settings, and `modit diagnostics`); local crash reports from unhandled exceptions. Opt-in by design: nothing is uploaded.
  - **Release build:** `scripts/publish.ps1` builds a release with the bundled plugins outside the repository, and signs it when given a certificate thumbprint. A framework-dependent build was verified to include all six plugins.
  - **Docs:** USER_GUIDE.md, SDK §9 (packaging, signing, registry), and the sample third-party plugin `samples/ModIt.Sample.HelloGame` with a walkthrough. It is used by the package tests.
  - **Version:** the app is now `0.8.0-alpha`, used for the User-Agent and the plugin host version.
  - **Tests:** package, registry and revocation tests through the real sandbox (3), diagnostics and redaction (2), 12 fuzz targets, plus all earlier tests.
- **Not done, waiting on owner decisions:**
  - **Code signing:** a certificate, or Azure Trusted Signing.
  - **Updater and installer:** Velopack or an equivalent, plus update hosting.
  - **Registry hosting:** a location, plus an offline root key generated and kept by the owner.
  - **Crash-report upload:** none exists, and none is planned without an owner decision.
  - **SDK docs site hosting.**
  - **Public contact for the Modrinth User-Agent.**
  - **CI** (vulnerability scan, fuzzing).
  - **Nexus:** there's no Nexus plugin, so "Nexus excluded from public builds" holds automatically.
- **Not done (engineering):**
  - **Registry UI:** registry browsing in the desktop app (pointless until a registry exists).
  - **Plugin folder protection:** read-only ACLs on installed plugin folders.
  - **AMSI scanning** of mod content.
  - **Known intermittent failure:** a timing-sensitive desktop test (`PluginUiTests.TurningPluginOff…`) failed once in a full run and passed on rerun.

## M9+ — Later

- Online services (optional accounts, modlist links, community lists, plugin publishing). These are designed as separate, replaceable services, and the app stays fully functional without them.
- CurseForge source (after API terms review).
- More games (Fallout 4, Starfield, Lethal Company, Valheim, Cyberpunk 2077, KCD2, Baldur's Gate 3, Stardew Valley…), mostly via the generic and Thunderstore plugins. See the owner's list below.
- Linux/SteamOS (Proton prefix awareness, bubblewrap sandbox, libsecret).
- Optional VFS deployment strategy research.
- Sandboxed web-panel UI escape hatch, if the component catalog proves insufficient.

### Games to support later (owner's list, 2026-12-01)

Not scheduled or in priority order yet. Many of these get their mods mostly from Nexus Mods, so they depend on the Nexus
integration.

| Game | Notes |
|---|---|
| The Sims 4 | Mods and custom content go in the Documents folder, not the game folder |
| Red Dead Redemption 2 / Red Dead Online | Story mode only. Modding Red Dead Online can get accounts banned, so ModIt should never deploy mods for online play |
| Dark Messiah of Might and Magic | |
| Cyberpunk 2077 | |
| S.T.A.L.K.E.R. Anomaly | A free standalone game built on Call of Pripyat, not sold on Steam. It and its mods come mostly from ModDB, and mods overwrite files in its `gamedata` folder |
| S.T.A.L.K.E.R. 2 | |
| Fallout 3 | Plugin load order, like Skyrim |
| Fallout: New Vegas | Plugin load order, like Skyrim |
| Fallout 4 | Plugin load order, like Skyrim |
| The Elder Scrolls IV: Oblivion | Plugin load order, like Skyrim |
| The Elder Scrolls IV: Oblivion Remastered | Plugin load order plus Unreal Engine mods |
| Stardew Valley | |
| Blade & Sorcery | |
| Ready or Not | |
| Dragon Age: Origins | |
| Far Cry 3 | |
| Kingdom Come: Deliverance | |
| Kingdom Come: Deliverance II | |
| Halo: The Master Chief Collection | Offline only: mods need the anti-cheat turned off, and online play must stay unmodded |
| Schedule I | |

---

## M1 status (2026-11-28): implemented

| Exit criterion | Result |
|---|---|
| 1. Tests green; engine line coverage ≥ 85% | 69 passed, 1 opt-in skipped. `ModIt.Installation` line coverage **85.8%** (branch 82.5%), Core 86.3%, Storage 90.3%. CI isn't set up yet (no remote). |
| 2. 1,000 random sequences end in a byte-identical purge | **Passed** (`MODIT_PROPERTY_RUNS=1000`, 233 s). The default CI run uses 60. |
| 3. Crash at every op → rollback = before, resume = after | **Passed** for both strategies at every `op-started`/`op-performed`/commit checkpoint, plus 3 real process-kill tests via the CLI. Scenario size is ~14 ops rather than 200. The checkpoints cover every op kind and chain. |
| 4. Malicious archives write nothing outside the root | **Passed**: zip-slip, absolute paths, drive letters, ADS, reserved names, symlinks (tar), duplicates, bombs, limits. No 7z/rar fixtures yet. |
| 5. 500 mods / 200k files deploy < 60 s; 10% switch < 10 s | **Passed** on the dev machine: full deploy **48.4 s**, switch **3.0 s**, purge 19.3 s (`MODIT_PERF=1`). |
| 6. No real game or repository referenced in `src/` | **Passed** (architecture test). |

Bugs found and fixed through testing: unsafe redo after group commit (the successor rule), undo deleting byte-identical originals, quarantine overwriting a preserved file, and the SharpCompress reader limitation. See TECHNICAL_DESIGN.md §6.3.1.

Known gaps carried forward: per-volume stores, snapshots ("restore to yesterday"), config overlays, multi-installation selection in the CLI, CLI coverage (36%), CI.

## Proposed first implementation milestone (M1) in detail

### Goal
Build and prove the **safety-critical core** without any UI or plugin complexity. These are the parts every later feature trusts.

### Scope

| Area | Deliverable |
|---|---|
| Solution | `ModIt.sln` with `ModIt.Core`, `ModIt.Storage`, `ModIt.Installation`, `ModIt.Archives`, `ModIt.Platform`, `ModIt.Platform.Windows`, `ModIt.Cli`, plus test projects; `Directory.Build.props` (nullable, warnings as errors, analyzers), Central Package Management, architecture tests |
| Storage | SQLite with migrations: `0001_initial` covering stores, games, installations, archives, mods, mod versions, stagings, staging_files, profiles, profile_mods, deployments, deployed_files, baseline_files, snapshots; separate `journal.db` |
| Platform | Known folders (via the Windows API), volume info, hardlink/copy primitives, file IDs, read-only ACL on staging |
| Content store | Import an archive → SHA-256 → content-addressed storage with dedup |
| Extraction | SharpCompress-based extraction **with full path validation and limits** (in-process for M1; moved to the sandboxed worker in M3, behind the same interface) |
| Install | A trivial *test game definition* (JSON: roots and a mapping rule) in the test and CLI layer only. It stands in for game plugins and is **not** a shipped feature. Staging keyed by (archive, planHash). |
| Deployment | Desired-state computation by priority, diff against the manifest and disk, journaled execution, hardlink and copy strategies, baseline capture of displaced originals, drift detection, profile switch, purge, snapshots |
| Recovery | Startup recovery scanner, rollback and resume |
| Jobs | A minimal job runner with progress and cancellation, plus a per-installation lock |
| CLI | `modit game add-test`, `modit archive import`, `modit profile create/list/enable/priority`, `modit deploy`, `modit purge`, `modit verify`, `modit recover` |
| Tests | Unit tests; property-based deploy/purge round trips (FsCheck); **crash-injection tests** that kill a child process at each journal step and then recover; path-validation tests with malicious archives (zip-slip, ADS, reserved names, bombs); migration tests |
| Docs | `DEPENDENCIES.md` (each package evaluated), updates to TECHNICAL_DESIGN.md with anything learned |

### Explicitly out of scope for M1
UI, plugins/IPC, network downloads, real games, modlists, load order, config overlays. These are deferred, not forgotten.

### Exit criteria
1. `dotnet test` is green in CI, and installation-engine line coverage is ≥ 85%.
2. Property test: 1,000 random sequences of (enable/disable/reorder/deploy/switch) followed by purge restore the fake game folder to **byte-identical** baseline, including pre-existing "original" files that mods overwrote.
3. Crash-injection: for every operation index in a 200-op deployment, killing the process and running `recover` (rollback) yields the pre-deployment state, and `recover --resume` yields the post-deployment state.
4. Malicious-archive suite: 0 files written outside the extraction root.
5. Deploying 500 synthetic mods / 200k files with hardlinks completes in under 60 s on the dev machine, and an incremental profile switch (10% different) completes in under 10 s.
6. No code references a specific real game or repository.

### Risks
- Hardlink semantics, such as editing-through-link and antivirus locking files, show up in M1 tests, which is intentional.
- SQLite write throughput for `staging_files` bulk inserts (mitigation: batched prepared statements in one transaction).

### Before starting M1, the project owner needs to:
1. Install Git, and move the folder out of OneDrive (or approve that we do the move).
2. Choose the license (recommendation: MPL-2.0 or Apache-2.0).
3. Confirm the solution structure in TECHNICAL_DESIGN.md §3.
