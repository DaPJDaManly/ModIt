# Mod Source Integration Specification

> Status: Design. No source plugin is implemented yet. Repository facts were researched on 2026-11-28 and **must be re-verified against each provider's current official terms before that plugin ships.** Terms change. Items marked ⚠ are unconfirmed or need direct confirmation from the provider.

## 1. Principles

1. **Only use methods the source permits:** official APIs, official download endpoints, user-authorized authentication, or opening the source's own page in the user's browser.
2. **No circumvention.** Never bypass login, premium gates, captchas, rate limits, paywalls, "download through the website" requirements, or author distribution settings. No scraping of HTML where an API exists or where terms forbid it. No headless-browser automation of sites.
3. **Be honest in the UI.** If a source doesn't allow in-app downloads for a file, the UI says so and offers the assisted flow. It doesn't show a fake "Download" button.
4. **Attribution and provenance.** Display the author, license, and source link wherever mod info is shown. Store provenance with every archive.
5. **Independence.** No source is required. Losing a source never breaks installed mods, profiles, or local archives.

## 2. Capability model

Every source plugin publishes a **capability document**. The core and UI decide behavior from it, never from the source's name.

```jsonc
{
  "source": "nexus",
  "displayName": "Nexus Mods",
  "auth": {
    "modes": ["apiKey", "sso"],             // none | apiKey | oauth | sso | session
    "required": { "metadata": true, "download": true }
  },
  "capabilities": {
    "search": "supported",                    // supported | unsupported | limited
    "metadata": "supported",
    "changelogs": "supported",
    "updateCheck": "supported",
    "dependencies": "limited",                // e.g., requirements listed but not machine-readable versions
    "fileHashes": "limited",                  // md5 lookup available, no sha256
    "download": {
      "direct": { "condition": "account.tier == 'premium'" },
      "handoff": { "kind": "protocol", "scheme": "nxm" },   // website "Mod Manager Download" button
      "browser": true,                         // open page, user downloads, ModIt imports
      "manual": true
    },
    "collections": "supported",
    "rateLimits": { "hourly": 500, "daily": 20000, "source": "provider headers" }
  },
  "terms": {
    "url": "https://help.nexusmods.com/article/114-api-acceptable-use-policy",
    "requiresAppRegistration": true,
    "attributionRequired": true
  }
}
```

