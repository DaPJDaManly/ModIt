# ModIt — Project Overview

> Status: **Architecture phase.** No application code exists yet. This document set (see the index below) is the output of the initial investigation (2026-11-28). Anything described here is a design, not a working feature, unless marked otherwise.

## 1. What ModIt is

ModIt is a standalone desktop application for managing mods for PC games. It is meant to be a platform, not a downloader: the core knows how to store, verify, deploy, back up, and share mod files. **Game plugins** teach it how individual games work, and **source plugins** teach it how individual mod repositories work. Each game gets a management environment shaped for its own modding ecosystem.

### Goals

| # | Goal | What it means in practice |
|---|------|---------------------------|
| G1 | **User control and ownership** | Works fully offline and without an account. Every file is recoverable. Original game files are never modified irreversibly. |
| G2 | **Game-appropriate experiences** | R.E.P.O. gets a clean Thunderstore/BepInEx view. Skyrim gets load order, conflicts, and diagnostics for thousands of mods. Minecraft gets instances. |
| G3 | **Extensibility without rebuilding** | Adding a game or a repository means writing a plugin against a versioned SDK. No changes to the core. |
| G4 | **Safety** | Third-party plugins run sandboxed, out of process, with declared and user-approved permissions. |
| G5 | **Respect for sources** | Each repository is integrated only through the methods it permits. Where a site requires a manual step, ModIt makes that step convenient instead of working around it. |
| G6 | **Reproducible sharing** | `.mwlist` modlists describe an installation precisely enough to rebuild it, without redistributing files the sharer has no right to redistribute. |
| G7 | **Commercial-grade polish** | Fast, accessible, consistent, with a dark theme by default, and approachable for beginners without hiding expert tools. |

### Non-goals (for now)

- Hosting mod files ourselves. ModIt is not a repository.
- Bypassing any repository's authentication, premium tier, rate limits, or author restrictions.
- Game patching or cracking, DRM circumvention, anti-cheat evasion, or online cheating tools. Game plugins for multiplayer titles must warn when mods are known to be unsafe online.
- Mod *authoring* tools (e.g., xEdit-style record editing). We may integrate external tools, but we won't rebuild them.
- macOS. Linux and SteamOS are **future** targets, and we design for them now, but Windows ships first.

## 2. Investigation summary

### 2.1 Development environment (inspected 2026-11-28)

| Item | Finding | Implication |
|------|---------|-------------|
| OS | Windows 11 Pro 26200, x64 | Primary target matches the dev machine. |
| .NET | SDK 10.0.403 (+ 9.0.319), runtime 10.0.14 | .NET 10 is the current LTS release (supported to Nov 2028). We target `net10.0`. |
| Visual Studio | Installed | Usable for debugging. A `dotnet` CLI build must also work for CI. |
| **Git** | **Not installed** | **Blocker for serious development.** Install Git before Milestone 1. |
| Node | Not installed | Not needed. |
| Java | Oracle Java 27 | Useful for Minecraft testing. ModIt must still manage its own Java runtimes per Minecraft version. |
| Hardware | Ryzen 7 9800X3D, 31 GB RAM, ~180 GB free on C: | No constraints. |
| **Project location** | `C:\Users\...\OneDrive\Documents\ModIt` | **Problem.** OneDrive sync fights with `bin/obj` churn, Git object files, SQLite locks, and hardlinks. Move the repo to a non-synced path (e.g., `C:\dev\ModIt`) before code is written. |
| Documents folder | Redirected into OneDrive | Real-world finding that affects design: Bethesda games keep INIs and `plugins.txt`-adjacent data under `Documents\My Games`. ModIt must resolve known folders through the OS API (`SHGetKnownFolderPath`), never by string-building `%USERPROFILE%\Documents`. |
| Test games present | **R.E.P.O.**, **Skyrim Special Edition**, Minecraft (`.minecraft`), plus Kingdom Come: Deliverance II, GTA IV, Ready or Not, Halo MCC, Deadlock, and others | All three reference games are installed locally, so we can test against real installs. |
| Existing managers present | r2modman, Thunderstore Mod Manager, Vortex, Mod Organizer 2, CurseForge | Good test fixtures for "import from other manager" features, and good comparison targets. |

