# ModIt — Technical Design

> Status: Design. Nothing here is implemented yet.

## 1. Architectural principles

1. **The core is game-agnostic and source-agnostic.** No game name, file extension, or repository URL is hardcoded in `ModIt.Core`. If code says "Skyrim" or "Nexus", it belongs in a plugin.
2. **The core owns every write to disk.** Plugins *decide* (what to install, where, in what order). The core *executes*, using journaled transactions. That keeps safety, rollback, and permission enforcement in one place.
3. **Everything is a reversible transaction.** Every change to a game directory comes from a journal entry and can be undone.
4. **Immutable content, mutable views.** Downloaded archives and extracted staging are immutable and content-addressed. Profiles are cheap *views* over them.
5. **UI is a client of services.** View models depend on service interfaces in `ModIt.Core`, never on storage or plugin internals. A CLI can drive the same services.
6. **Platform specifics sit behind `ModIt.Platform`.** Links, known folders, the sandbox, the registry, Steam/GOG/Epic discovery helpers, and protocol handler registration all have one Windows implementation now and a Linux one later.
7. **Honest features.** A capability that isn't implemented reports `NotSupported`, and the UI shows that. Nothing silently no-ops.

## 2. Technology stack evaluation

### 2.1 Runtime: .NET 10 (LTS) — keep

- LTS until November 2028. Migrate to .NET 12 LTS when it ships.
- Strengths for this project: a mature async I/O stack, `System.IO.Hashing` (XxHash3/128), built-in SHA-256, `System.Text.Json` source generators (fast, trimming/AOT-friendly), and NativeAOT for small helper processes such as the archive worker and the sandbox launcher.
- Risk: a self-contained desktop app plus per-plugin processes costs memory. Mitigations: lazy plugin start, idle shutdown, shared framework-dependent plugin runtime (see §5.3), and NativeAOT for hot helpers.

### 2.2 UI: Avalonia 12 — keep

| Option | Cross-platform | Maturity | Fit | Verdict |
|---|---|---|---|---|
| **Avalonia 12** | Win/Linux/macOS | High. MIT. Large ecosystem. Accessibility via automation peers (UIA on Windows, AT-SPI2 on Linux). | Rich styling, a composition renderer for smooth transitions, virtualization (`ItemsRepeater`, `TreeDataGrid`) | **Chosen** |
| WinUI 3 | Windows only | Medium | Good visuals, but it conflicts with the Linux goal | Rejected |
| WPF | Windows only | High | Dated, and Windows-only | Rejected |
| .NET MAUI | No Linux desktop | Medium | Wrong target set | Rejected |
| Web UI (Tauri/Electron + .NET backend) | Yes | High | Flexible UI, but two stacks, a heavier runtime (Electron), and a weaker native feel | Viable fallback; not chosen |

Notes:
- `TreeDataGrid` is the right base for Skyrim-scale lists (10k+ rows). We must confirm its licensing and version status at Milestone 1. Some Avalonia controls and tools moved into paid "Accelerate" offerings. **Rule: the shipped app may only depend on MIT/Apache-licensed Avalonia packages.** If a needed control is paid-only, we build our own virtualized grid on `ItemsRepeater`.
- Pin exact Avalonia versions. Upgrade deliberately, per milestone.

### 2.3 Storage: SQLite — keep

