# ModIt Plugin SDK

> Status: Plugin API **v1, draft**. Method names and shapes may change until API v1.0 is frozen.
>
> **Implemented in Milestone 3:**
> - **Plugin kinds:** `game` only.
> - **Host â plugin:** `initialize`, `initialized`, `shutdown`, `exit` and `$/ping`, plus `game/describe` and `game/planInstall` (which receives the extracted file list and an archive handle).
> - **Plugin â host:** `host/log` (notification), `host/fs.readText` and `host/fs.list` (handles only), and `host/kv.get`, `host/kv.set` and `host/kv.delete`.
> - **Permissions:** `fs.archive.read` and `storage` are enforced. `fs.game.read` and `fs.game.deploy` are in the catalog, but no host API uses them yet.
> - **Manifest:** `entry.arguments` is supported.
>
> **Added in Milestone 4:**
> - **Source plugins** (`kind: "source"`, `SourcePlugin`): `source/describe`, `source/search`, `source/resolve`, and `source/download`, which returns a download ticket the host performs. Optional: `source/versions {gameKey, packageId, context}` returns the package's versions that suit the game, newest first, with `files` (an https link to each version's main file, same order). ModIt reads a game type's `modInfoFiles` from those files with range requests to recommend a version, and passes them to `game/pickVersion` as `metadata` (with `modId`); the plugin answers with `exact: true` when it judged by the files. Optional: `source/files {gameKey, packageId}` (set `listsFiles` in `source/describe`) returns every file on a package's page by category for the Files panel; `separateId` installs a file as a mod of its own next to the main one, which is the default when `separate` is true. It is also called while the source is browse-only.
> - **Problems with fixes:** a `game/generateFiles` diagnostic can carry `actions` (at most 6), each `{kind, label, mods, modId, range}`: `remove` takes `mods` (ModIt mod names, from the `files` list's `modName`) out of the profile; `install` finds `modId` on the game's mod sources and adds it; `change-version` lets the user pick another version of `mods[0]` from its source (`range` is shown as what's needed). The first action is shown as the suggested one. ModIt hides actions it can't carry out (for example a version change for a mod added from a file). A plugin with only `fs.game.read` can return diagnostics; generated files also need `fs.game.deploy`. Optional for game plugins: `game/pickVersion {gameType, range, candidates, settings}` returns which candidate (newest first) to recommend for a version change, the newest that meets `range` ("not …": that doesn't); by default the newest when there is no range.
> - **Network:** `host/net.fetch` (HTTPS GET within the `net.http` scope, optionally saved into the plugin's data folder) and the `net.http` permission with a required host scope.
> - **Game type metadata:** `steamAppId`, `requiredFiles` and `launchUri` (only `steam://rungameid/<digits>` is accepted).
> - **Install hints:** `packageHint` in `game/planInstall`.
> - **Data folder:** `PluginBase.DataDirectory` (from `MODIT_PLUGIN_DATA`).
>
> **Added in Milestone 5:** the optional `source/readProfile` (read another manager's profile through a host handle), and `profileImport` (label and file patterns) in `source/describe`, so the app's wording comes from the plugin.
>
> **Added in Milestone 6:** the optional `game/generateFiles` (set `generatesFiles` in the game type), with merged **view handles** for each deploy root (`view:` handles need `fs.game.read`), and `host/fs.readBytes` (â¤ 1 MiB) and `host/fs.readBytesMany` (the same range from â¤ 500 files, â¤ 64 KiB each, missing files as `null`). All host calls count against a 200 requests/second limit, so batch reads. `plugins/games/ModIt.Game.SkyrimSE` is the reference.
>
> **Added in Milestone 7:**
> - **Game settings:** `settings` in a game type (`{key, label, options, default, description, locked, kind}`). They are passed as `settings` in `game/planInstall` and as `context` in `source/search`, `source/resolve` and `source/download`. `locked: true` means the setting is chosen only when the game is added (e.g. a mod loader); ModIt shows it afterwards but keeps its value. `kind: "memory"` means the options are gigabytes of RAM (shown as "8 GB", limited to what the PC has). `optionsFrom: [keys]` means the choices depend on those settings and come from `game/settingOptions {gameType, key, settings}` → `{options, labels}` (newest first). `needsSetup: true` means changing it sets the game up again (`game/setup` runs with the new value); before that ModIt runs `game/generateFiles` with the proposed settings and warns about new errors. `game/setup` may return `settings` it decided (e.g. the loader build it installed), and `game/generateFiles` may return `foundSettings`, values it read from the game folder for settings that have none yet (e.g. from the game's log); ModIt records those only where nothing is set.
> - **File types:** `fileTypes: [{id, label, description}]` in a game type lists the kinds of file a mod can be (e.g. `mod`, `resourcepack`, `shader`, `config`), the first being the default. The **Upload Files** page offers them; the chosen id is stored with the upload (`source/publish` gets `fileType`, `source/resolve` returns it) and passed to `game/planInstall` as `fileType` when a friend installs it, so the plugin can put it where it belongs even when the contents don't say. A source that keeps kinds should filter `source/search` by `context.contentType`. `source/publish` may also get `replaces`: a package id whose earlier versions in the same destination the source removes once the new one is posted (ModIt uses it when a shared modlist is updated).
> - **Game logs:** a game type with `logsFolder` can implement `game/readLogs`. It gets read-only handles for the log folder and the game folder, and the modlist's `.dll` files with their mods, and returns `crashLogger`, `reports` and `diagnostics` (shown on the Overview).
> - **Tools as mods, and reminders:** a tool can set `modExe` (where its program is when it's installed as a mod), `modSource` and `modPackage` (what Download installs), and `rerun` `{group, label, files, requiredAs, whenRemoved, needed}`: when the modlist's matching mods change, the Overview recommends running it again.
> - **Search filters:** a source's browse options can list `filters` (kinds `choices`, `tags`, `text`, `toggle`, `range`). Values arrive in the search context as `filter.<id>`, with `.not`, `.min` and `.max`; `adult` is `1` only when the user allows adult mods. Results can carry `filterChoices`.
> - **Game version:** `game/generateFiles` gets `gameFileVersion` (the version of the game's program, e.g. `1.6.1170`), and sources get it in the context under the same name. A requirement with `over: true` is placed above the mod (e.g. a build for other game versions).
> - **Load order:** `game/generateFiles` can return `loadOrder`: `{name, state, index?, kind?, mod?, required, masters, notes}` per entry (`state`: `active`, `inactive` or `failed`; a note is `{severity, text}`). An `order` view lists it in place of `order`. Entries that aren't `required` get a switch; what the user chose arrives as `loadOrderStates` (name to true or false), and the plugin applies it to the files it writes.
> - **Editable documents:** `documents: [{id, label, columnA, columnB, files, description}]` in a game type are small files in the game folder people edit on the **Settings** tab as two-column rows. `game/readDocument {gameType, documentId, handle}` → `{rows: [{a, b, extra}]}`; `game/writeDocument {…, rows}` → `{files: [{path, contentBase64}]}`. ModIt writes only the document's declared `files`, and never while the game runs.
> - **Fix kind `settings`:** a diagnostic action that opens the game's **Settings** tab (e.g. "Change loader version").
> - **Fits and fitting fixes:** `source/resolve` may return `fits` (whether the version is made for the context's loader and game version). A `change-version` action may set `anyFittingVersion`: any version that fits fixes it, so after an import ModIt switches to one without asking.
> - **Shareable files:** `shareableFiles: [{root, path, label}]` in a game type are small files or folders people may include when sharing a modlist (ModIt copies them, size-limited, into the `.mwlist` container under `files/<root>/<path>` and recreates them on import, only within those paths).
> - **Problem details:** a diagnostic's `message` is one short sentence; `details` (optional) holds the longer explanation (file names, versions, the mod author's reason), shown on request.
> - **Package details:** optional `source/packages {gameKey, packageIds}` returns details (name, summary, icon, pictures) of up to 100 packages by id, used to show installed mods like search results.
> - **Whole-archive installs:** `keepArchive {root, path}` in `game/planInstall` results deploys the archive file itself.
> - **Download integrity:** `sha512` on download tickets is verified by the host.
> - **Unpinned dependencies:** `""` as a dependency version means any compatible version.
> - **Import notes:** `notes` in `source/readProfile` results.
> - **Reference plugins:** `plugins/games/ModIt.Game.Minecraft` and `plugins/sources/ModIt.Source.Modrinth`.
>
> **Added with the UI redesign:**
> - **Workspace views:** `views` in a game type shapes that game's page in the app: an ordered list of tabs, `{id, label, kind, pathPrefix?, description?}`. `kind` is one of `overview`, `mods`, `browse`, `order` (load order), `files` (deployed files and conflicts) or `settings`. A `mods` view with `pathPrefix` (e.g. `resourcepacks/`) lists only mods with files under that folder. The host checks it: at most 10 views, ids `^[a-z][a-z0-9-]{0,31}$`, labels cut to 32 characters, prefixes relative with no `..`. Unknown kinds are dropped; a game without `views` gets the default Overview / Mods / Get mods / Files layout. All three reference game plugins declare views.
>
> **Added for managed installations:**
> - **`managed` in a game type** (`{folder, instanceTerm?}`): ModIt can create installations itself under `<data>/games/<folder>/` (a shared `Install` folder plus `Instances/<name>`).
> - **`game/setup`** (params `{gameType, settings, instanceName, instanceId}`) returns ordered `steps` plus `launch`. Step kinds:
>   - `download`: url and target, with `sha1`/`sha256`/`sha512` or the expected Authenticode `signers`.
>   - `writeText`.
>   - `setJson`: sets one key path in a JSON file.
>   - `run`: a program this same setup downloaded and verified, with arguments; skipped when the `unless` path exists.
>
>   Paths are `{root: "install" | "instance", path}`. Text may use `${install}`, `${instance}` and `${now}`. `launch` names a verified program, its arguments, and `setJson` steps to apply before each start. It needs the `game.setup` permission (see SECURITY_MODEL.md). Downloads must be in the plugin's `net.http` scope and are skipped when the file already matches. `plugins/games/ModIt.Game.Minecraft` is the reference.
> - **Profile settings:** `settings` in `source/readProfile` results (e.g. `loader`, `gameVersion`), so a modpack can become a new managed installation.
> - **Unavailable mods:** `unavailable` in `source/readProfile` results (`{name, reason, url?}`, https only) lists what can't be downloaded. Users see it with an Open page button; imports report each one as skipped.
> - **Content types and pictures:** a game view of kind `browse` can name `content` (e.g. `shader`, `resourcepack`). Sources list what they browse in `contentTypes` (default `["mod"]`), and get it as `contentType` in the context of search, resolve and download. Search results can carry `iconUrl` and `images` (https only). The host downloads them only from the source's `net.http` hosts, up to 12 MiB, and keeps them only if they're PNG, JPEG, GIF, WebP or BMP.
> - **Collections:** `split` in `game/planInstall` results lists files inside the archive that are each a separate mod (e.g. a zip of jars). The host keeps only paths that are really in the archive. **Install from file** then installs each one on its own, while other installs (modlist imports) keep using `rules`.
>
> **Added for group mods (2026-11-29):**
> - **Settings:** `settings` in `plugin.json` (`key`, `label`, `description`, `secret`, `default`). Non-secret values arrive in `InitializeParams.settings` (`PluginBase.Settings`); secret ones never reach the plugin.
> - **The `net.auth` permission:** `host/net.fetch` can name a secret in `auth` (`authOptional` to proceed without one); the host adds it as a bearer token, or in the header the secret setting names with `"header"` (e.g. `"apikey"`; standard headers such as Authorization, Cookie, User-Agent and Application-Name are refused). Responses pass back only rate-limit headers (`X-RL-*`, `X-RateLimit-*`, `Retry-After`) in `headers`. A source whose installs need a secret sets `installsNeed` in `source/describe`: it stays browse-only until the user saves that secret.
> - **Download links:** a source can declare `linkSchemes` in `source/describe` (e.g. a site's "download with a mod manager" links). When the user lets ModIt open them (Plugins page), each link is passed to `source/openLink`, which returns the game, package, version, a name and label to show the user, and context for that one download. The host checks everything it returns, and nothing is installed until the user confirms.
> - **Richer requests:** `host/net.fetch` also accepts `method` (GET/POST/PATCH/DELETE), allow-listed `headers`, a text `body` (≤ 1 MiB), or a file body from a handle (`bodyHandle`/`bodyPath`, ≤ 2 GiB). In the SDK this is `IHostApi.SendAsync`.
> - **Posting mods:** sources can set `canPublish` and implement `source/publish` (`SourcePlugin.PublishAsync`).
> - **Every game:** a source can serve every game with the game key `"*"`.
> - **Download hashes:** `DownloadTicket.sha256` is verified by the host.
>
> **Not implemented yet:** UI contribution, intents, secrets, processes, signing and the registry. The C# SDK is `src/ModIt.Plugins.Sdk`. Reference plugins are `plugins/games/ModIt.Game.Generic`, `plugins/games/ModIt.Game.Repo` and `plugins/sources/ModIt.Source.Thunderstore`.

## 1. Plugin model

A ModIt plugin is an **independently installable package** that runs as a **separate, sandboxed process** and talks to ModIt over **JSON-RPC 2.0 on stdin/stdout**.

There are two plugin kinds, and a package declares exactly one:

| Kind | Purpose | Contract |
|---|---|---|
| `game` | Teaches ModIt how to detect, install, configure, deploy, and launch a game, and contributes that game's UI | GAME_INTEGRATION_SPEC.md |
| `source` | Teaches ModIt how to search, describe, authenticate with, and acquire files from a mod repository | MOD_SOURCE_INTEGRATION_SPEC.md |

A third kind, `tool` (integrations such as LOOT, xEdit, and BodySlide launchers), is reserved for later. Until then, game plugins expose tools themselves.

**Why game and source plugins are separate:** a Nexus mod for Skyrim is acquired by `source.nexus` and installed by `game.skyrimse`. Neither knows about the other. The core passes an *archive* (plus source metadata) between them.

## 2. Package layout

```
modit.game.skyrimse-1.2.0.mitplugin      (zip)
ââ plugin.json                (manifest, required)
ââ plugin.json.sig            (detached signature, required for distribution)
ââ bin/                       (entry executable and its files)
ââ ui/                        (declarative UI documents, JSON)
ââ assets/                    (icons, artwork: PNG/SVG, no executable content)
ââ schemas/                   (config schemas)
ââ locales/en.json            (localized strings)
ââ LICENSE
ââ THIRD_PARTY_NOTICES
```

## 3. Manifest (`plugin.json`)

```jsonc
{
  "$schema": "https://schemas.modit.app/plugin/v1.json",
  "id": "modit.game.skyrimse",            // reverse-DNS-ish, globally unique, immutable
  "kind": "game",
  "name": "The Elder Scrolls V: Skyrim Special Edition",
  "version": "1.2.0",                       // SemVer of the plugin itself
  "publisher": { "id": "modit", "name": "ModIt Team", "url": "https://modit.app" },
  "license": "GPL-3.0-or-later",
  "description": "Load order, ESP/ESM/ESL management, SKSE, conflicts, LOOT.",

  "api": { "version": "^1.0" },             // host API range this plugin targets
  "host": { "minVersion": "0.4.0" },       // optional minimum ModIt version

  "entry": {
    "runtime": "dotnet",                    // "dotnet" | "native"
    "path": "bin/ModIt.Game.SkyrimSE.dll"   // native: "bin/plugin.exe" (+ per-platform map)
  },
  "platforms": ["windows-x64", "linux-x64"],

  "dependencies": [
    { "id": "modit.tool.loot", "version": "^0.3", "optional": true }
  ],

  "permissions": [
    { "name": "fs.game.read" },
    { "name": "fs.game.deploy" },                                    // via the core's deploy engine only
    { "name": "fs.known.read",  "scope": ["Documents/My Games/Skyrim Special Edition", "LocalAppData/Skyrim Special Edition"] },
    { "name": "config.manage" },
    { "name": "process.launch.game" },
    { "name": "process.launch.tool", "scope": ["loot.exe", "SSEEdit.exe"] },
    { "name": "net.http", "scope": ["raw.githubusercontent.com"], "reason": "Download LOOT masterlist" }
  ],

  "contributes": {
    "games": [{
      "id": "skyrimse",
      "displayName": "Skyrim Special Edition",
      "stores": [
        { "store": "steam", "appId": "489830" },
        { "store": "gog",   "productId": "1711230643" }
      ],
      "artwork": { "cover": "assets/cover.png", "hero": "assets/hero.jpg", "icon": "assets/icon.png" }
    }],
    "ui": "ui/index.json",                  // workspace, sections, panels (UI_ARCHITECTURE.md)
    "configSchemas": "schemas/",
    "installerFormats": ["fomod", "bain"],
    "settings": "schemas/plugin-settings.json"
  }
}
```

Manifest rules:
- `id` must match `^[a-z0-9]+(\.[a-z0-9-]+){1,4}$`. The `modit.` prefix is reserved for first-party plugins.
- Every permission must be declared statically. Undeclared permissions are always denied. The `reason` text is shown to the user at install time.
- Store IDs are informational and help detection. The GOG product ID above is illustrative and must be verified when the plugin is built.

## 4. Lifecycle

```
Installed â (user enables, approves permissions) â Enabled
Enabled  â host spawns process on first need â Starting â handshake â Ready
Ready    â idle for N minutes with no open UI â Stopping â Stopped (restartable)
Ready    â crash / handshake timeout / protocol violation â Faulted â restart w/ backoff (max 3) â Disabled-with-error
```

### 4.1 Handshake

The host starts the process with a minimal environment and then sends:

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{
  "hostVersion":"0.4.0","apiVersion":"1.0.3",
  "pluginId":"modit.game.skyrimse",
  "grantedPermissions":["fs.game.read","fs.game.deploy","config.manage","process.launch.game"],
  "locale":"en-US","platform":"windows-x64",
  "dataDir":"plugindata://self/"
}}
```

The plugin replies with its capabilities. The host rejects the plugin if they exceed what the manifest declares:

```json
{"jsonrpc":"2.0","id":1,"result":{
  "apiVersion":"1.0.0",
  "capabilities":{
    "game.detect":true,"game.installPlan":true,"game.deployRules":true,
    "game.loadOrder":true,"game.diagnostics":true,"game.launch":true,
    "ui.views":["skyrim.plugins","skyrim.conflicts","skyrim.diagnostics"]
  }
}}
```

Then the host sends `initialized`. The deadline for the full handshake is 10 seconds (configurable for debugging).

### 4.2 Shutdown

The host sends `shutdown` and waits up to 5 s for the response, then sends `exit`. After 2 more seconds the process is terminated through its Job Object.

## 5. Protocol conventions

- **Framing:** LSP-style `Content-Length: N\r\n\r\n<utf-8 JSON>`.
- **Direction:** both sides can send requests. *Host â plugin* methods are the plugin's contract (`game/*`, `source/*`, `ui/*`). *Plugin â host* methods are the **Host API** (`host/*`).
- **Cancellation:** `$/cancelRequest {id}`. Every long call must honor it.
- **Progress:** `$/progress {token, value:{stage, current, total, message}}`. The token comes from the request's `progressToken`.
- **Errors:** JSON-RPC error objects with ModIt codes in `data.code` (e.g., `MIT-PLUGIN-PERMISSION-DENIED`, `MIT-SOURCE-AUTH-REQUIRED`, `MIT-NOT-SUPPORTED`).
- **Limits:** messages larger than 16 MiB are rejected. Bulk data such as file indexes are streamed in pages (`cursor`/`next`). File *contents* never cross the wire except small text documents. Plugins operate on **handles** (`archive://`, `staging://`, `game://<installationId>/â¦`, `plugindata://self/â¦`) that the host resolves and permission-checks.
- **Timeouts:** default 30 s per request unless the request is progress-reporting. Ping/health requests: 5 s.
- **Unknown methods:** `MethodNotFound`. A host must tolerate plugins that don't implement optional capabilities.

## 6. Host API (plugin â host), v1

All host methods are checked against granted permissions. A denial returns `MIT-PLUGIN-PERMISSION-DENIED` and is logged in the plugin's audit log.

### 6.1 Files (brokered)

| Method | Permission | Notes |
|---|---|---|
| `host/fs.list {handle, glob?, cursor?}` | depends on handle's root | Paged listing |
| `host/fs.stat {handle}` | same | size, mtime, hashes (computed on request) |
| `host/fs.readText {handle, maxBytes}` | same | â¤ 4 MiB, UTF-8/UTF-16 detection |
| `host/fs.readBytes {handle, offset, length}` | same | â¤ 1 MiB per call, for header parsing (e.g., ESP flags) |
| `host/fs.readBytesMany {handle, paths, offset, length}` | same | â¤ 500 paths, â¤ 64 KiB each, â¤ 8 MiB total; missing files are `null` (implemented in M6) |
| `host/fs.readArchiveText {handle, archives, entries, maxBytes, listPrefixes, nestedPrefixes}` | same | Named text entries inside up to 500 zip/jar files (up to 8 names, 256 KiB each, 8 MiB total), plus entry names under up to 4 prefixes; unreadable archives are `null`. Nothing is extracted. With `nestedPrefixes`, the same entries are also read inside the archives bundled under them (one level; at most 64 per archive, 32 MiB each) and returned in `nested`, with the names one level deeper in `nestedListed`. The Minecraft plugin uses it to read each mod jar's own description and its bundled mods |
| `host/fs.writeText {handle, content}` | `plugindata` only, or a generated file through the deploy engine | Direct writes into game folders are not allowed. Use `game.deployRules` / generated files. |
| `host/fs.hash {handle, algo}` | read on root | sha256, sha1, md5, xxh128 |

Roots and handles:
- `game://<installationId>/â¦`: the detected installation (requires `fs.game.read`).
- `known://<Folder>/â¦`: OS known folders, limited to the manifest scope (requires `fs.known.read`).
- `archive://<sha256>/â¦`: read-only view into an extracted archive the host gave the plugin.
- `staging://<stagingId>/â¦`: read-only staged mod.
- `profile://<profileId>/â¦`: the profile's data folder (requires `profile.data`).
- `plugindata://self/â¦`: the plugin's private read/write area.

### 6.2 Network (brokered)

`host/net.fetch {method, url, headers, body?, responseType:"json"|"text"|"bytes"|"download", downloadHandle?}`
- Requires `net.http` with the URL's host in the manifest's scope (exact host or `*.domain`). HTTPS only.
- The host applies the plugin's declared rate limits, honors `Retry-After`, and adds a ModIt-identifying User-Agent unless the plugin supplies a compliant one.
- `responseType:"download"` streams to a host-managed file and returns an `archive://` candidate handle. That's how source plugins download.

### 6.3 Secrets

`host/secrets.get|set|delete {key}`. These are stored in the OS credential store and namespaced per plugin. Plugins can never read another plugin's secrets.

### 6.4 Storage

`host/kv.get|set|delete|list {key}`. A small, per-plugin, JSON-valued store (SQLite-backed, capped at 64 MiB). Use it for caches and plugin settings.

### 6.5 UI and interaction

| Method | Purpose |
|---|---|
| `host/ui.notify {level, title, message, actions?}` | Toast notification |
| `host/ui.update {viewInstance, patch}` | Push state changes to an open view (JSON Patch on the view's state) |
| `host/ui.prompt {kind:"confirm"\|"choice"\|"form", schema}` | Modal dialog rendered by the host |
| `host/ui.openExternal {url}` | Opens a URL in the user's browser. Allowed only for hosts in the `net.http` or `openExternal` scope, and the user sees the URL. |

### 6.6 Library and profiles (read; writes through intents)

`host/library.getProfile`, `host/library.listMods`, `host/library.getModVersion`, `host/library.getFileIndex`. All are read-only. To *change* state, a plugin submits an **intent**: `host/intent.submit {type:"setLoadOrder"|"installMod"|"enableMod"|"queueDownload"|â¦}`. The core validates intents, journals them, and may require user confirmation.

### 6.7 Processes

`host/process.launch {target:"game"|"tool", ...}` with permission `process.launch.game` or `process.launch.tool`, scoped to listed executables inside the game installation or a registered tool location. Plugins can't launch arbitrary binaries or shell commands.

### 6.8 Logging

Plugins log by writing to stderr, or by calling `host/log {level, message, data}`. Logs go to `logs/plugins/<id>.log` and to the in-app plugin console.

## 7. Versioning and compatibility

- **API version** (`MAJOR.MINOR.PATCH`):
  - MAJOR: breaking change. The host supports the current major and the previous major for at least 12 months through an adapter layer.
  - MINOR: additive (new optional methods and fields). Plugins must ignore unknown fields.
  - PATCH: clarifications and bug fixes.
- The host refuses to start a plugin whose `api.version` range doesn't include a supported version, and it shows "Incompatible: requires API ^2.0".
- Plugin **dependencies** are resolved at install time with SemVer ranges. Optional dependencies only light up features.
- Plugin **updates** are fetched from a plugin registry (or a manual `.mitplugin` file). They're verified (signature, manifest), staged, and swapped at the next idle stop. Users see a diff of permission changes and must re-approve any new permissions. Updates can be pinned or rolled back (the previous version is kept).

## 8. Writing a plugin in C#

```csharp
// Program.cs
using ModIt.Plugins.Sdk;

await PluginHost.RunAsync<RepoGamePlugin>(args);   // sets up stdio JSON-RPC, handshake, logging

public sealed class RepoGamePlugin : GamePlugin
{
    public override async Task<DetectResult> DetectAsync(DetectRequest req, CancellationToken ct)
    {
        // Ask the host for store-detected candidates first (cheap, no extra permissions)
        var candidates = await Host.Games.GetStoreCandidatesAsync(ct);
        return DetectResult.From(candidates.Where(c => c.Steam?.AppId == "3241660")
                                           .Select(c => new Installation(c.Root, version: null)));
    }

    public override async Task<InstallPlan> PlanInstallAsync(InstallRequest req, CancellationToken ct)
    {
        var manifest = await Host.Fs.ReadJsonAsync<ThunderstoreManifest>(req.Archive / "manifest.json", ct);
        return InstallPlan.MapTree(req.Archive, target: $"BepInEx/plugins/{req.PackageFullName}")
                          .WithDependencies(manifest.Dependencies.Select(Dependency.ThunderstoreString));
    }
}
```

The SDK provides:
- `GamePlugin` / `SourcePlugin` base classes with default `NotSupported` implementations.
- Typed host proxies (`Host.Fs`, `Host.Net`, `Host.Secrets`, `Host.Ui`, `Host.Library`).
- `ModIt.Plugins.Sdk.Testing`: an in-memory fake host with permission enforcement and a fake file system, so a plugin can be unit-tested without ModIt.
- A `dotnet new modit-game` / `modit-source` template, and `modit plugin pack` / `modit plugin run --debug` CLI commands. `--debug` relaxes the sandbox for the debugger attach only, and the UI shows that clearly.

Other languages: any language that can speak JSON-RPC on stdio can implement the protocol. The JSON Schemas in `schemas/protocol/` are normative.

## 9. Distribution and trust

| Tier | Source | Signing | Default behavior |
|---|---|---|---|
| First-party | Bundled or official registry | ModIt key | Enabled; permissions pre-shown at first run |
| Verified | Official registry, verified publisher | Publisher key countersigned by registry | Installable with a permission prompt |
| Community | Registry, unverified | Publisher key | Warning plus permission prompt |
| Local / sideloaded | `.mitplugin` file | Optional | Installed turned off after a confirmation that shows the signature state (unsigned packages are flagged as such) and the permissions it asks for |

See SECURITY_MODEL.md for signature formats and revocation.

### 9.1 Packaging and signing (implemented in M8)

```powershell
modit plugin keygen --out my-key.json               # once; keep the file private, publish only the public key
dotnet build -c Release                             # your plugin project
modit plugin pack bin\Release\net10.0 --out my.plugin-1.0.0.mitplugin --key my-key.json
modit plugin verify my.plugin-1.0.0.mitplugin
```

**What's inside a `.mitplugin`:**
- **Contents:** a zip of the plugin's build folder (`plugin.json` plus your files).
- **`package.json`:** lists every file with its SHA-256 and size, plus your public key.
- **`package.sig`:** an ECDSA P-256 / SHA-256 signature over `package.json`.

**How ModIt treats it:**
- **On install:** ModIt verifies the package and shows the user who signed it and what it asks for. It installs the plugin turned off with nothing granted.
- **On load:** ModIt verifies the package again every time it loads it.
- **Updates:** keep your key. An update signed with a different key is refused.
- **Bundled ids:** a package can't use an id that ships with ModIt.

### 9.2 Registry (implemented in M8; no public registry yet)

**What the registry is:** a static `index.json` plus `index.json.sig`, signed by a registry root key pinned in the app (`RegistryOptions`).

**The index lists:**
- publishers with their keys;
- packages, each with a download URL, SHA-256 and size;
- revocations: plugin versions, or publisher key ids.

**How ModIt uses it:**
- **Index checks:** ModIt refuses an expired index, and one older than the last it accepted.
- **Installs:** packages must match the index's hash and be signed by the listed publisher.
- **Trust labels:** plugins signed by a listed publisher are shown as "Verified publisher".
- **Revocations:** a revoked plugin stops immediately, and stays stopped while offline.
- **Signing the index:** `modit registry sign index.json --key root-key.json` signs an index.

### 9.3 Sample

`samples/ModIt.Sample.HelloGame` is a complete third-party game plugin (publisher "Sample Studio", no permissions). Its README walks through building, packing, signing and installing it.

## 10. Error reporting

- Plugins throw `PluginException(code, message, userMessage?, details?)`. The SDK maps it to a JSON-RPC error.
- The host aggregates per-plugin health: crash count, average response time, permission denials. These appear on the Plugins page.
- Crash dumps from plugin processes are written only if the user enables it, and they're never uploaded automatically.

## 11. Open questions (to resolve before API v1.0 freeze)

1. Should first-party plugins get an expedited "trusted in-process" mode for performance? **Current answer: no.** Measure first. Bulk paths (file indexes, staging) are already host-side.
2. Whether to support a `tool` plugin kind in v1, or keep tools inside game plugins.
3. How to describe very large reorderable lists (Skyrim load order with 3,000+ plugins) without full re-sends. Proposal: host-owned list state with `ui.update` JSON Patches (UI_ARCHITECTURE.md Â§5).