### 2.2 Technology stack verdict (details in TECHNICAL_DESIGN.md §2)

| Proposed | Verdict | Notes |
|----------|---------|-------|
| C# / modern .NET | **Keep** (.NET 10 LTS) | Strong fit for a desktop app plus out-of-process plugins. NativeAOT is available for small, fast-starting helper processes. |
| Avalonia UI | **Keep** (Avalonia 12.x) | The only mature cross-platform .NET desktop UI. Avalonia 12 added strong accessibility support, including a native Linux AT-SPI2 backend, and recommends .NET 10. MIT licensed. |
| SQLite | **Keep** | Via `Microsoft.Data.Sqlite`, in WAL mode, stored in `%LOCALAPPDATA%` (never a synced folder). |
| JSON-RPC | **Keep** | JSON-RPC 2.0 using `StreamJsonRpc` (Microsoft, MIT). |
| Windows named pipes | **Change** | Plugin IPC should use **stdio pipes inherited by the child process**, as the Language Server Protocol does. This avoids pipe-name squatting, pipe ACL work inside AppContainer, and authentication handshakes, and it works the same on Linux. Named pipes remain only for single-instance activation and `nxm://`-style protocol hand-off, ACL'd to the current user. |
| Isolated plugin processes | **Keep, with stronger rules** | Plugins get **no direct file system or network access**. All I/O goes through brokered host APIs scoped by declared permissions. On Windows, plugins run in an AppContainer (or a restricted, low-integrity token as a fallback) inside a Job Object. |
| Modular installation engine | **Keep** | Content-addressed archive store, immutable staging, transactional deployment with a write-ahead journal. |

### 2.3 Major problems found in the brief, with recommendations