- `Microsoft.Data.Sqlite` (MIT) with the bundled e_sqlite3. Thin data access with **Dapper** (Apache-2.0) or hand-written readers. **Not EF Core:** the schema is performance-sensitive (millions of file rows for large Skyrim setups), and we want explicit SQL and explicit migrations.
- WAL mode, `synchronous=NORMAL` for the library and `FULL` for the journal tables (or a separate journal DB file with `FULL`).
- Location: `%LOCALAPPDATA%\ModIt\` on Windows, `$XDG_DATA_HOME/modit/` on Linux. **Never** in Roaming, OneDrive, or the game folder.
- Migrations: numbered SQL scripts embedded as resources and applied inside a transaction at startup, with a backup of the DB file taken first. See DATABASE_SCHEMA.md.

### 2.4 IPC: JSON-RPC 2.0 — keep. Named pipes — replace for plugins

- Library: **StreamJsonRpc** (Microsoft, MIT). It's well maintained, used by Visual Studio, and supports cancellation, progress (`IProgress<T>` mapping), and LSP-style header framing. Wire encoding: **JSON** (debuggable, language-neutral) with `Content-Length` framing. MessagePack is an optional later optimization for bulk data.
- **Transport: the child process's stdin/stdout** (anonymous pipes created by the host and inherited). Reasons:
  - The channel is private to the parent and child, so there's no name to squat and no handshake secret to manage.
  - It works unchanged inside an AppContainer. Named pipes would need DACLs granting the AppContainer SID.
  - It's identical on Linux.
  - It's the model LSP and DAP use, and it's familiar to plugin authors in any language.
- stderr is captured as the plugin's log stream.
- **Named pipes are still used for:** (a) single-instance activation (a second launch forwards its arguments to the running instance), and (b) protocol-handler hand-off (`nxm://`, `modit://`). These pipes are created with a DACL for the current user SID only, and messages are validated as untrusted input.

### 2.5 Plugin isolation — keep, with a defined sandbox

See SECURITY_MODEL.md. In short, one process per plugin, launched through a sandbox launcher into an AppContainer with no capabilities, inside a Job Object (kill-on-close, memory limit, no breakaway, UI restrictions). All file and network I/O is brokered.

**WebAssembly as an alternative sandbox** (Wasmtime, the component model). WASM offers capability security by design, and it's cross-platform with no OS tricks. It was rejected for v1 because .NET-to-WASM component tooling is still immature, plugins sometimes need to drive native tools (LOOT, Java, game launchers), and debugging is harder. The protocol is transport-agnostic, so a WASM plugin host can be added later without changing plugin semantics.

### 2.6 Other libraries (candidate list; each needs review before adoption)

| Need | Candidate | License | Notes |
|---|---|---|---|
| Archive read (zip, 7z, rar, tar) | **SharpCompress** | MIT | Pure managed. Solid 7z extraction can be slow. |
| Archive fallback / speed | **7-Zip** (`7z.exe`, out of process) | LGPL-2.1 + unRAR restriction | Bundle as a separate executable. The unRAR clause only forbids building RAR *compressors*. Needs a license notice. |
| Hashing | `System.IO.Hashing`, `System.Security.Cryptography` | MIT | XxHash3/XxHash128 for change detection, SHA-256 for integrity and modlists |
| MVVM | **CommunityToolkit.Mvvm** | MIT | Source-generated observable properties and commands |
| DI / hosting | `Microsoft.Extensions.Hosting` | MIT | Logging, configuration, options |
| Logging | `Microsoft.Extensions.Logging` + **Serilog** file sink | Apache-2.0 | Rolling files in `%LOCALAPPDATA%\ModIt\logs` |
| JSON Schema validation | **JsonSchema.Net** | MIT | Validate manifests, `.mwlist` files, and plugin UI documents |
| Version ranges | **NuGet.Versioning** or a custom SemVer implementation | Apache-2.0 | Plugin API ranges and mod versions. Note that mod "versions" are frequently not SemVer. |
| HTTP | `HttpClient` + `Microsoft.Extensions.Http.Resilience` | MIT | Per-source rate limiting via `System.Threading.RateLimiting` |
| Tests | xUnit v3, FluentAssertions alternative (**Shouldly**, BSD), Verify (snapshot) | Mixed permissive | FluentAssertions v8 changed to a commercial license, so avoid it. |
| Credential storage | Windows Credential Manager via P/Invoke, DPAPI | OS | Linux: libsecret via the Secret Service API |