Capabilities can depend on the account (e.g., premium) and on the individual mod (e.g., CurseForge's per-project distribution flag). The plugin evaluates per-file **acquisition options** at request time:

`source/acquisitionOptions {modRef, fileRef}` → an ordered list such as `[{kind:"direct"}, {kind:"handoff"}, {kind:"browser", url}, {kind:"manual"}]`, each with a user-facing explanation.

## 3. Contract (host → source plugin)

| Method | Purpose |
|---|---|
| `source/describe` | Capability document (above) |
| `source/games` | Which game identifiers this source serves, with a mapping (e.g., Nexus domain `skyrimspecialedition` → ModIt game `skyrimse`; Thunderstore community `repo` → `repo`) |
| `source/auth.status` / `auth.begin` / `auth.complete` / `auth.signOut` | Auth flows. Credentials are stored with `host/secrets` only. |
| `source/search {game, query, filters, cursor}` | Paged results (if supported) |
| `source/getMod {modRef}` | Name, author, summary, description (sanitized markup), images, categories, license, URLs, endorsements/downloads if provided |
| `source/listFiles {modRef}` | Versions/files with dates, sizes, game versions, loaders, dependencies, hashes |
| `source/checkUpdates {refs[]}` | Batched update check (respects rate limits) |
| `source/acquisitionOptions {fileRef}` | See §2 |
| `source/download {fileRef, option}` | Performs a permitted download via `host/net.fetch` (`responseType:"download"`) and returns the archive handle plus expected hashes |
| `source/handleProtocol {uri}` | Handles protocol hand-offs (e.g., `nxm://…`) forwarded by the core |
| `source/identify {archiveHash, fileName, size, md5?}` | "What mod is this file?" Used after manual/browser downloads and for imports. |
| `source/resolveRef {ref}` | Converts a `.mwlist` source reference into a concrete file (or explains why it can't) |

**Source references** are opaque, plugin-defined, stable JSON objects, for example:
- `{"source":"thunderstore","community":"repo","package":"Author-ModName","version":"1.2.3"}`
- `{"source":"nexus","game":"skyrimspecialedition","modId":12604,"fileId":123456}`
- `{"source":"modrinth","projectId":"AANobbMI","versionId":"…"}`
- `{"source":"github","repo":"owner/name","tag":"v1.2.0","asset":"mod.zip"}`
- `{"source":"url","url":"https://…","sha256":"…"}`

## 4. The user-assisted download flow

Used whenever direct download isn't permitted for this user or file:

```
1. ModIt shows the mod (when the source permits showing metadata) with a clear notice:
   "Nexus Mods requires downloads by free accounts to be started on their website."
2. [Open download page] → host/ui.openExternal(url to the specific file's page).
3. ModIt creates a "pending manual download" entry: expected file name pattern, size, hash (if known).
4. The user downloads in their browser. Either:
   a. The site offers a mod-manager hand-off (nxm://), and ModIt receives the URI via the registered
      protocol handler and completes the download through the API (permitted, user-initiated), or
   b. The file lands in the browser's download folder. ModIt's watcher (opt-in) or a drag-and-drop
      onto the window imports it.
5. ModIt verifies it (hash/size when known), identifies it (source/identify), links it to the pending entry,
   and continues the install into the right game and profile.
```

For modlist imports with many manual files, the UI presents a **checklist** ("12 files need your action"), opening pages one at a time at the user's pace. It never auto-opens dozens of tabs.

## 5. Per-repository findings

### 5.1 Thunderstore — first source to ship

> **Implemented in M4** (`plugins/sources/ModIt.Source.Thunderstore`). Verified 2026-11-28:
> - **Index:** `GET /c/{community}/api/v1/package-listing-index/` returns a gzipped JSON array of chunk URLs on `*.thunderstore.io`. Each chunk is a gzipped JSON array in the v1 package format (`full_name`, `owner`, `categories`, `is_deprecated`, `has_nsfw_content`, and `versions[]` with `version_number`, `dependencies`, `download_url`, `downloads` and `file_size`).
> - **Chunk integrity:** chunk URLs contain the SHA-256 of the gzipped bytes (`…/sha256/<hex>….blob`). ModIt verifies it and caches chunks by hash.
> - **Size:** the R.E.P.O. community had about 7,000 packages in 3 chunks (about 1 MB each, gzipped).
> - **Downloads:** `https://thunderstore.io/package/download/{owner}/{name}/{version}/` redirects to the CDN.
> - **No hashes:** neither the index nor the experimental package endpoint provides file hashes.
> - **User-Agent:** ModIt sends `ModIt/<version> (open-source mod manager; …)`, without user data.



| Topic | Finding |
|---|---|
| Access | Public HTTP API, no auth needed for reads/downloads. Community-scoped v1 endpoints (`/c/{community}/api/v1/package/`) and `/api/experimental/` endpoints. ⚠ There's no single official API doc page. Treat the OpenAPI schema served by Thunderstore as the reference, and contact Thunderstore before shipping, as a courtesy and for guidance on load. |
| Volume | Community package listings can be large. Cache aggressively with conditional requests, refresh incrementally, and never poll frequently. |
| Packages | Zip with `manifest.json` (name, version_number, dependencies as `Namespace-Name-Version`), `icon.png`, `README.md`. |
| Download | Direct package download URLs exposed by the API. **Direct download: supported.** |
| Profile codes | r2modman/Thunderstore Mod Manager share profiles via a Thunderstore-hosted profile code. ⚠ The format is undocumented. Implement import only if Thunderstore confirms it's acceptable for third-party use. Otherwise support r2modman *exported profile files*. |
| License | Per package. Show it where provided. |

### 5.2 Nexus Mods

| Topic | Finding |
|---|---|
| Policy | The **API Acceptable Use Policy** applies to all third-party apps. Personal API keys are tolerated only for apps in testing or for personal use. **Public applications must contact Nexus support with a testing build and get registered.** Nexus may deny registration. Requests must carry identifying headers (application name/version). |
| Auth | Personal API key (development only); SSO for registered apps, which gives a per-user key after the user approves on nexusmods.com. ⚠ Nexus has been introducing OAuth for its newer APIs. Confirm the current recommended flow during registration. |
| Rate limits | Published help article: **20,000 requests / 24 h and 500 / hour** after that; mod downloads and update checks count. ⚠ Verify the current figures. Use rate-limit response headers as the source of truth. |
| Downloads | Premium accounts can request download links via the API. **Non-premium users must start downloads on the website** (the "Mod Manager Download" button issues an `nxm://` link with a short-lived key, which the manager then redeems through the API). ModIt registers as an `nxm` handler (opt-in, user-confirmed) and implements exactly that flow. ⚠ Confirm the rules for the `nxm` flow and the premium link API with Nexus during app registration. |
| Hashes | MD5 search endpoint for identifying files. No SHA-256 from Nexus, so ModIt computes and records SHA-256 locally for modlists. |
| Collections | Nexus Collections are a Nexus product with their own terms. Import support (resolving a collection into a ModIt profile through the API) only if permitted under the registration. |
| **Blocking item** | **No public release with Nexus downloads until Nexus approves the application.** Until then, installs need each tester's own personal API key (allowed by the AUP for testing), and the testing build is what Nexus reviews. |
| Browsing (built, 2026-12-01) | Nexus support confirmed by email that the **GraphQL endpoint** (`https://api.nexusmods.com/v2/graphql`) can be used **without registering** for most metadata when no files are downloaded. Downloads need the REST API or **OAuth with PKCE** after registration. `plugins/sources/ModIt.Source.Nexus` is browse-only (`browseOnly` in `source/describe`): `mods` with `filter` (game domain, `adultContent: false` unless the user turns on adult mods in Settings, `nameStemmed`, and the ranges chosen in Filters), `postFilter` (`categoryName`, so the `categoryName` facet keeps every category's count), `sort` and `count` (Nexus returns at most 80). An explicit `null` postFilter is refused ("A name [] was not found"), so it's left out. Each mod links to `https://www.nexusmods.com/<domain>/mods/<modId>`. The host sends `Application-Name` and `Application-Version` on every request. GraphQL rate limits aren't published; results are cached 5 minutes in the plugin and only fetched for what the user is viewing. `tests/ModIt.Plugins.Tests/LiveNexusCheck.cs` (`MODIT_LIVE_NEXUS=1`) checks the real API. |
| Testing build (built, 2026-12-03) | The registration step Nexus asks for: "a testing build of your application which can be used with a personal API key". The `apikey` secret setting (`"header": "apikey"` in the manifest, so the host sends it in Nexus' `apikey` header rather than as a bearer token) is kept in Windows Credential Manager and never reaches the plugin. `source/describe` sets `installsNeed: "apikey"`, so the source stays browse-only until the key is saved. Installs use v1: `games/{domain}/mods/{id}/files.json` (archived files left out; versions are recorded as `<file version>+f<file id>`, since several files share a version) and `.../files/{file_id}/download_link.json`; the host downloads from `*.nexus-cdn.com` / `*.nexusmods.com` and never sends the key there. Non-premium accounts get 403 and are told to download from the site; `nxm://` links work as below. The host passes only rate-limit headers (`X-RL-*`, `X-RateLimit-*`, `Retry-After`) back to plugins, and 429s say which limit was hit and when it resets. Browsing still uses GraphQL without the key. The User-Agent names the OS, architecture and runtime, as Nexus asks. **Personal keys are for testers only (AUP); signing in with OAuth + PKCE replaces them once Nexus issues a client id.** |
| `nxm://` links (built, 2026-12-03) | The source declares `linkSchemes: ["nxm"]` in `source/describe`. On the Plugins page the user can make ModIt the current user's handler (`HKCU\Software\Classes\nxm`, command `"ModIt.exe" [--home …] --open-link "%1"`); the confirmation names the program it replaces (Vortex, MO2), and ModIt only removes a registration that's its own. A link started while ModIt runs is handed over a per-user named pipe (one per data folder). The host passes the link to `source/openLink`; the plugin reads `nxm://<domain>/mods/<id>/files/<file id>?key=…&expires=…` (expired links, unknown games and odd keys are refused; `user_id` is dropped), looks up the mod's name (`mods/<id>.json`) and the file, and returns them with the one-time `key`/`expires` as download context. ModIt shows the mod and file and asks which modlist to add it to; nothing is downloaded until the user chooses, and the one-time key is only used for that file (`download_link.json?key=…&expires=…`). Package ids are `<name slug>-<mod id>` so modlists show readable names. |

### 5.3 Modrinth

| Topic | Finding |
|---|---|
| Access | Public REST API (Labrinth v2). Reads need no auth. A token is needed for user-specific actions. |
| Requirement | **A uniquely identifying User-Agent is required** (e.g., `modit/0.4.0 (+https://modit.app)`). Generic library user agents risk being blocked. We use a project contact URL rather than any user's personal email. |
| Rate limit | Widely reported as **300 requests/minute per IP**. ⚠ Confirm on docs.modrinth.com, and honor `X-Ratelimit-*` headers and `429` responses. |
| Downloads | Direct CDN URLs with SHA-1/SHA-512 hashes in the version files. **Direct download: supported.** |
| Formats | `.mrpack` is an open modpack format, fully supported for import/export. |
| Hash lookup | Version lookup by file hash: good for identifying manual imports. |

**M7 implementation (`plugins/sources/ModIt.Source.Modrinth`):**
- **Network scope:** `api.modrinth.com` and `cdn.modrinth.com`.
- **Packages and filtering:** packages are identified by slug. Search and resolve are filtered by the game's `loader` and `gameVersion` settings, passed as `context`; a Quilt instance also accepts Fabric builds.
- **Release choice:** the newest compatible release is used, falling back to a pre-release when there is no release. Required dependencies come back unpinned (`""` = any compatible version), unless the author pinned a build.
- **Download integrity:** the download ticket carries Modrinth's SHA-512, which the host verifies.
- **`.mrpack` import:** reads `modrinth.index.json` and imports CDN-hosted client files by project/version id. Files hosted elsewhere, server-only files and `overrides/` are reported as notes, not imported.
- **Not done yet:** `.mrpack` export, hash lookup for local files, and honoring the `X-Ratelimit-*` headers. The plugin is light (5-minute response cache, ≤ 4 concurrent requests), but it doesn't read those headers yet.
- **User-Agent:** still the development string without a public project URL or contact, which Modrinth recommends adding. Set it before a public release.
- **Live check:** a read-only search and resolve against the real API passed on 2026-11-29 (`LiveModrinthCheck`, opt-in).

### 5.4 CurseForge

| Topic | Finding |
|---|---|
| Access | The official CurseForge Core API needs an **API key from the CurseForge console**. Third-party apps must apply. Overwolf has stated it does not condone scraping or unauthorized API use. ⚠ Review the current API terms on whether an open-source desktop app can embed a key. If not, users supply their own key, or the integration is limited. |
| Author control | The per-project **`allowModDistribution`** setting decides whether third-party apps may distribute the project's files. When distribution is disallowed, the API omits the download URL. **ModIt must then use the browser flow** (open the file page, user downloads, ModIt imports by fingerprint/hash). Never construct CDN URLs manually. |
| Hashes | CurseForge uses a "fingerprint" (MurmurHash2 over whitespace-stripped bytes) for file matching. Implement it for identification only. |
| Formats | CurseForge modpack zip (`manifest.json` + `overrides/`) import/export. |
| Priority | After Modrinth for Minecraft. Gated on API terms review. |

**Status (2026-11-29): deferred by the owner.**
- **What was found:** developers report that the third-party terms make keys per-application, non-transferable and not shareable (so no key in open-source code), forbid caching API data, and bar products that "compete directly or indirectly" with CurseForge. Since July 2026, CDN downloads also need the key.
- **What a CurseForge source needs:** the owner's own approved key and a reading of the current terms. Keys come from the CurseForge for Studios console, after an application. The source would also have to honor `allowModDistribution` / missing download URLs through the user-assisted flow.
- **Already in place:** the M7 groundwork CurseForge would reuse (whole-archive installs, game settings as source context, manual-file import).

### 5.5 GitHub Releases

- REST API: unauthenticated limit 60 requests/hour per IP, 5,000/hour with a user token. Prefer conditional requests (`ETag`).
- Optional user token, stored in secrets, with the minimal scope (public read only).
- Release assets are direct downloads. Releases often lack hashes, so we compute and pin SHA-256 on first download.
- Licensing comes from the repository license. Show it.

**Implemented (2026-11-29) as "Group mods (GitHub)", `plugins/sources/ModIt.Source.GitHub`:** one public repository, set on the Plugins page, holds a group's own mods for every game (game key `*`).
- **Mod versions:** each release is one version of one mod. The tag is `<mod>-v<version>`, the first asset is the mod file, and the notes end with a hidden `<!-- modit:{"v":1,"game":…,"id":…,"name":…,"version":…} -->` marker. Releases without a marker are ignored.
- **Browsing and installing:** anonymous. The token, when saved, is sent only to raise GitHub's 60-requests-per-hour anonymous limit. Downloads are checked against GitHub's own asset `digest` (SHA-256), verified by the host.
- **Posting:** `source/publish` creates the release, then uploads the file to `uploads.github.com` through a read-only handle. A failed upload deletes the release and tag again, and the same version can't be posted twice.
- **Token:** posting needs a fine-grained token with "Contents: Read and write" on that repository. It's kept in Windows Credential Manager and attached by the host (`net.auth`); the plugin never sees it.
- **Requirements from other sources:** when a posted zip has a Thunderstore `manifest.json`, its `dependencies` are stored in the marker (`requires`, with `source: modit.source.thunderstore`) and listed in the notes. Installing pulls them from Thunderstore first, through cross-source dependencies (`DependencyDto.source`).
- **Not done:** live validation against github.com, which waits for the owner's repository and token; dependencies between group mods; editing or deleting posted versions from ModIt (use GitHub's website).

### 5.6 Direct URL

- User-pasted or modlist-provided HTTPS URLs only. Each URL triggers a confirmation the first time a domain is used.
- Hash pinning is required in modlists (`sha256`). If the download doesn't match, it's rejected.
- No credentials or cookies are forwarded.

### 5.7 Local files

Always available: drag-and-drop, "Install from file", watched folders, and bulk import of existing archive folders (e.g., Vortex's downloads folder or an MO2 downloads folder). Identification is attempted through all enabled sources' `identify`, with a privacy setting controlling whether hashes may be sent to sources at all.

### 5.8 Others (later)

Steam Workshop: **read-only awareness** (show subscribed items and avoid conflicts). No downloading outside Steam. Also mod.io (official API with an API key and terms; per-game opt-in by publishers), Paradox Mods, and GameBanana (⚠ terms to review). Each needs its own terms review before a plugin is written.

## 6. Rate limiting and caching (host-enforced)

- Each source declares limits. The host's per-source token-bucket limiter applies them across all plugin requests, on top of server-sent `Retry-After` and rate-limit headers.
- The metadata cache is stored in plugin KV with TTLs. Update checks are batched and scheduled (default: on game open, at most once per 6 hours per source), never on a tight loop.
- Offline mode: all sources are disabled, and the cache is shown as stale but usable.

## 7. Legal and compliance checklist (per source, before release)

- [ ] Current terms of service and API terms reviewed and linked in the capability document.
- [ ] App registration or approval obtained where required (Nexus, CurseForge; Thunderstore courtesy contact).
- [ ] Rate limits implemented and tested against recorded `429` fixtures.
- [ ] Attribution: author name, link, and license shown on every mod detail view.
- [ ] Downloads only through permitted methods; the browser flow covers the rest.
- [ ] No caching or redistribution of files beyond the user's own machine.
- [ ] Description rendering is sanitized (no remote scripts; images loaded only if the user allows remote content).