1. **"Custom UIs per game" conflicts with "plugins must not inject code into the app."** An out-of-process plugin cannot hand Avalonia a control. **Recommendation:** a *declarative, host-rendered UI system*. Plugins describe screens as trees of components from ModIt's design system, plus data bindings and actions. The host renders them natively. First-party plugins (Skyrim, R.E.P.O., Minecraft) must use the same API. That is how we prove the API is rich enough. See UI_ARCHITECTURE.md.
2. **A virtual filesystem is not one decision.** Hook-based VFS (MO2's USVFS) injects into the game process. That conflicts with anti-cheat and is Windows-only. Kernel-driver VFS (WinFsp/Dokan) adds a driver install and licensing questions. **Recommendation:** make deployment *strategies* pluggable. Ship *hardlink* (default), *copy*, and *launch-redirect* (where the game or loader can be pointed at a profile folder: BepInEx doorstop, Minecraft `--gameDir`). Treat hook or driver VFS as a later, optional, Windows-only strategy. See TECHNICAL_DESIGN.md §6.
3. **Not every repository allows direct downloads, and some don't allow third-party apps at all without approval.** Nexus Mods requires app registration before public release, and free users must start downloads on the website. CurseForge requires an API key and honors a per-project "allow third-party distribution" switch. Mojang now allow-lists new apps that use Minecraft authentication. **Recommendation:** a first-class *source capability model* and a *user-assisted download* flow. See MOD_SOURCE_INTEGRATION_SPEC.md.
4. **The Minecraft launch flow depends on Microsoft account authentication**, and new Azure apps need Mojang approval. **Recommendation:** v1 manages instances and launches through the **official Minecraft Launcher**, by writing a launcher profile with a custom game directory. We apply for API access in parallel, and a native launcher becomes an option later.
5. **LOOT and other GPL tools.** libloot is GPL-3.0. If ModIt's own license is not GPL-compatible, LOOT must stay out of the core process. Out-of-process plugins solve this naturally: the Skyrim plugin, or a separate LOOT helper, can be GPL-licensed and talk to the core over IPC.
6. **Scope risk.** The brief describes years of work. The roadmap (DEVELOPMENT_ROADMAP.md) puts a stable core first (store, journal, deployment, profiles, plugin host), then one simple game end-to-end (R.E.P.O.), then the hard ones.

## 3. Architecture at a glance

```
┌────────────────────────────── ModIt.Desktop (Avalonia) ──────────────────────────────┐
│ Shell: Home · My Games · Modlists · Downloads · Plugins · Community · Settings        │
│ Design system (ModIt.UI)  ·  Declarative view renderer  ·  Notifications · Jobs        │
└───────────────┬───────────────────────────────────────────────────────────────────────┘
                │ in-process service interfaces (no UI types cross this line)
┌───────────────▼──────────────────── ModIt.Core (application services) ────────────────┐
│ Games/Profiles · Mod library · Jobs & progress · Modlists · Permissions · Events      │
├──────────────┬───────────────┬──────────────────┬───────────────┬─────────────────────┤
│ Storage      │ Installation  │ Download manager │ Plugin host   │ Platform abstraction │
│ (SQLite +    │ engine (store,│ (resumable,      │ (process mgr, │ (Windows / Linux:    │
│  CAS store)  │ staging,      │  rate-limited,   │ JSON-RPC,     │  links, known dirs,  │
│              │ deploy,       │  hash-verified)  │ brokers,      │  sandbox, registry)  │
│              │ journal)      │                  │ sandbox)      │                      │
└──────────────┴───────────────┴──────────────────┴───────┬───────┴─────────────────────┘
                                                          │ JSON-RPC 2.0 over stdio, per plugin
                     ┌────────────────────┬───────────────┼──────────────────┬───────────────┐
                     ▼                    ▼               ▼                  ▼               ▼
               game.skyrimse        game.repo      game.minecraft     source.nexus   source.thunderstore …
              (sandboxed proc)   (sandboxed proc)  (sandboxed proc)  (sandboxed proc) (sandboxed proc)
```

## 4. Document index

| Document | Contents |
|----------|----------|
| [TECHNICAL_DESIGN.md](TECHNICAL_DESIGN.md) | Stack evaluation, solution structure, subsystems, installation engine, deployment strategies, data locations, dependency policy |
| [PLUGIN_SDK.md](PLUGIN_SDK.md) | Plugin model, manifest, lifecycle, JSON-RPC protocol, host APIs, versioning, SDK usage |
| [GAME_INTEGRATION_SPEC.md](GAME_INTEGRATION_SPEC.md) | The game plugin contract, plus reference designs for R.E.P.O., Skyrim SE, and Minecraft |
| [MOD_SOURCE_INTEGRATION_SPEC.md](MOD_SOURCE_INTEGRATION_SPEC.md) | The source plugin contract, the capability model, and per-repository findings and rules |
| [UI_ARCHITECTURE.md](UI_ARCHITECTURE.md) | Shell, design system, declarative extension UI, performance, accessibility |
| [MODLIST_FORMAT.md](MODLIST_FORMAT.md) | The `.mwlist` specification |
| [DATABASE_SCHEMA.md](DATABASE_SCHEMA.md) | SQLite schema and migration strategy |
| [SECURITY_MODEL.md](SECURITY_MODEL.md) | Threat model, permissions, sandboxing, secrets, update integrity |
| [DEVELOPMENT_ROADMAP.md](DEVELOPMENT_ROADMAP.md) | Milestones, exit criteria, and the proposed first milestone |

## 5. Decisions still needed from the project owner

These have long-term consequences and are not decided in these documents:

1. **ModIt's own license.** Options are open source (GPL-3.0, MPL-2.0, or MIT/Apache-2.0) or proprietary. This affects whether we can ever link GPL code in-process, what plugin authors can do, and how repositories treat us (some, like Nexus, are more welcoming to open-source managers). Our recommendation: **MPL-2.0 or Apache-2.0 for the core and SDK.** These are permissive enough for third-party plugins, and they work with GPL helpers as long as those stay out of process.
2. **The `.mwlist` name.** "mw" doesn't obviously connect to "ModIt". `.moditlist` or `.mdl` are alternatives. The spec is written so the extension can change before 1.0.
3. **Online services scope and hosting.** Who runs the link-sharing and community backend, and when. The core is designed to never depend on it.
4. **Code signing.** We need an Authenticode certificate (or Azure Trusted Signing) before public builds, or SmartScreen will warn every user.