**Dependency policy:** every new package needs an entry in `documentation/DEPENDENCIES.md` covering license, maintainer activity in the last 12 months, transitive dependency count, and security history. GPL/AGPL dependencies are not allowed in the core process (see the license decision in PROJECT_OVERVIEW.md §5). Use Central Package Management (`Directory.Packages.props`) with exact versions and lock files.

## 3. Solution structure (revised)

The proposed structure is close. The changes are: add a shared protocol contract, a platform layer, a design-system project, and a CLI. Fold "ModSources" into plugins plus a core abstraction. Turn "Security" into a sandbox layer and a permission service, instead of a grab-bag.

```
ModIt/
├─ src/
│  ├─ ModIt.Desktop/            Avalonia app: shell, navigation, view models, declarative view renderer
│  ├─ ModIt.UI/                 Design system: theme tokens, controls, icons (no app logic)
│  ├─ ModIt.Core/               Application services & domain model (games, profiles, mods, jobs, events)
│  ├─ ModIt.Storage/            SQLite access, migrations, repositories  (was ModIt.Database)
│  ├─ ModIt.Installation/       Content store, staging, deployment planner/executor, journal, backups
│  ├─ ModIt.Archives/           Archive abstraction; runs extraction in ModIt.Archives.Worker
│  ├─ ModIt.Archives.Worker/    Sandboxed NativeAOT extraction process (untrusted archives)
│  ├─ ModIt.Downloads/          Download queue, resume, verification, rate limits, watched-folder import
│  ├─ ModIt.Modlists/           .mwlist model, reader/writer, resolver, diff
│  ├─ ModIt.Plugins.Host/       Plugin discovery, manifests, process supervisor, RPC bridges, brokers
│  ├─ ModIt.Plugins.Protocol/   Wire contracts (DTOs, method names, JSON schemas) — shared by host & SDK
│  ├─ ModIt.Plugins.Sdk/        Plugin-author SDK (C#): base classes, host API proxies, test harness
│  ├─ ModIt.Platform/           Abstractions: links, known folders, sandbox, credentials, protocol handlers
│  ├─ ModIt.Platform.Windows/   Windows implementation (AppContainer, Job Objects, CredMan, registry)
│  ├─ ModIt.Platform.Linux/     (later) bubblewrap/landlock, libsecret, XDG
│  └─ ModIt.Cli/                `modit` command line: deploy, verify, export, import, diagnose
├─ plugins/
│  ├─ games/   ModIt.Game.Repo/  ModIt.Game.SkyrimSE/  ModIt.Game.Minecraft/
│  └─ sources/ ModIt.Source.Local/  ModIt.Source.Thunderstore/  ModIt.Source.Nexus/
│               ModIt.Source.Modrinth/  ModIt.Source.GitHub/  ModIt.Source.Url/
├─ schemas/       JSON Schemas: plugin manifest, ui document, .mwlist, profile export
├─ tests/
│  ├─ ModIt.Core.Tests/  ModIt.Installation.Tests/  ModIt.Storage.Tests/ …
│  ├─ ModIt.Plugins.Host.Tests/   (spawns real test plugins)
│  ├─ ModIt.IntegrationTests/     (fake game folders, crash-injection tests)
│  └─ fixtures/                   (small synthetic archives, fake game trees)
├─ tools/        Dev scripts (build, pack plugins, generate SDK docs)
├─ documentation/
├─ Directory.Build.props  Directory.Packages.props  global.json  ModIt.sln
```

**Dependency rules** (enforced by an architecture test, e.g., NetArchTest):

```
Desktop → UI, Core, (Plugins.Host via Core interfaces only)
Core → Storage, Installation, Downloads, Modlists, Plugins.Host, Platform   (interfaces)
Installation → Archives, Platform, Storage
Plugins.Host → Plugins.Protocol, Platform
Plugins.Sdk → Plugins.Protocol ONLY
Nothing → Desktop.   Nothing in src/ → plugins/.
```

## 4. Core domain model

