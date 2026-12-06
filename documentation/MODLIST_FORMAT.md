# Modlist Format Specification (`.mwlist`)

> Status: **Draft 0.1.** This format is open: anyone may implement readers and writers. The extension name is provisional (see PROJECT_OVERVIEW.md §5).
>
> **Implemented in M5** (`src/ModIt.Modlists`, `ModIt.Core/ModlistService.cs`):
> - **Fields:** `format`, `formatVersion`, `id`, `revision`, `previousRevisionHash`, `name`, `summary`, `authors`, `createdAt`, `generator`, `license`, `game`, `mode`, `mods[]` (`key`, `name`, `version`, `versionPolicy`, `required`, `enabled`, `priority`, `files[]` with `fileName`, `size`, `hashes.sha256`, `sources[]`, `install.planHash`, `install.choices.fomod` and `redistribution`; `dependencies`; `attribution`), `order.assetPriority`, `instructions` (read only) and `extensions` (preserved).
> - **`game.id`:** the ModIt game key `"<gamePluginId>:<gameType>"`, for example `modit.game.repo:repo`.
> - **Source references:** use the source plugin id as `source`, plus that source's fields (for Thunderstore: `package` and `version`).
> - **Not yet produced or applied:** `configs`, `groups` (optional components), `compatibility` and bundled files (§7).



## 1. Goals

1. **Reproducible:** describes an installation precisely enough to rebuild it (exact mode) or approximate it with compatible updates (flexible mode).
2. **Redistribution-safe:** by default it contains *references and hashes*, not mod files. Files are fetched from their original sources, or provided by the receiving user.
3. **Tool-neutral:** plain JSON with a published JSON Schema. Game-specific data lives in namespaced sections owned by game plugins.
4. **Versioned:** both the format and each modlist have versions. Lists can be updated and diffed.
5. **Safe to import:** contains no executable content, and importing never runs anything.

Prior art considered: Wabbajack (hash-exact lists from original sources), Modrinth `.mrpack` (open, hash-verified, overrides), CurseForge manifest, Nexus Collections, packwiz (TOML, reproducible), and r2modman profile exports.

## 2. Container

A `.mwlist` file is one of:

- **Plain JSON** (`modlist.json` content, UTF-8). Suitable for links and small lists.
- **Zip container** (detected by the `PK` signature) containing:

```
modlist.json                 required — the manifest (§3)
configs/…                    optional — config files referenced by the manifest
patches/…                    optional — small user-authored patch files (e.g., ini fragments)
bundled/<sha256>             optional — mod files ONLY where redistribution is permitted (§7)
media/cover.png              optional
LICENSES/…                   required if bundled/ is non-empty
```

The MIME type proposal is `application/vnd.modit.modlist+json` (plain) and `application/vnd.modit.modlist+zip`.

## 3. Manifest (`modlist.json`)

```jsonc
{
  "$schema": "https://schemas.modit.app/mwlist/0.1.json",
  "format": "mwlist",
  "formatVersion": "0.1",

  "id": "c7f1b8a2-5d6e-4c1f-9a77-0f5f1e2a9c11",      // stable list identity (UUID), kept across revisions
  "revision": 7,                                       // monotonically increasing
  "previousRevisionHash": "sha256:…",                 // hash chain for version history
  "name": "Cozy Survival",
  "summary": "Lightweight survival overhaul with QoL",
  "authors": [{ "name": "ExampleAuthor" }],            // display names only; no emails by default
  "createdAt": "2026-11-28T18:00:00Z",
  "generator": { "name": "ModIt", "version": "0.6.0" },
  "license": "CC-BY-4.0",                              // license of the modlist document itself
  "tags": ["survival", "qol"],

  "game": {
    "id": "skyrimse",                                  // ModIt game id (plugin-defined)
    "version": { "exact": "1.6.1170.0", "compatible": ">=1.6.1130" },
    "edition": "anniversary",
    "store": null                                      // not required; informational only
  },

  "loader": {                                          // optional; game-specific meaning
    "id": "skse64", "version": "2.2.6"
  },

  "mode": "exact",                                     // "exact" | "flexible" (default per mod can override)

  "mods": [ /* §4 */ ],
  "groups": [ /* §5 optional components */ ],
  "order": { /* §6 */ },
  "configs": [ /* §8 */ ],
  "instructions": [ /* §9 */ ],
  "compatibility": { /* §10 */ },

  "extensions": {                                      // namespaced game/plugin data
    "modit.game.skyrimse": { "ini": { "SkyrimPrefs.ini": { "Display": { "iSize W": null } } } }
  }
}
```

