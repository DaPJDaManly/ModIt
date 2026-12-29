# ModIt directory architecture

How ModIt lays out games and modlists on disk: what it was, what it is now, and how existing installations move over.
`src/ModIt.Core/GameDirectories.cs` owns all of it; nothing else builds these paths.

## 1. Before (audit)

Everything lived in the data folder (`%LOCALAPPDATA%\ModIt`, or `--home` / `MODIT_HOME`):

| Path | What | Created by |
|---|---|---|
| `modit.db`, `journal.db` | Library (games, installations, profiles = modlists, mods, stagings, deployed files) and the deploy journal | `ModItApp.Open` |
| `store\archives\<sha>` | Each downloaded or added archive, once | `ContentStore` |
| `store\staging\<uid>\<root>\…` | Each mod version's files as installed (read-only): the authoritative copy | `ContentStore.Stage` |
| `backups\<installation>\baseline\<sha>` | Game files a deploy replaced | `DeploymentExecutor` |
| `overwrite\<installation>\<txn>\…` | Deployed files someone changed, kept when ModIt removed them | `DeploymentExecutor` |
| `games\<type>\Install` | A managed game's runtime (Minecraft: launcher, Java, versions) | `CreateManagedGame`, `SetUpManagedGame` |
| `games\<type>\Instances\<name>` | One folder per managed installation (each Minecraft modlist) | `CreateManagedGame` |
| `modlist-folders\<Game>\<Modlist> [id]` (or `X:\ModIt Modlist Folders\…` on the game's drive) | A Skyrim/Morrowind modlist's copy of the game folder, made at its first deploy | `ModlistFolders.cs` |
| `mods\<Game>\<Mod>` | Folder links (junctions) to each installed mod's staging, made on "Open mods folder" | `ModsFolder.cs` |
| `tools\<plugin>.<tool>`, `plugins`, `plugin-data`, `logs`, `sounds`, `locks`, `tmp`, `*.json` | Internals | various |

Per game:

- **Skyrim SE, Morrowind** (`ModlistFolder`): one installation (Steam's folder). Each modlist got its own copy of the game
  folder at first deploy; the installation's roots pointed at the deployed modlist's copy. Morrowind's `openmw.cfg`
  `data=` line followed it.
- **Minecraft** (managed): each modlist is its own game registration with its own installation, the instance folder
  (`mods`, `config`, `resourcepacks`, `shaderpacks` …), plus a shared runtime.
- **R.E.P.O., custom folders**: one installation, mods deployed straight into it.

Problems: modlists of different games lived under different, inconsistently named folders; Skyrim's game copy only
appeared at the first deploy; Minecraft's instances and runtime were mixed under one folder; the mods view used
links, not files; there was no per-modlist mods, profile or overwrite folder.

## 2. Now

```
<data folder>\
  Games\                                  (made with the first game; nothing before)
    <Game>\                               (made when the game is added; empty until a modlist exists)
      .modit-game.json                    (the game's id, so renames and lookups never rely on the name)
      <Modlist>\                          (made when the modlist is created or imported)
        .modit-modlist.json               (the modlist's id and game)
        …the game's own layout (from its plugin)…
  runtimes\<type>\Install                 (a managed game's runtime, e.g. Minecraft's launcher; internal)
  store\, backups\, tools\, … (internals, unchanged)
```

Each game's plugin defines its modlist layout (`GameTypeInfo.ModlistLayout`, plus `ModlistFolder` for the game copy):

| Game | Modlist folder |
|---|---|
| Skyrim SE | `root\` (the modlist's own game folder: the game, then its mods in `Data` and next to `SkyrimSE.exe`), `mods\<Mod>\` (each of its mods' files), `profiles\` (its `plugins.txt`), `overwrite\` |
| Morrowind | `root\` (game copy with its `Data Files` mods), `mods\<Mod>\`, `profiles\` (its `openmw.cfg`), `overwrite\` |
| Minecraft | the instance itself: `mods\`, `config\`, `resourcepacks\`, `shaderpacks\` (the game adds `saves\` and the rest when it runs) |
| R.E.P.O. | `root\` (game copy with BepInEx and its plugins), `mods\<Mod>\`, `overwrite\` |
| Custom folder | `mods\<Mod>\`, `overwrite\` (mods are still deployed into the folder you chose: ModIt doesn't know how to start the game from a copy) |

A modlist folder holds only that modlist: the mods in it (and nothing from other modlists), the game's own files in
its copy, what the game integration generates for it, and its metadata. No links that pretend to be files: hard links
*are* files (Explorer, games and tools see ordinary files).

### Lifecycle (all in `GameDirectories`)

| Action | On disk |
|---|---|
| First start | Nothing under `Games` (the folder doesn't exist). |
| Add a game | `Games\<Game>\` with its id file. |
| Remove a game | Asked first (the app). Its modlist folders go; the original installation (e.g. Steam's folder) is never deleted. |
| Create / import a modlist | `Games\<Game>\<Modlist>\`, built as `<Modlist>.partial` and renamed when complete: layout folders, the game copy (if the game has one) and its mods. |
| Add / remove / change a mod's version | `mods\<Mod>\` follows; the game copy follows at the next deploy (as before). |
| Rename a modlist | The folder is renamed; the installation's roots follow if it's deployed. |
| Duplicate a modlist | A new modlist with the same mods, in its own new folder (immutable files shared, mutable ones copied). |
| Delete a modlist | Its folder goes (links released); the stored mods stay for other modlists. |

### Hard links and data safety

- The **authoritative copy** of every mod version is its staging (`store\staging`), **read-only**: shared, never edited.
- A modlist's `mods\` folder and its game copy use **hard links** to it where the drive allows, so a 40 GB set of mods
  used by three modlists is stored once. Because they share the read-only attribute, a program that tries to edit one
  in place is refused rather than changing every modlist (ModIt can't intercept other programs' writes; true
  copy-on-write would need a file-system driver). **Verify files** finds and repairs any that changed anyway.
- Files that are meant to change get **private copies**, never links: what the game's plugin lists as mutable (plugins
  and configs, e.g. `*.esp`, `*.ini`, `*.json`, `*.toml`, `*.cfg`; also behaviour engines' folders and the files they
  write, since a copy of a read-only file is read-only too), every generated file, and the game copy's own
  program, masters and settings (only its never-changing archives and videos are linked).
- Different drive, no hard-link support, a permissions problem: a **full copy**, and the report counts it as a copy
  (and lists why). The game copy says how much it copied.

### Migration (once, at start; `layout-version.txt` records it)

| From | To | How |
|---|---|---|
| `modlist-folders\…\<Modlist> [id]`, `X:\ModIt Modlist Folders\…` | `Games\<Game>\<Modlist>\root` | Moved (same drive) or copied, checked, then the old one removed; roots updated if deployed |
| `games\<type>\Instances\<name>` | `Games\<type>\<name>` | Moved (same folder tree); the installation and the game's saved launch settings are updated |
| `games\<type>\Install` | `runtimes\<type>\Install` | Moved; the saved launch settings are updated (the launcher profile is rewritten at the next start) |
| `mods\<Game>\` (links) | removed | Only the links are removed: the mods they showed stay in the store |
| every modlist | its `Games\<Game>\<Modlist>\` | Made, with its layout and `mods\` |

Each step checks before it changes anything, skips what is already done (so an interrupted migration finishes at the
next start), and leaves the old data in place if a step fails (ModIt keeps using it; the log says why).

Risks: a game or tool running during migration (files in use: that step waits for the next start); a cross-drive game
copy (copied once to the data folder's drive, which costs its size); an instance named `Install` or `Instances` (given
a free name).