| Concept | Description |
|---|---|
| **Game** | A game type known through a plugin (`skyrimse`, `repo`, `minecraft`). |
| **Game installation** | A concrete install on disk (Steam, GOG, Epic, Xbox, or manual path) with a detected version and store. A game can have several. |
| **Profile** | A named configuration bound to one installation: the enabled mod versions, priority order, load order, config overlays, launch settings, and deployment strategy. For Minecraft the game plugin presents profiles as *instances*. |
| **Mod** | A logical mod identity within ModIt's library (name, author, source references). |
| **Mod version** | A specific release. Links to one or more archives and one staged content tree. |
| **Archive** | An immutable downloaded file, stored by SHA-256 in the content store. |
| **Staged content** | The extracted, installer-processed file tree for a mod version plus installer choices. Immutable. Keyed by (archive hash, installer options hash). |
| **Deployment** | The realized state of a profile in a game's target folders, recorded file by file. |
| **Job** | A long-running operation (download, install, deploy, verify) with progress, cancellation, and a journal. |
| **Modlist** | A portable description of a profile (`.mwlist`). |

## 5. Subsystems

### 5.1 Jobs and events

- `IJobScheduler` runs jobs with priorities and concurrency limits per resource class: network per source, disk per volume, CPU for hashing.
- Every job reports structured progress (`stage`, `current`, `total`, `bytes`, `message`) and supports cancellation.
- Jobs that mutate disk acquire a **per-installation lock**. Two deployments to the same game can never run at once.
- A domain event bus (in-process) carries `ModInstalled`, `ProfileDeployed`, `PluginCrashed`, and similar events. Plugins can subscribe through RPC if they have the permission.

### 5.2 Download manager