## 4. Mod entries

```jsonc
{
  "key": "skyui",                                      // unique within the list; used by order/groups
  "name": "SkyUI",
  "version": "5.2SE",
  "versionPolicy": "exact",                            // exact | compatible | latest  (inherits list mode)
  "versionRange": null,                                // e.g. "^5.2" for compatible, source-interpreted
  "required": true,                                    // false ⇒ optional (also see groups)

  "files": [{
    "role": "main",
    "fileName": "SkyUI_5_2_SE-12604-5-2SE.7z",
    "size": 3260517,
    "hashes": { "sha256": "…", "md5": "…" },           // sha256 REQUIRED (except starter entries); others optional
    "sources": [                                       // ordered alternatives; first resolvable wins
      { "source": "nexus", "game": "skyrimspecialedition", "modId": 12604, "fileId": 35407 },
      { "source": "url", "url": "https://example.org/skyui.7z" }
    ],
    "install": {                                       // replayable installer decisions
      "plan": "game-default",                          // or "explicit"
      "choices": { "fomod": { "steps": [ { "step": "Main", "groups": [ { "group": "Core", "options": ["Core files"] } ] } ] } },
      "planHash": "sha256:…"                           // hash of resulting mapping, to detect drift
    },
    "redistribution": "not-permitted"                  // not-permitted | permitted | unknown
  }],

  "dependencies": [ { "key": "skse64" } ],
  "conflicts": [],
  "enabled": true,
  "priority": 120,                                     // asset priority (higher wins)
  "notes": "Requires SKSE.",
  "attribution": { "author": "schlangster", "url": "https://www.nexusmods.com/skyrimspecialedition/mods/12604", "license": null }
}
```

(The IDs and hashes above are illustrative.)

Rules:
- `files[].hashes.sha256` and `size` are mandatory. They're how we verify that a file obtained from *any* source is the right file, which is what makes manual downloads safe to accept.
- **Starter entries** are the one exception. A list that has only been planned, not installed yet, may leave out `sha256` for a file whose version policy is `latest` and which names a source `package`. ModIt then installs that source's newest main file as it comes and can't check it, and it won't accept a file the user provides in its place. Install the list, then export the profile: the exported list gives every file's `sha256`, `size` and file version, so it can be installed exactly. `size` may be `0` in a starter entry.
- `sources` contains only references (§3 of MOD_SOURCE_INTEGRATION_SPEC.md). It never contains credentials, API keys, or signed or expiring download URLs.
- Dependencies reference other `key`s in the list. External, unlisted dependencies are expressed as `{ "source-ref": {…}, "range": "…" }` and resolved at import.

## 5. Optional components

```jsonc
"groups": [
  { "id": "graphics", "title": "Graphics options", "select": "one",   // one | any | atLeastOne
    "default": ["hd-textures"],
    "options": [
      { "id": "hd-textures", "title": "HD Textures (8 GB VRAM)", "mods": ["tex-hd"] },
      { "id": "perf-textures", "title": "Performance textures",  "mods": ["tex-perf"] }
    ] }
]
```

Mods referenced only by non-selected options aren't installed. Choices are recorded in the importing profile.

## 6. Ordering

```jsonc
"order": {
  "assetPriority": ["unofficial-patch", "skyui", "tex-hd", "…"],     // low → high, by mod key
  "loadOrder": {                                                      // game-specific; validated by game plugin
    "kind": "modit.game.skyrimse/plugins",
    "entries": [ { "file": "unofficialskyrimspecialeditionpatch.esp", "enabled": true },
                 { "file": "SkyUI_SE.esp", "enabled": true } ]
  }
}
```

## 7. Bundled files (redistribution)

Bundling is allowed **only** when `redistribution: "permitted"` is backed by evidence:
- The mod's license permits redistribution (an SPDX identifier is stored), or
- the author has granted explicit permission (stored as a statement with a URL), or
- the file is authored by the modlist author (configs, patches).

