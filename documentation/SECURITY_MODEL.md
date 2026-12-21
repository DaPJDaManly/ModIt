# Security Model

> Status: Design. Nothing is implemented. Windows mechanisms are named specifically. Linux equivalents are noted for later.

## 1. Assets and threats

| Asset | Why it matters |
|---|---|
| User's files and system | A mod manager handles archives from the internet and launches executables |
| Game installations | Must remain recoverable |
| Repository credentials (API keys, tokens) | Account takeover; ToS consequences for the user |
| ModIt's integrity | Update and plugin supply chain |
| User privacy | Installed-mod lists, hashes sent to services, paths containing usernames |

| Threat | Example | Primary mitigations |
|---|---|---|
| T1 Malicious plugin | A community plugin exfiltrates tokens or encrypts files | Out-of-process sandbox, brokered I/O, permission manifest, signing, review tiers |
| T2 Compromised legitimate plugin (update) | A hijacked publisher account pushes a bad update | Signed updates, permission diff re-approval, revocation list, staged rollout |
| T3 Malicious archive | Zip-slip, zip bomb, symlink entries, parser exploits | Sandboxed extraction worker, path validation, limits |
| T4 Malicious mod content | Trojanized DLL inside a mod | **Out of scope to fully prevent** (mods are code by nature). Mitigations: source provenance, hash verification, optional Windows Defender scan via AMSI/`IAttachmentExecute`, never auto-executing mod content |
| T5 Malicious modlist / link | `.mwlist` pointing at malware URLs, or a `modit://` link triggering actions | Modlists contain no code; every URL source is shown and confirmed; link handlers require user confirmation; hash pinning |
| T6 Local privilege escalation | ModIt running elevated, writing to Program Files paths | ModIt never runs elevated by default; a small, separate elevation helper only for specific ops |
| T7 Credential theft at rest | Tokens in plain files | OS credential store (DPAPI/Credential Manager) |
| T8 Network attacker | MITM on downloads | HTTPS only, certificate validation, hash verification |
| T9 IPC abuse | Another local process talking to ModIt's pipes | stdio for plugins; named pipes ACL'd to the current user and treated as untrusted input |

Assumption: we don't defend against malware already running as the same user with full rights. We do aim to keep ModIt from becoming the way in.

## 2. Plugin sandbox (Windows)

### 2.1 Process launch

```
ModIt (medium integrity, user)
  └─ creates Job Object J:
        JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION
        JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 1   (plugin cannot spawn children; host spawns on its behalf)
        JOB_OBJECT_LIMIT_PROCESS_MEMORY  (default 1 GiB, manifest may request more)
        JOB_OBJECT_UILIMIT_* (no desktop switching, clipboard read, global atoms, display settings)
        no breakaway
  └─ CreateProcess in an **AppContainer** profile `ModIt.Plugin.<hash(pluginId)>`:
        capabilities: NONE (no internetClient, no privateNetwork, no library access)
        stdin/stdout/stderr: anonymous pipes (inherited handle list only — PROC_THREAD_ATTRIBUTE_HANDLE_LIST)
        environment: minimal, no user secrets, TEMP pointed at the AppContainer's own storage
        working directory: plugin install folder (read-only ACL for the AppContainer SID)
        process mitigations: CFG, no child process (PROCESS_CREATION_CHILD_PROCESS_RESTRICTED),
                             image load: no remote / no low-label images, strict handle checks,
                             win32k lockdown not applied (would break some .NET features; revisit)
```