- A queue with per-source concurrency and rate limits. Each source plugin declares its limits, and the host enforces them *in addition to* honoring `429` and `Retry-After` responses.
- Resumable downloads via HTTP Range into `%LOCALAPPDATA%\ModIt\downloads\partial\`. On completion: verify size and hash (if known), move into the content store, and record provenance (source, URL origin, time, response metadata).
- **Watched-folder import:** an optional `FileSystemWatcher` on the user's browser download folder, for user-assisted downloads (see MOD_SOURCE_INTEGRATION_SPEC.md §4). Files are matched against pending "awaiting manual download" entries by name pattern, size, and hash.
- Downloads never execute content. Archives are only opened by the sandboxed archive worker.

### 5.3 Plugin host

See PLUGIN_SDK.md and SECURITY_MODEL.md. Responsibilities: discovery, manifest validation, compatibility checks, signature verification, permission grants, process supervision (start on demand, health pings, restart with backoff, idle shutdown), RPC routing, brokered I/O, crash reporting, and plugin updates.

Runtime sharing: .NET plugins are framework-dependent on the `Microsoft.NETCore.App` runtime that ModIt ships privately (in `runtime\`). That keeps each plugin package small, and the host starts them with that `dotnet` host. NativeAOT plugins and plugins in other languages are allowed: the manifest gives the entry executable.

## 6. Installation engine

The most safety-critical subsystem.

### 6.1 Storage layout

```
%LOCALAPPDATA%\ModIt\
├─ modit.db                       library, profiles, plugins …
├─ journal.db                     write-ahead deployment journal (synchronous=FULL)
├─ store\
│  ├─ archives\ab\cd\<sha256>     immutable downloaded archives (content-addressed)
│  └─ staging\<stagingId>\…       immutable extracted+processed trees (read-only ACL)
├─ backups\<installationId>\
│  ├─ baseline\<sha256>           original game files displaced by deployments (content-addressed)
│  └─ snapshots\<snapshotId>.json manifest of a point-in-time deployment / config state
├─ profiles\<profileId>\          per-profile mutable data: config overlays, overwrite folder, saves (opt-in)
├─ downloads\partial\
├─ plugins\<pluginId>\<version>\  installed plugin packages (read-only)
├─ plugin-data\<pluginId>\        each plugin's private writable storage
└─ logs\
```

**Volume awareness:** hardlinks require the staging store and the game to be on the same NTFS volume. The store is therefore *per volume*: a `ModItStore` folder is created on each volume that hosts a managed game (location configurable, default `<volume>:\ModItStore`), and the library DB tracks which store holds what. If a hardlink can't be made, the engine falls back to copying and says so in the deployment report.

### 6.2 Pipeline

```
Acquire ─► Verify ─► Extract (sandbox) ─► Analyze ─► Install-plan (plugin) ─► Stage ─► Deploy-plan ─► Deploy (journal) ─► Verify
```

1. **Acquire:** the download manager or a local import produces an archive in the store with a SHA-256.
2. **Verify:** compare against the expected hash/size from the source or modlist. A mismatch quarantines the archive.
3. **Extract:** `ModIt.Archives.Worker` runs sandboxed with read access to the archive and write access to a temp folder only. It enforces path normalization (no `..`, no absolute paths, no ADS `:` names, no reserved device names, no symlink/junction entries), a size limit, a file-count limit, and a compression-ratio limit (zip-bomb protection).
4. **Analyze:** produce a file index (path, size, xxh128) and detect known installer formats (FOMOD `fomod/ModuleConfig.xml`, BepInEx `manifest.json`, Fabric `fabric.mod.json`, …). The game plugin is asked for recognizers.
5. **Install-plan:** the game plugin receives the analysis and returns an **InstallPlan**: a list of `(sourcePathInArchive → targetRoot + relativePath)` mappings, plus metadata (dependencies, version, plugin files, notes). For interactive installers (FOMOD), the plugin returns a declarative wizard (UI_ARCHITECTURE.md §6). The user's choices are recorded so reinstalls and modlists can replay them.
6. **Stage:** the core materializes the plan into an immutable staging folder (hardlinks from the extraction temp where possible). Staging is keyed by `(archiveSha256, planHash)`, so identical installs are shared across profiles.
7. **Deploy-plan:** for a profile, the core computes the **desired state**. It merges all enabled mods' staged trees by priority (higher wins), applies plugin-provided rules (e.g., "files under `Data/` go to the game's Data dir"), and adds generated files (e.g., `plugins.txt` produced by the game plugin). It then diffs that against the **current deployment manifest** and the **actual disk state** to produce a minimal operation list.
8. **Deploy:** execute through the journal (§6.3).
9. **Verify:** check deployed files against expectations, and report drift (files changed by the game or the user) as warnings, never silent overwrites.

### 6.3 Journal, rollback, and recovery

Every deployment is a transaction:

```
BEGIN txn (installation, profile, strategy) → journal row state=Planned with full op list
for each op (ordered: backups first, then removals, then additions):
    record op state=Started (fsync)
    perform op idempotently
    record op state=Done