For bundled files: `bundled/<sha256>`, an entry in `LICENSES/`, and attribution in the mod entry. ModIt's exporter **refuses** to bundle files marked `not-permitted` or `unknown`. It explains why, and falls back to references.

## 8. Configuration files

```jsonc
"configs": [
  { "root": "inis", "path": "SkyrimPrefs.ini", "mode": "patch",           // patch | replace
    "patch": { "format": "ini", "set": { "Display": { "bFull Screen": "0" } } } },
  { "root": "game", "path": "BepInEx/config/com.example.mod.cfg", "mode": "replace",
    "file": "configs/com.example.mod.cfg", "sha256": "…" }
]
```

Exporter safety:
- Prefer **patches** (only the changed keys) over whole files.
- Built-in deny rules strip likely secrets and personal data: keys/values matching token/password/apikey/email patterns, absolute paths containing the user profile, and machine-specific keys (resolution, GPU IDs, unless the user includes them). The export preview shows every config that will be included, and the user can exclude items.

## 9. Instructions

Human-readable steps that can't be automated, shown during import as a checklist:

```jsonc
"instructions": [
  { "id": "clean-masters", "when": "before-deploy", "title": "Clean DLC masters with SSEEdit",
    "body": "Markdown text…", "required": false, "url": "https://…" }
]
```

These are never executed. They're text and links only.

## 10. Compatibility

```jsonc
"compatibility": {
  "multiplayer": { "allPlayersRequire": ["moreupgrades"], "clientOnly": ["betterui"] },
  "knownIssues": [ { "title": "…", "mods": ["…"] } ],
  "testedWith": { "gameVersion": "1.6.1170.0", "modit": "0.6.0" }
}
```

## 11. Import algorithm

```
1. Parse and validate (JSON Schema + game plugin validation of extensions/order).
2. Check game & version: exact match → ok; within `compatible` → warn; else → strong warning.
3. User selects optional components.
4. Resolve every required file:
   a. Already in the local store by sha256 → done.
   b. Try each source in order via source/resolveRef + acquisitionOptions:
        direct → queue download (hash-verified)
        handoff/browser → add to the manual checklist
   c. No enabled source can resolve → "missing" with guidance (install the source plugin, provide the file manually).
5. Present a resolution summary: N ready, M downloading, K need your action, J missing.
6. Install with recorded choices (a FOMOD installer's `install.choices.fomod` is replayed without asking while every option still matches by name; otherwise its wizard opens with them filled in); verify planHash; flag drift.
7. Apply order, configs, extensions. Create a new profile (never modify an existing one in place unless the user picks "update").
8. Record the imported list id + revision on the profile for future updates.
```

Flexible mode: for `compatible`/`latest` entries, the resolver asks the source for the best matching version and records any deviation from the listed hashes in an import report.

## 12. Updates and history

- A profile linked to a modlist can **check for a newer revision** (from the original link, or a re-imported file).
- `modit modlist diff A B` and the UI show added, removed, and updated mods, order changes, and config changes.
- Each revision stores `previousRevisionHash`, giving a verifiable history chain. Local history keeps all imported revisions in the DB.

## 13. Sharing by link

- **Self-hosted:** any HTTPS URL serving the JSON. ModIt opens it via a `modit://import?url=` link, which **always** asks the user before fetching and shows the domain.
- **ModIt service (optional, future):** short links and hosting of the manifest JSON only (never mod files).
- **Offline:** the file itself.

## 14. Interop

| Format | Import | Export |
|---|---|---|
| Modrinth `.mrpack` | Yes | Yes (Minecraft) |
| CurseForge modpack zip | Yes (with assisted downloads where distribution is disallowed) | Yes |
| r2modman export (`.r2z`) | Yes | Later |
| MO2 profile (`modlist.txt`, `plugins.txt`) | Yes, read-only import via the Skyrim plugin | No |
| Wabbajack | Not planned initially | No |
| Nexus Collections | Only if permitted under Nexus app registration | No |

## 15. Versioning of the format

`formatVersion` follows `MAJOR.MINOR`. Readers must reject a higher MAJOR and must ignore unknown fields within a known MAJOR. Every change is recorded in this document's changelog, and the JSON Schema is published at a stable URL.