- The plugin's install folder gets an ACE granting the AppContainer SID read/execute. `plugin-data\<id>\` gets read/write for that SID only. **No other file system access.** Game folders, user profile, and Documents are unreachable directly.
- No network capability means outbound sockets fail. Network goes through `host/net.fetch` with host allowlists.
- **Fallback** when AppContainer can't run the plugin's runtime (to be validated in Milestone 3): a restricted token with low integrity level plus a Job Object. This is weaker (low integrity can still *read* most user files), and plugins running that way are marked "reduced isolation" in the UI.
- `.NET in AppContainer` must be validated early (Milestone 3 spike): the runtime needs read access to its own folder (`runtime\`, granted via ACL to the `ALL APPLICATION PACKAGES` or per-plugin SID) and must not depend on `%USERPROFILE%` writes.

### 2.1.1 Implementation notes from Milestone 3 (verified on Windows 11 26200)

- **Working configuration:** AppContainer (no capabilities) + `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` (only the three stdio pipe ends) + `PROCESS_CREATION_CHILD_PROCESS_RESTRICTED` + a Job Object (kill-on-close, active process limit 1, memory limit, die-on-unhandled-exception, all UI restrictions). The process is created suspended, assigned to the job, then resumed.
- **`DETACHED_PROCESS`, not `CREATE_NO_WINDOW`:** a console process otherwise spawns `conhost.exe`, which the child-process restriction blocks, and the plugin dies with `STATUS_DLL_INIT_FAILED` (0xC0000142).
- **The environment block must contain `LOCALAPPDATA`:** without it, `CreateProcess` fails for AppContainer launches with error 203. Everything else from the user's environment is left out (PATH, USERPROFILE, tokens). Only SystemRoot, windir, processor info, `TEMP`/`TMP` (pointing to the plugin's data folder) and the plugin id are set.
- **Folder access:** granted by ACL entries for the plugin's AppContainer SID. That's read/execute on its installed package (a copy in ModIt's data folder, never the application folder) and modify on its data folder. The .NET runtime in `Program Files` is readable through the default `ALL APPLICATION PACKAGES` ACE.
- **Mitigation policies not yet applied:** CFG enforcement, image-load restrictions and win32k lockdown are still open (tracked in DEVELOPMENT_ROADMAP.md, M3 status).
- **Plugin data folder:** Windows rewrites `TEMP`/`TMP` for AppContainer processes to the container's own folder. The plugin's data folder is therefore passed as `MODIT_PLUGIN_DATA` (found in M4).
- **Network (M4):** plugins never get socket access. `host/net.fetch` and host-performed downloads allow HTTPS only, to hosts in the manifest's `net.http` scope. Redirects are followed manually, so every hop is checked (a redirect from an allowed host to any other host is refused before connecting). Bodies are size-capped. The User-Agent contains no user data.
- **Grant storage:** grants live in `plugins/state.json`, not in the library database. The effective grant set is (user-granted ∩ manifest-declared ∩ known catalog) and is evaluated on every brokered call.

### 2.2 Brokered operations

Every privileged action is a host API call evaluated by the **PermissionService**:

```
request → identify plugin (by pipe; unforgeable) → method → required permission(s)
        → granted for this plugin+version+scope? → scope check (path canonicalization, host match)
        → rate/size limits → execute in host → audit log → response
```

Path checks canonicalize first (resolve `..`, reject reparse points escaping the root, compare on `path_key`) and then compare against the allowed root. Handles (`game://…`) are resolved by the host. Plugins never see or supply raw absolute paths for writes.

**View handles (M6).** For `game/generateFiles` the host issues `view:` handles, one per deploy root. They are read-only and revoked when the call returns, and they need `fs.game.read`. Reads resolve staged files first and hide files of mods being removed. Otherwise they go through the same path canonicalization and reparse-point checks as other handles. Generated content never goes into the game folder directly: the core stages it and deploys it through the journal, and that path also needs `fs.game.deploy`. A plugin with only `fs.game.read` can still run `game/generateFiles` for its checks (problems shown before deploying); any files it returns are dropped with a warning. `host/fs.readArchiveText` reads small named entries inside archives under a handle without extracting anything, within the same path checks and with size and response limits. When recommending a version, the host also reads a game type's declared `modInfoFiles` (at most 8 names, 256 KiB each) from a source's file links with HTTP range requests, within that source's allowed hosts (every redirect too), at most 32 MiB when a server ignores ranges, and hands only the text to the game plugin; nothing is saved. Every plugin call counts against a fixed 200 requests/second limit.

### 2.3 Permission catalog (v1)

| Permission | Grants | Risk | Default prompt |
|---|---|---|---|
| `fs.game.read` | Read files in detected installations of the plugin's own game(s) | Low | Shown in summary |
| `fs.game.deploy` | Submit install plans and generated files to the deployment engine (the core writes) | Medium | Shown in summary |
| `fs.known.read` (scoped) | Read specific known-folder subpaths | Medium | Listed paths shown |
| `profile.data` | Read/write the profile's data folder through the host | Low | Summary |
| `config.manage` | Propose config overlays | Low | Summary |
| `net.http` (scoped hosts) | Brokered HTTPS to listed hosts | Medium | Hosts listed |
| `secrets` | Own namespaced secrets | Medium | Summary |
| `process.launch.game` | Ask the core to launch the game | Medium | Summary |
| `process.launch.tool` (scoped) | Ask the core to launch listed tools (sandboxed where possible) | High | Explicit |
| `game.setup` | Set up installations ModIt manages in its own folder for the game type: download files from the plugin's `net.http` hosts (each verified by a published hash or a trusted Authenticode signer) and run programs that same setup downloaded and verified (e.g. a mod loader installer, run with the verified Java runtime). These programs run **unsandboxed**, because installers need the network and the install folder. | High | Explicit |
| `ui.openExternal` | Open URLs in the browser (the user sees them) | Low | Summary |
| `library.read` | Read the mod library and profiles across games | Medium | Explicit |
| `events.subscribe` | Receive app events | Low | Summary |

Rules:
- Permissions are declared in the manifest, approved at install, re-approved on update **only if expanded**, and revocable at any time (the plugin is restarted with reduced grants and must handle denial).
- Exception: plugins bundled with ModIt from its own publisher get their declared permissions on first run, and when a newer bundled version asks for something its earlier version didn't, only that new permission is added. Anything the user turned off stays off, and everything stays revocable on the Plugins page.
- A plugin may access only its **own** game's installations (`contributes.games`). Source plugins have no file system permissions except plugin-data.
- High-risk permissions are unavailable to "local/sideloaded" plugins unless developer mode is on.

### 2.4 Resource and behavior limits

Message size (16 MiB), request rates (default 200 req/s to the host), concurrent requests (64), CPU-time watchdog (a plugin that pegs a core for more than 60 s without a progress report is flagged), memory (Job Object limit). Violations: throttle, then terminate, then disable with a visible reason.

## 3. Archive extraction sandbox

- `ModIt.Archives.Worker` (NativeAOT) runs in its own AppContainer + Job Object with read access to the one archive file (via a duplicated handle passed through the handle list, not a path ACL) and write access to one temp output directory.
- Validation per entry: normalized relative path; reject absolute, `..`, drive letters, UNC, ADS (`:`), reserved names (`CON`, `NUL`, `COM1`…), trailing dots/spaces, symlink/hardlink/junction entries, and paths longer than limits.
- Limits: total uncompressed size (default 64 GiB, configurable), entry count (default 500k), max ratio per entry (default 1:1000 unless the total is small).
- The 7-Zip CLI fallback runs under the same sandbox.

## 4. Elevation

- ModIt runs **asInvoker** and never requests admin at startup.
- Some installs (games under `C:\Program Files\` with restricted ACLs, e.g., some non-Steam installs) need elevated writes. A tiny `ModIt.Elevate.exe` performs **only journal ops for one transaction**, launched via UAC with the operation list passed through a temp file. It re-validates every path against the installation root. Alternative offered to the user: grant themselves write access to the game folder once (documented), or move the game.
- Symlink strategy uses Developer Mode (`SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE`), never elevation.

## 5. Secrets

- Windows: Credential Manager (`CredWriteW`, target `ModIt/<pluginId>/<key>`, persisted per user), with values protected by the OS (DPAPI under the hood). Linux: Secret Service (libsecret).
- Secrets never appear in the DB, logs, diagnostics bundles, modlists, or crash dumps. The logger has a redaction filter for known secret values and common token patterns.
- OAuth/SSO: system browser + loopback redirect or the provider's device flow. Never embedded web views that could capture passwords. PKCE where supported.

**Implemented (2026-11-29):** plugins declare secret settings in `plugin.json`, and the user types the value on the Plugins page.
- **Storage:** values are stored in Credential Manager as `ModIt/plugins/<pluginId>/<key>`, so one plugin can't use another's credential. The UI only ever shows "saved" or "not set", never the value.
- **Plugins never receive secrets:** a plugin with the `net.auth` permission names the secret in a brokered request, and the host adds `Authorization: Bearer …`.
- **Where the token goes:** only to the request's own host, never forwarded across a redirect to another host. Non-GET requests don't follow redirects.
- **Plugin request limits:** plugins can't set Authorization, cookie, or key- or token-like headers themselves.
- **Logging:** the audit log records "with saved credential", never the value. A test confirms the token appears in nothing ModIt or the plugin writes.

## 6. Code signing and updates

### 6.1 ModIt itself

- Authenticode-signed binaries (certificate or Azure Trusted Signing) from Milestone 7 (public alpha) onward.
- Updates: a signed update manifest (Ed25519 key held offline, plus a rotation key) listing package hashes. The updater verifies the manifest signature and package hash before applying. Velopack (MIT) is the candidate update framework and will be evaluated for its signing model.
- **As built today (alpha):** ModIt looks for a newer release of its GitHub repository when it starts (one HTTPS request with a ModIt User-Agent and no user data; can be turned off in Settings → About) and, if the user agrees, runs ModIt Setup. Setup downloads only files attached to that repository's releases and checks the app zip against the release's SHA-256 file. That catches damaged downloads, not a compromised repository: both files come from the same place. Signed manifests and Authenticode signing are still to come.

### 6.2 Plugins

- `.mitplugin` contains `plugin.json.sig`: an Ed25519 signature over the canonical manifest, which includes a `files` hash list (SHA-256 of every file in the package, added by `modit plugin pack`).
- Publisher keys are registered with the ModIt plugin registry. Verified publishers get a registry countersignature.
- **Revocation:** the app periodically fetches a signed revocation list (plugin IDs/versions, publisher keys). Revoked plugins are disabled with an explanation. If offline, the last list is used.
- Installed plugin folders are read-only to the user's normal processes after install (ACL), and their hashes are re-checked at load (fast path: hash the manifest and entry binary; full check weekly).

## 7. Network

- HTTPS only (except `localhost` during plugin development). System trust store. No certificate pinning by default (it breaks corporate proxies), but update and registry endpoints validate signed payloads independently of TLS.
- Proxy settings: system proxy by default.
- Privacy controls: "Send file hashes to sources to identify unknown files" (default: ask the first time), "Load remote images in mod descriptions" (default: on for enabled sources, off for unknown domains), and optional anonymous telemetry (**default off**, opt-in, documented payload).

## 8. Protocol handlers and deep links

- `modit://` and (optional, user-enabled) `nxm://` are registered per user (HKCU), never machine-wide.
- A launched handler forwards the URI over the single-instance pipe (DACL: current user SID) and exits.
- Every deep link is parsed strictly against an allowlist of actions (`import`, `open`). Each action requires the user's confirmation and shows its parameters (e.g., the URL domain). There are no actions that execute, delete, or deploy directly.

## 9. Mod content safety (honest limits)

ModIt cannot guarantee that mods are safe. They contain code (DLLs, scripts, jars). What ModIt does:
- Shows provenance and whether the hash matches the source.
- Optional on-demand scan through Windows Defender (`MpCmdRun`/AMSI) for newly downloaded archives (opt-in, off by default for performance; to be evaluated).
- Never executes mod content itself (no running installer EXEs, no FOMOD C# scripts, no BepInEx code outside the game).
- Forge/NeoForge installer jars (official, hash-verified) run sandboxed with network limited to official hosts.

## 10. Linux mapping (future)

| Windows | Linux |
|---|---|
| AppContainer | bubblewrap (user namespaces) with a read-only bind of the plugin dir, private /tmp, no network namespace access (`--unshare-net`) |
| Job Object limits | cgroups v2 (systemd scope) / `prlimit`; seccomp filter |
| ACL path scoping | Landlock rules + bind mounts |
| Credential Manager | libsecret / Secret Service |
| Named pipe DACL | Unix domain socket in `$XDG_RUNTIME_DIR` (0700) |

## 11. Security review gates

- Threat model reviewed at each milestone that adds an attack surface (plugins, archives, protocol handlers, online services).
- Fuzzing: archive path validator, manifest parser, `.mwlist` parser, UI document parser, and JSON-RPC framing (SharpFuzz).
- A dependency vulnerability scan (`dotnet list package --vulnerable`) in CI. Reproducible builds where feasible.

## 12. Threat-model review: Milestone 8 (2026-11-29)

Scope: everything added through M8 (plugin protocol and host broker, game/source plugins, archives, modlists, `.mwlist`/`.mrpack`/r2modman imports, plugin packages, the registry, diagnostics). Method: the threats in §1, checked against the code, plus a mutation-fuzzing pass (`tests/ModIt.Fuzz.Tests`, 12 targets, 20,000 iterations each, reproducible seeds). **Seven real bugs were found and fixed:**

| # | Area (threat) | Finding | Status |
|---|---|---|---|
| 1 | Plugin responses (T1) | System.Text.Json accepts `null` for non-nullable members and inside lists/dictionaries, so a hostile plugin could crash host code (e.g. `{"games":[null]}`). | **Fixed:** `ProtocolJson.Read` checks every non-nullable value against the contracts' nullability annotations. The host uses it for every plugin response and request; the SDK uses it for host messages. |
| 2 | Plugin manifests (T1) | A missing `publisher.name` or permission name crashed validation (null key). | **Fixed:** manifests are null-checked when parsed. |
| 3 | Archives (T3) | Corrupt archives surfaced 5+ exception types from the decoder; some reached the user as "internal error". | **Fixed:** all decoder failures are reported as `UnsafeArchiveException` ("damaged or not a valid archive"). Fuzzing confirmed nothing is ever written outside the destination. |
| 4 | Plugin packages (T1/T2) | A malformed publisher key made signature checking throw instead of failing. | **Fixed:** treated as an invalid signature. |
| 5 | Plugin packages (T1) | Control characters (NUL) in package file names reached the file system API. | **Fixed:** rejected as unsafe paths, along with names over 260 characters. |
| 6 | Modlists (T5) | Duplicate keys or invalid UTF-8 in the free-form JSON parts (source references, extensions) escaped as unexpected exceptions. | **Fixed:** reported as invalid modlists. |
| 7 | Minecraft plugin | `quilt.mod.json` whose root isn't an object threw inside the plugin. | **Fixed** (the plugin is sandboxed, so the impact was a failed install). |

**Supply chain (T2), implemented in M8:**
- **Signed packages:** `.mitplugin` packages carry `package.json` (SHA-256 and size of every file) and `package.sig`, a signature over it. Any missing, extra or changed file fails verification.
- **Re-checked on every load:** installed packaged plugins are verified again each time they load, so tampering after install stops the plugin.
- **Publisher pinning:** an update must be signed by the same publisher key as the installed version.
- **No shadowing:** a package can't replace a plugin that ships with ModIt.
- **Installed off:** new plugins arrive disabled with nothing granted.
- **Signed registry index:** it is verified against pinned root keys and refused when expired or older than the last accepted one (rollback). Package downloads must match the index's SHA-256 and be signed by the listed publisher.
- **Revocation:** a plugin version or a publisher key can be revoked. Revocations take effect immediately, stop running instances, and persist while offline.
- **Algorithm change:** **ECDSA P-256 / SHA-256**, in the .NET base library on every platform, replaces the Ed25519 planned in §6, which would have needed a third-party native library. The trust model is unchanged.

**Privacy:**
- **Diagnostics bundles and crash reports:** these remove the user's profile path, account name, e-mail addresses and credential-like values. They stay on the PC; nothing is uploaded, and the user decides whether to share a bundle.
- **Dependency scan:** `dotnet list package --vulnerable --include-transitive` found no known-vulnerable packages on 2026-11-29.

**Still open (most need the owner):**
- **Code signing and updates:** Authenticode signing of ModIt itself, and a signed updater. Both need a certificate or Azure Trusted Signing, plus a decision on update hosting. Bundled plugins aren't re-verified at load; they rely on the (future) signed app install.
- **Registry operations:** no registry is configured in builds. Running one needs hosting, a root key generated and kept offline by the owner, and publisher verification.
- **Installed plugin folders** aren't yet read-only to the user's other processes (ACLs).
- **Secrets storage** (Credential Manager) isn't needed yet: no plugin stores credentials.
- **Optional AMSI scanning of mod content (T4)** isn't implemented.
- **CI:** CI with the vulnerability scan and fuzzing needs CI hosting (an open decision).