COMMIT → write new deployment manifest, txn state=Committed
```

Operations: `BackupOriginal(path → baseline/sha)`, `RemoveDeployed(path, expectedHash)`, `Link(staged → target)`, `Copy(staged → target)`, `RestoreOriginal(baseline/sha → path)`, `WriteGenerated(content → path)`, `CreateDir`, `RemoveDirIfEmpty`.

- **Never overwrite an untracked file.** If a target exists and isn't in the current deployment manifest, it's an *original or foreign* file. It's moved to the baseline backup (content-addressed) before anything replaces it, and the move itself is journaled.
- **Removal checks hashes.** A deployed file is only deleted if it still matches what we deployed. If the user or game modified it, it's moved to the profile's `overwrite\` folder instead and reported.
- **Crash recovery:** on startup, any transaction that isn't `Committed` or `RolledBack` is found. The user is offered **Roll back** (default: undo the `Done` ops in reverse, using the journal) or **Resume**. Each op is idempotent, so replay is safe.
- **Purge:** "Undeploy everything" restores the game to its baseline using the manifest and backups. This must work even if every plugin is broken. It's core-only logic, also exposed in `modit.exe purge`.
- **Snapshots:** before every deployment, the previous manifest is kept as a snapshot (the last N, configurable), allowing "restore to yesterday".

### 6.3.1 Implementation notes from Milestone 1

These were learned while building and testing the engine. They refine §6.3.

- **Group commit.** Marking every op `started`/`done` with its own fsync'd transaction would mean ~2 fsyncs per file, about 400k for a 200k-file deployment. Ops are marked in batches of 256 instead: the whole batch goes `started` (durable), the batch runs, then the whole batch goes `done`. This is only safe because every op is **idempotent on redo** and **tolerant on undo**.
- **Successor rule.** Batching means a resumed transaction can redo an op whose *successor on the same path* already ran (e.g., redo `backup` after the mod file was already linked in). Redoing it naively would back up the mod file as the "original". The crash-injection tests caught exactly this. On resume, an op that was `started` is treated as complete if the last op for its path has visibly taken effect (content hash, *and* hard-link count for link vs. copy) and the op's own durable facts exist (backup blob or quarantined copy). Facts that must survive a crash (backup location and hash, link→copy fallback, remove→quarantine conversion) are written with an individual `UpdateOp` *before* the destructive step.
- **Undo never deletes an un-displaced file.** Undoing a link/copy skips deletion when the backup/quarantine that should have moved the original out of the way hasn't durably happened. That covers mod files that are byte-identical to the original they replace.
- **Hard links share content with staging.** Editing a hard-linked deployed file in place also edits the staged copy (same file). `verify` detects this (staging hash mismatch). `verify --repair` rebuilds staging from the immutable archive, then force-redeploys the affected paths, keeping the user's edited file in the overwrite folder. Corrupt stagings block deploys until repaired. The `copy` strategy avoids the issue at the cost of disk space.
- **Parallel file operations.** Runs of link/copy/remove ops with distinct targets execute with bounded parallelism (≤ 8). Ordering-sensitive ops (mkdir, rmdir, backup, restore, quarantine) stay sequential. This took a 20k-file deploy from 6.0 s to 3.9 s of operation time on the development machine. Per-file cost is dominated by NTFS and real-time antivirus scanning.
- **Not yet done:** per-volume content stores (§6.1). M1 uses one store in the data directory and falls back to copying across volumes, and the deployment report lists every fallback. Snapshots (§6.3, "restore to yesterday") and config overlays (§7) are deferred.

### 6.4 Deployment strategies

Strategies are provided by the core, and a game plugin declares which ones it supports and prefers:

| Strategy | How | Pros | Cons | Typical use |
|---|---|---|---|---|
| **Hardlink** | NTFS hardlink from staging into the game dir | Instant, no extra space, the game sees real files | Same volume only; editing a hardlinked file in place edits staging (mitigated by a read-only ACL on staging plus drift detection) | Skyrim, most loose-file games |
| **Copy** | Copy files | Universal | Slow, uses disk space | Cross-volume, games that dislike links |
| **Symlink** | File symlinks | Cross-volume | Needs Developer Mode or admin on Windows; some games resolve them oddly | Opt-in |
| **Launch-redirect** | Don't touch the game dir (or only a loader stub); launch with arguments or env pointing at the profile folder | Perfect profile isolation, zero game-dir pollution | Only works if the game or loader supports it | R.E.P.O. (BepInEx doorstop), Minecraft (`--gameDir`) |
| **VFS** (future, optional) | Hook-based or driver-based overlay | Game dir untouched for any game | Anti-cheat risk, Windows-only, injection or driver complexity | Deferred; investigated in a later milestone |

**Profile switching** for hardlink/copy deployments means computing a diff from the current profile's manifest to the new one and applying it as one transaction. Typically that's seconds, even for large setups, because only differences move.

### 6.5 Conflict detection

- **File conflicts:** the deploy-plan knows, for every target path, all providers in priority order. The winner is deployed and the losers are recorded. The UI surfaces this per mod ("overwrites 132 files from X, overwritten by Y in 4 files").
- **Semantic conflicts:** game plugins add their own (Skyrim record-level hints from LOOT metadata, Minecraft mod incompatibility declarations, Thunderstore version conflicts).
- **Dependency resolution:** the core provides a generic resolver (a version-constraint graph with SemVer and "loose" version comparators). Game and source plugins supply the dependency edges.

### 6.6 Hashing strategy

- SHA-256 for archives (identity, modlists, verification against sources that publish SHA-1/SHA-512/MD5: we compute those as well when a source needs them).
- XxHash128 for file-level change detection (staging indexes, drift detection). It's fast enough to rescan Skyrim Data in seconds.
- Hash caches key on `(path, size, mtime, fileId)` to avoid re-hashing.

## 7. Configuration management

- Game plugins declare **config documents** (INI, JSON, TOML, YAML, CFG, Java `.properties`, BepInEx `.cfg`) with file locations and optional schemas.
- Per-profile config is stored as an *overlay*: either the full file, or a structured patch for formats the core can parse. It's applied at deploy (or launch) time through the same journal. The user's original config is captured in the baseline.
- The core ships parsers for INI, JSON, TOML, and BepInEx CFG. That lets the host render generic config editors and plugins avoid shipping parsers. Plugins can provide schemas (types, ranges, descriptions) for rich editors.

## 8. Launching

- Game plugins return a **LaunchPlan**: executable (or store URI such as `steam://rungameid/…`), arguments, environment, working dir, pre-launch deploy requirement, and post-exit hooks.
- The core launches directly. It does *not* inject into the game. Plugins cannot spawn arbitrary processes. Launches go through the core and require the `process.launch.game` permission, scoped to executables inside the game installation or declared tool paths.
- Prefer launching through the store client when the game requires it (Steam DRM). For launch-redirect strategies, arguments carry the profile path.

