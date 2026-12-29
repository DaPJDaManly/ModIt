# ModIt

A universal, extensible, user-controlled mod manager for PC games. Licensed under the [Mozilla Public License 2.0](LICENSE).

**Status: 0.8.0-alpha.** ModIt is an early alpha, tested by a small group. There are no official releases yet, and builds aren't code-signed. To report a security problem, see [SECURITY.md](SECURITY.md).

**Not supported:** signing in to Nexus Mods (ModIt browses it through Nexus' public API; testers can install with their own personal API key until Nexus registers ModIt as an application), CurseForge downloads, Linux and macOS.

Implemented so far:
- **Core engine:** content store, safe archive extraction, transactional deployment with crash recovery, and profiles.
- **Desktop app.**
- **Sandboxed plugin platform.**
- **First real game:** **R.E.P.O.** (found through Steam, BepInEx layout, launch through Steam) with **Thunderstore** browsing and installation, dependencies included.
- **Modlists:** every game has a page of modlists. **Share Modlist** uploads one as a `.mwlist` to your group's GitHub repository, **Shared modlists** shows what the group shared, and importing (from there or a `.mwlist` file) is hash-verified with mods fetched from their original sources. You can also import r2modman / Thunderstore Mod Manager profiles and CurseForge modpacks.
- **Skyrim Special Edition:** found through Steam. Mods go into Data or next to the game (SKSE). The plugin load order is computed from plugin headers and `Plugins.txt` is written at deploy, with diagnostics such as missing masters and plugin limits. **Nexus Mods** can be browsed with the site's filters, with **View page**; testers can install with their own Nexus Mods personal API key, from Get mods or the site's Mod Manager Download button. FOMOD installers open a wizard, and modlists replay the choices. Not yet: signing in to Nexus Mods, or manual load-order editing.
- **Minecraft: Java Edition:** instance folders with a chosen mod loader (Fabric, Quilt, NeoForge, Forge) and Minecraft version. **Modrinth** browsing and installation is filtered to that loader and version, with dependencies and SHA-512 checks. Mods are deployed as .jar files; resource and shader packs are supported; Modrinth modpacks (.mrpack) can be imported. Not yet: installing the loader or launching (point an official-launcher installation at the instance folder), CurseForge.
- **Morrowind through OpenMW:** found through Steam. Mods go into Data Files, and the load order is written to OpenMW's `openmw.cfg` at deploy. OpenMW itself is downloaded from its official releases on the Tools page. FOMOD installers open a wizard. Not yet: playing through the original Morrowind.exe.
- **Chernobylite:** found through Steam. `.pak` mods and ReShade files from Nexus Mods go where the game reads them, in each modlist's own copy of the game.
- **Tools:** LOOT, xEdit and other tools a game needs are downloaded from their official GitHub releases, after you agree, and run from the Tools page.
- **Hardening for a public alpha:** signed third-party plugin packages (`.mitplugin`) with consent and tamper checks, a signed plugin registry client with revocation, diagnostics bundles and local crash reports (redacted, never uploaded), and a fuzzing pass over every parser of untrusted input. See the [user guide](documentation/USER_GUIDE.md).
- **Upload Files:** share your own mods, resource packs, shader packs and config files (you pick the file type, so friends get it in the right folder) through one or more GitHub repositories from a dedicated sidebar page; friends browse and install them in ModIt (no account needed), with requirements pulled from Thunderstore. Tokens are kept in Windows Credential Manager. See the user guide.

See [documentation/DEVELOPMENT_ROADMAP.md](documentation/DEVELOPMENT_ROADMAP.md).

## Start the app

```powershell
dotnet run --project src/ModIt.Desktop
```

To install ModIt, download **ModIt-Setup.exe** from the [latest release](https://github.com/DaPJDaManly/ModIt/releases) and run it. It downloads the newest ModIt, checks it against the release's SHA-256 file, installs it for your Windows account in `%LOCALAPPDATA%\Programs\ModIt` (no administrator rights), and adds Start menu and desktop shortcuts and an Apps & features entry. Run it again to update; your data in `%LOCALAPPDATA%\ModIt` is never touched. Releases are made with `scripts/publish.ps1 -Release`.

To get a portable copy you can run anywhere or give to a friend (includes its own .NET runtime, no install needed), run `scripts/publish.ps1 -Zip`: it writes `%LOCALAPPDATA%\ModIt-build\publish\<version>\ModIt.exe` and a zip next to it. Or build once (`dotnet build ModIt.slnx`) and run `%LOCALAPPDATA%\ModIt-build\artifacts\bin\ModIt.Desktop\debug\ModIt.exe`. Add `--home <folder>` to keep its data somewhere other than `%LOCALAPPDATA%\ModIt`.

In the app, open **My Games → Add game**, choose an empty test folder, create a profile, use **Install from file…** with a mod archive, then **Deploy**. **Restore game folder** undoes everything. The **Plugins** page shows each plugin, its sandbox status and its permissions. Custom folders copy archive contents 1:1, so don't point one at a real game installation yet.

## Build and test

Requirements: .NET SDK 10.0.4xx (pinned in `global.json`) on Windows. The Linux platform layer isn't written yet.

```powershell
dotnet build ModIt.slnx
dotnet test --solution ModIt.slnx
```

Build output goes to `%LOCALAPPDATA%\ModIt-build\artifacts` instead of the source tree, so cloud-synced folders don't churn. Set `MODIT_IN_TREE_BUILD=true` to build into `./artifacts` instead.

Opt-in heavy tests:

| Variable | Effect |
|---|---|
| `MODIT_PROPERTY_RUNS=1000` | Number of random deploy/switch/purge sequences (default 60) |
| `MODIT_PROPERTY_SEED=<n>` | Replay a specific random sequence |
| `MODIT_PERF=1` | 500 mods / 200,000 files performance test (several minutes) |

## Try the CLI

The M1 CLI works on a **developer test game**: any folder you point it at, with every archive file mapped 1:1 into that folder. It isn't real game support. Game plugins arrive in Milestone 3.

```powershell
$modit = "$env:LOCALAPPDATA\ModIt-build\artifacts\bin\ModIt.Cli\debug\modit.exe"
& $modit --home C:\temp\modit-home game add-test demo --path C:\temp\demo-game
& $modit --home C:\temp\modit-home install demo C:\temp\SomeMod.zip --name SomeMod
& $modit --home C:\temp\modit-home profile create demo main
& $modit --home C:\temp\modit-home profile add demo main SomeMod
& $modit --home C:\temp\modit-home plan demo main
& $modit --home C:\temp\modit-home deploy demo main
& $modit --home C:\temp\modit-home purge demo
```

Run `modit help` for all commands. Don't point the test game at a real game installation yet: M1 has no game-specific knowledge, such as plugin load orders or which folder files belong in.

## Repository layout

| Path | Contents |
|---|---|
| `src/ModIt.Platform`, `src/ModIt.Platform.Windows` | OS abstraction (hard links, volumes, known folders) |
| `src/ModIt.Storage` | SQLite library and journal databases, migrations, repositories |
| `src/ModIt.Archives` | Safe archive extraction (path validation, bomb limits) |
| `src/ModIt.Installation` | Content store, install plans, deployment planner, journaled executor, recovery |
| `src/ModIt.Core` | Application services façade (games, mods, profiles, deploy, verify, recover) |
| `src/ModIt.Cli` | `modit` command line |
| `src/ModIt.UI` | Design system: tokens (dark/light), icons, control styles |
| `src/ModIt.Desktop` | Avalonia desktop app: shell, pages, game workspace, jobs, notifications, crash-recovery prompt, Plugins page |
| `src/ModIt.Modlists` | The open `.mwlist` format: model, reader/writer, validation, hashing, diff |
| `src/ModIt.Plugins.Protocol` | JSON-RPC 2.0 over stdio, method contracts, plugin manifest and validation |
| `src/ModIt.Plugins.Sdk` | Plugin-author SDK (`GamePlugin`, `PluginRuntime`, `FakeHost` test kit) |
| `src/ModIt.Plugins.Host` | Plugin discovery/install, sandboxed processes, brokers, permissions, audit, core adapter |
| `plugins/games/ModIt.Game.Generic` | First-party "custom folder" game plugin |
| `plugins/games/ModIt.Game.Repo` | R.E.P.O. game plugin (BepInEx layout, Steam detection and launch) |
| `plugins/sources/ModIt.Source.Thunderstore` | Thunderstore source plugin (index, search, dependencies, downloads) |
| `tests/` | Unit, integration, crash-injection, randomized, process-kill, architecture and performance tests |
| `documentation/` | Architecture and specifications (start with [PROJECT_OVERVIEW](documentation/PROJECT_OVERVIEW.md)) |

## Documentation

New collaborator? Start with [CONTRIBUTING](CONTRIBUTING.md).

| Document | |
|---|---|
| [PROJECT_OVERVIEW](documentation/PROJECT_OVERVIEW.md) | Vision, investigation findings, key decisions |
| [TECHNICAL_DESIGN](documentation/TECHNICAL_DESIGN.md) | Stack, structure, installation engine |
| [PLUGIN_SDK](documentation/PLUGIN_SDK.md) | Plugin model and protocol |
| [GAME_INTEGRATION_SPEC](documentation/GAME_INTEGRATION_SPEC.md) | Game plugin contract; R.E.P.O., Skyrim SE, Minecraft designs |
| [MOD_SOURCE_INTEGRATION_SPEC](documentation/MOD_SOURCE_INTEGRATION_SPEC.md) | Source plugins, capabilities, per-repository rules |
| [DESIGN_RULES](documentation/DESIGN_RULES.md) | **The design authority for every screen** (read before any UI work) |
| [UI_ARCHITECTURE](documentation/UI_ARCHITECTURE.md) | Shell, design system, declarative plugin UI |
| [MODLIST_FORMAT](documentation/MODLIST_FORMAT.md) | `.mwlist` specification |
| [DATABASE_SCHEMA](documentation/DATABASE_SCHEMA.md) | SQLite schema |
| [SECURITY_MODEL](documentation/SECURITY_MODEL.md) | Threat model and sandbox |
| [USER_GUIDE](documentation/USER_GUIDE.md) | Using ModIt (alpha) |
| [DEVELOPMENT_ROADMAP](documentation/DEVELOPMENT_ROADMAP.md) | Milestones and status |
| [DEPENDENCIES](documentation/DEPENDENCIES.md) | Third-party package register |