## 9. Error handling and diagnostics

- Every user-visible error has a stable code (`MIT-INSTALL-0012`), a plain-language message, technical details, and suggested actions.
- A "Diagnostics bundle" export: logs, environment, plugin versions, redacted settings, and the last journal. **Secrets and the user's name in paths are redacted.**
- Plugin crashes are isolated. The plugin's UI regions show an error panel with a restart button, and the rest of the app keeps working.

## 10. Cross-platform readiness checklist

- Use `Path` APIs only, with no `\` literals. Treat case sensitivity as a property of the target volume.
- Every Windows API lives in `ModIt.Platform.Windows`.
- Steam on Linux/SteamOS: games run under Proton, and Bethesda INIs live in the Proton prefix (`compatdata/<appid>/pfx/...`). Game plugins must ask the core's `IKnownLocations` service, which understands Proton prefixes, instead of assuming Windows paths.
- Hardlinks work on Linux file systems. The sandbox maps to bubblewrap + seccomp/Landlock, and credentials to libsecret.

## 11. Testing strategy

| Layer | Approach |
|---|---|
| Installation engine | Property-based tests (random mod sets and priorities → deploy → purge → byte-identical baseline). **Crash-injection tests:** kill the process at every journal step and assert recovery restores a consistent state. |
| Storage | Migration tests from every historic schema version. |
| Plugin host | Real child-process tests with test plugins: misbehaving (hangs, floods, crashes, out-of-scope requests), version mismatch, permission denial. |
| Source plugins | Recorded HTTP fixtures. No live network calls in CI. Separate opt-in live smoke tests. |
| Game plugins | Synthetic fake game trees. Plus manual test passes against the real installs on the dev machine (REPO, Skyrim SE, Minecraft). |
| UI | View model unit tests. Avalonia headless tests for the declarative renderer. Accessibility checks (automation names on every interactive control). |
| Architecture | Dependency-rule tests (§3). |
