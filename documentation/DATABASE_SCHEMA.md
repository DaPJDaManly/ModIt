# Database Schema

> Status: Design (schema v1 draft). Not implemented.

## 1. Files and settings

| File | Contents | Pragmas |
|---|---|---|
| `%LOCALAPPDATA%\ModIt\modit.db` | Library, games, profiles, plugins, downloads, modlists, settings, UI state | `journal_mode=WAL`, `synchronous=NORMAL`, `foreign_keys=ON`, `busy_timeout=5000` |
| `%LOCALAPPDATA%\ModIt\journal.db` | Deployment transactions and operations (crash recovery) | `journal_mode=WAL`, `synchronous=FULL` |
| `plugin-data\<id>\kv.db` | Per-plugin KV store | as modit.db |

The journal is kept in its own file so its stricter durability doesn't slow the main DB, and so it survives main-DB corruption. Recovery needs only `journal.db` plus the store.

Conventions:
- Primary keys are `INTEGER PRIMARY KEY` (rowid). Externally visible entities also get a `uid TEXT` (UUID v7) for export and links.
- Timestamps are `INTEGER` Unix milliseconds, UTC.
- JSON columns are `TEXT` validated by the app, and queried with SQLite JSON functions only where needed.
- Hashes are stored as `BLOB` (32 bytes for SHA-256, 16 for XxHash128) for compact indexes.
- Paths are stored relative to their root, with forward slashes. A `path_key` column holds the case-folded form for case-insensitive volumes.

## 2. Schema v1

### 2.1 Meta and settings

```sql
CREATE TABLE schema_migrations (
  version     INTEGER PRIMARY KEY,
  applied_at  INTEGER NOT NULL,
  app_version TEXT NOT NULL
);

CREATE TABLE settings (
  key   TEXT PRIMARY KEY,
  value TEXT NOT NULL            -- JSON
);
```

### 2.2 Storage volumes

```sql
CREATE TABLE stores (
  id          INTEGER PRIMARY KEY,
  root_path   TEXT NOT NULL UNIQUE,     -- e.g. C:\ModItStore
  volume_id   TEXT NOT NULL,            -- OS volume serial / fs UUID
  fs_type     TEXT,                     -- NTFS, ReFS, ext4…
  supports_hardlinks INTEGER NOT NULL,
  case_sensitive     INTEGER NOT NULL,
  created_at  INTEGER NOT NULL
);
```

### 2.3 Plugins

```sql
CREATE TABLE plugins (
  id            INTEGER PRIMARY KEY,
  plugin_id     TEXT NOT NULL,           -- modit.game.skyrimse
  version       TEXT NOT NULL,
  kind          TEXT NOT NULL CHECK (kind IN ('game','source','tool')),
  install_path  TEXT NOT NULL,
  manifest_json TEXT NOT NULL,
  manifest_sha256 BLOB NOT NULL,
  publisher_id  TEXT,
  trust_tier    TEXT NOT NULL CHECK (trust_tier IN ('first-party','verified','community','local')),
  signature_status TEXT NOT NULL,        -- valid | invalid | unsigned | revoked
  enabled       INTEGER NOT NULL DEFAULT 0,
  is_active_version INTEGER NOT NULL DEFAULT 1,
  installed_at  INTEGER NOT NULL,
  UNIQUE (plugin_id, version)
);
CREATE UNIQUE INDEX ux_plugins_active ON plugins(plugin_id) WHERE is_active_version = 1;

CREATE TABLE plugin_permission_grants (
  plugin_id   TEXT NOT NULL,
  permission  TEXT NOT NULL,             -- fs.game.read, net.http …
  scope       TEXT NOT NULL DEFAULT '',  -- host / path scope
  state       TEXT NOT NULL CHECK (state IN ('granted','denied','pending')),
  decided_at  INTEGER NOT NULL,
  decided_for_version TEXT NOT NULL,
  PRIMARY KEY (plugin_id, permission, scope)
);

CREATE TABLE plugin_audit_log (
  id         INTEGER PRIMARY KEY,
  plugin_id  TEXT NOT NULL,
  at         INTEGER NOT NULL,
  method     TEXT NOT NULL,
  permission TEXT,
  outcome    TEXT NOT NULL,              -- allowed | denied | error
  detail     TEXT                        -- redacted
);
CREATE INDEX ix_plugin_audit ON plugin_audit_log(plugin_id, at);
```

### 2.4 Games and installations

```sql
CREATE TABLE games (
  id              INTEGER PRIMARY KEY,
  game_id         TEXT NOT NULL UNIQUE,  -- skyrimse
  plugin_id       TEXT NOT NULL,         -- owning game plugin
  display_name    TEXT NOT NULL,
  artwork_json    TEXT,
  added_at        INTEGER NOT NULL,
  last_opened_at  INTEGER
);

CREATE TABLE game_installations (
  id            INTEGER PRIMARY KEY,
  uid           TEXT NOT NULL UNIQUE,
  game_id       INTEGER NOT NULL REFERENCES games(id),
  root_path     TEXT NOT NULL,
  store         TEXT,                    -- steam | gog | epic | xbox | manual | other
  store_ref     TEXT,                    -- app id etc.
  game_version  TEXT,
  edition       TEXT,
  store_id      INTEGER REFERENCES stores(id),  -- ModIt content store on the same volume
  baseline_captured_at INTEGER,
  status        TEXT NOT NULL DEFAULT 'ok',     -- ok | missing | changed
  detected_at   INTEGER NOT NULL,
  UNIQUE (game_id, root_path)
);
```

### 2.5 Content: archives, mods, staging

```sql
CREATE TABLE archives (
  id          INTEGER PRIMARY KEY,
  sha256      BLOB NOT NULL UNIQUE,
  size        INTEGER NOT NULL,
  md5         BLOB,
  sha1        BLOB,
  file_name   TEXT NOT NULL,              -- original name
  store_id    INTEGER NOT NULL REFERENCES stores(id),
  added_at    INTEGER NOT NULL,
  quarantined INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE archive_provenance (           -- where/how an archive was obtained (may be several)
  id          INTEGER PRIMARY KEY,
  archive_id  INTEGER NOT NULL REFERENCES archives(id) ON DELETE CASCADE,
  source      TEXT NOT NULL,                -- thunderstore | nexus | local | url …
  source_ref  TEXT NOT NULL,                -- JSON source reference
  method      TEXT NOT NULL,                -- direct | handoff | browser | manual | import
  obtained_at INTEGER NOT NULL
);

CREATE TABLE mods (
  id          INTEGER PRIMARY KEY,
  uid         TEXT NOT NULL UNIQUE,
  game_id     INTEGER NOT NULL REFERENCES games(id),
  name        TEXT NOT NULL,
  author      TEXT,
  summary     TEXT,
  category    TEXT,
  source_refs TEXT,                         -- JSON array of known source references (mod-level)
  license     TEXT,
  created_at  INTEGER NOT NULL
);
CREATE INDEX ix_mods_game ON mods(game_id);

CREATE TABLE mod_versions (
  id          INTEGER PRIMARY KEY,
  mod_id      INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
  version     TEXT NOT NULL,                -- as published (not necessarily SemVer)
  version_sort TEXT,                        -- normalized sortable key
  released_at INTEGER,
  metadata    TEXT,                         -- JSON: deps, provides, kind, loader, game versions
  UNIQUE (mod_id, version)
);

CREATE TABLE mod_version_archives (
  mod_version_id INTEGER NOT NULL REFERENCES mod_versions(id) ON DELETE CASCADE,
  archive_id     INTEGER NOT NULL REFERENCES archives(id),
  role           TEXT NOT NULL DEFAULT 'main',
  PRIMARY KEY (mod_version_id, archive_id)
);

CREATE TABLE stagings (
  id             INTEGER PRIMARY KEY,
  uid            TEXT NOT NULL UNIQUE,      -- folder name under store/staging
  mod_version_id INTEGER NOT NULL REFERENCES mod_versions(id),
  store_id       INTEGER NOT NULL REFERENCES stores(id),
  plan_hash      BLOB NOT NULL,             -- hash of InstallPlan mappings
  choices_json   TEXT,                      -- installer choices (replayable)
  file_count     INTEGER NOT NULL,
  total_size     INTEGER NOT NULL,
  created_at     INTEGER NOT NULL,
  UNIQUE (mod_version_id, plan_hash, store_id)
);

CREATE TABLE staging_files (                -- the hot, large table
  staging_id INTEGER NOT NULL REFERENCES stagings(id) ON DELETE CASCADE,
  root_id    TEXT NOT NULL,                 -- deploy root id from game plugin (game, data, inis…)
  rel_path   TEXT NOT NULL,
  path_key   TEXT NOT NULL,                 -- case-folded rel_path
  size       INTEGER NOT NULL,
  xxh128     BLOB NOT NULL,
  PRIMARY KEY (staging_id, root_id, path_key)
) WITHOUT ROWID;
CREATE INDEX ix_staging_files_path ON staging_files(root_id, path_key);

CREATE TABLE staging_choices (              -- migration 0003: an installer's choices for this staged install
  staging_id    INTEGER PRIMARY KEY REFERENCES stagings(id) ON DELETE CASCADE,
  installer     TEXT NOT NULL,              -- "fomod"
  choices_json  TEXT NOT NULL               -- steps → groups → option names, replayed by modlist imports
);
```

### 2.6 Profiles

```sql
CREATE TABLE profiles (
  id              INTEGER PRIMARY KEY,
  uid             TEXT NOT NULL UNIQUE,
  installation_id INTEGER NOT NULL REFERENCES game_installations(id),
  name            TEXT NOT NULL,
  strategy        TEXT NOT NULL,            -- hardlink | copy | symlink | launch-redirect
  settings_json   TEXT,                     -- launch args, env, save isolation…
  game_state_json TEXT,                     -- opaque, game-plugin-owned profile state (versioned by plugin)
  linked_modlist_uid TEXT,
  linked_modlist_revision INTEGER,
  created_at      INTEGER NOT NULL,
  last_deployed_at INTEGER,
  UNIQUE (installation_id, name)
);

CREATE TABLE profile_mods (
  profile_id     INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
  mod_id         INTEGER NOT NULL REFERENCES mods(id),
  staging_id     INTEGER NOT NULL REFERENCES stagings(id),   -- pins exact version + install choices
  enabled        INTEGER NOT NULL DEFAULT 1,
  priority       INTEGER NOT NULL,          -- higher wins file conflicts
  separator_label TEXT,                     -- for UI grouping rows (mod_id may reference a virtual 'separator' mod)
  pinned_version INTEGER NOT NULL DEFAULT 0,
  added_at       INTEGER NOT NULL,
  PRIMARY KEY (profile_id, mod_id)
);
CREATE UNIQUE INDEX ux_profile_priority ON profile_mods(profile_id, priority);

CREATE TABLE profile_load_order (           -- generic ordered list; meaning defined by game plugin
  profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
  list_kind  TEXT NOT NULL,                 -- e.g. 'plugins'
  position   INTEGER NOT NULL,
  entry_key  TEXT NOT NULL,                 -- e.g. 'SkyUI_SE.esp'
  enabled    INTEGER NOT NULL DEFAULT 1,
  locked     INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (profile_id, list_kind, position)
);
CREATE UNIQUE INDEX ux_load_order_entry ON profile_load_order(profile_id, list_kind, entry_key);

CREATE TABLE profile_config_overlays (
  id         INTEGER PRIMARY KEY,
  profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
  root_id    TEXT NOT NULL,
  rel_path   TEXT NOT NULL,
  mode       TEXT NOT NULL CHECK (mode IN ('patch','replace')),
  format     TEXT NOT NULL,                 -- ini | json | toml | bepinex-cfg | text
  content    TEXT NOT NULL,                 -- patch JSON or full text
  updated_at INTEGER NOT NULL,
  UNIQUE (profile_id, root_id, rel_path)
);

CREATE TABLE conflict_rules (               -- user overrides of priority per file/mod pair
  profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
  root_id    TEXT NOT NULL,
  path_key   TEXT NOT NULL,
  winner_mod_id INTEGER NOT NULL REFERENCES mods(id),
  PRIMARY KEY (profile_id, root_id, path_key)
);
```

### 2.7 Deployments (current state)

```sql
CREATE TABLE deployments (
  id              INTEGER PRIMARY KEY,
  installation_id INTEGER NOT NULL UNIQUE REFERENCES game_installations(id), -- one live deployment per install
  profile_id      INTEGER REFERENCES profiles(id),
  strategy        TEXT NOT NULL,
  journal_txn_uid TEXT NOT NULL,            -- txn that produced this state
  deployed_at     INTEGER NOT NULL
);

CREATE TABLE deployed_files (
  deployment_id INTEGER NOT NULL REFERENCES deployments(id) ON DELETE CASCADE,
  root_id       TEXT NOT NULL,
  path_key      TEXT NOT NULL,
  rel_path      TEXT NOT NULL,
  method        TEXT NOT NULL,              -- hardlink | copy | symlink | generated
  staging_id    INTEGER,                    -- NULL for generated
  xxh128        BLOB NOT NULL,
  size          INTEGER NOT NULL,
  displaced_original_sha256 BLOB,           -- non-NULL if an original file was backed up
  PRIMARY KEY (deployment_id, root_id, path_key)
) WITHOUT ROWID;

CREATE TABLE baseline_files (               -- original game files captured before first modification
  installation_id INTEGER NOT NULL REFERENCES game_installations(id),
  root_id    TEXT NOT NULL,
  path_key   TEXT NOT NULL,
  rel_path   TEXT NOT NULL,
  sha256     BLOB NOT NULL,                 -- content in backups/<inst>/baseline/<sha256>
  size       INTEGER NOT NULL,
  captured_at INTEGER NOT NULL,
  PRIMARY KEY (installation_id, root_id, path_key)
) WITHOUT ROWID;

CREATE TABLE snapshots (
  id              INTEGER PRIMARY KEY,
  installation_id INTEGER NOT NULL REFERENCES game_installations(id),
  profile_id      INTEGER,
  created_at      INTEGER NOT NULL,
  reason          TEXT NOT NULL,            -- pre-deploy | manual | pre-update
  manifest_path   TEXT NOT NULL             -- backups/<inst>/snapshots/<id>.json(.zst)
);
```

### 2.8 Downloads

```sql
CREATE TABLE downloads (
  id           INTEGER PRIMARY KEY,
  uid          TEXT NOT NULL UNIQUE,
  source       TEXT NOT NULL,
  source_ref   TEXT NOT NULL,               -- JSON
  state        TEXT NOT NULL CHECK (state IN
                 ('queued','running','paused','verifying','completed','failed','cancelled','awaiting-user')),
  method       TEXT NOT NULL,               -- direct | handoff | browser | manual
  file_name    TEXT,
  expected_size INTEGER,
  expected_sha256 BLOB,
  bytes_done   INTEGER NOT NULL DEFAULT 0,
  partial_path TEXT,
  archive_id   INTEGER REFERENCES archives(id),
  target_game_id INTEGER REFERENCES games(id),
  target_profile_id INTEGER REFERENCES profiles(id),
  error_code   TEXT,
  error_detail TEXT,
  created_at   INTEGER NOT NULL,
  updated_at   INTEGER NOT NULL
);
CREATE INDEX ix_downloads_state ON downloads(state);
-- NB: download URLs are NOT persisted when they are signed/expiring; plugins re-resolve on resume.
```

### 2.9 Modlists

```sql
CREATE TABLE modlists (
  id          INTEGER PRIMARY KEY,
  list_uid    TEXT NOT NULL UNIQUE,         -- the .mwlist "id"
  name        TEXT NOT NULL,
  game_id     TEXT NOT NULL,
  origin      TEXT NOT NULL,                -- authored | imported
  origin_url  TEXT,
  created_at  INTEGER NOT NULL
);

CREATE TABLE modlist_revisions (
  modlist_id  INTEGER NOT NULL REFERENCES modlists(id) ON DELETE CASCADE,
  revision    INTEGER NOT NULL,
  doc_sha256  BLOB NOT NULL,
  prev_sha256 BLOB,
  document    TEXT NOT NULL,                -- full modlist.json
  added_at    INTEGER NOT NULL,
  PRIMARY KEY (modlist_id, revision)
);
```

### 2.10 Source accounts and caches

```sql
CREATE TABLE source_accounts (              -- NO secrets here; secrets live in OS credential store
  source       TEXT PRIMARY KEY,
  display_name TEXT,
  tier         TEXT,                        -- e.g. premium / free (for capability evaluation)
  credential_ref TEXT,                      -- key name in credential store
  connected_at INTEGER
);

CREATE TABLE update_checks (
  mod_id      INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
  source      TEXT NOT NULL,
  latest_version TEXT,
  latest_ref  TEXT,
  checked_at  INTEGER NOT NULL,
  PRIMARY KEY (mod_id, source)
);
```

### 2.11 UI state

```sql
CREATE TABLE ui_layout_state (
  scope  TEXT PRIMARY KEY,                  -- 'workspace:skyrimse', 'page:downloads'
  state  TEXT NOT NULL                      -- JSON
);
```

## 3. Journal database (`journal.db`)

```sql
CREATE TABLE txns (
  uid             TEXT PRIMARY KEY,
  installation_uid TEXT NOT NULL,
  profile_uid     TEXT,
  kind            TEXT NOT NULL,            -- deploy | purge | restore-snapshot | config-apply
  state           TEXT NOT NULL CHECK (state IN ('planned','running','committed','rolling-back','rolled-back','failed')),
  strategy        TEXT,
  created_at      INTEGER NOT NULL,
  finished_at     INTEGER,
  app_version     TEXT NOT NULL
);

CREATE TABLE ops (
  txn_uid    TEXT NOT NULL REFERENCES txns(uid),
  seq        INTEGER NOT NULL,
  op         TEXT NOT NULL,                 -- backup | remove | link | copy | restore | write-generated | mkdir | rmdir
  target     TEXT NOT NULL,                 -- absolute path at time of planning
  source     TEXT,                          -- staging path / baseline blob / generated blob
  expect_hash BLOB,                         -- what must be at target before op (for safe removal)
  result_hash BLOB,                         -- what will be at target after op
  state      TEXT NOT NULL CHECK (state IN ('pending','started','done','undone','skipped','failed')),
  error      TEXT,
  PRIMARY KEY (txn_uid, seq)
) WITHOUT ROWID;
```

The journal is self-sufficient: rollback uses only `ops` rows, the baseline/backup blobs, and the staging files. It doesn't need `modit.db`.

## 4. Scale estimates (large Skyrim user)

| Table | Rows | Notes |
|---|---|---|
| `staging_files` | 1–3 M | ~70 bytes/row plus index, so roughly 300–500 MB worst case. Acceptable. Could later be moved to per-staging compact index files if needed. |
| `deployed_files` | ~0.5–1 M per installation | Rewritten incrementally (diff-based). |
| `profile_mods` | ≤ 5k per profile | |

Deploy-plan computation is a SQL merge over `staging_files` joined to `profile_mods`, ordered by priority, using `ix_staging_files_path`. Benchmark targets go in Milestone 2.

## 5. Migrations

- Embedded numbered SQL files: `Migrations/0001_initial.sql`, `0002_…`.
- At startup: if the DB version is less than the app version, copy `modit.db` to `modit.db.bak-<version>` and then apply the migrations in one transaction. If the DB version is greater than the app version (a downgrade), open read-only and warn.
- Each migration has a test that builds the previous schema with fixture data, migrates it, and verifies it.
- Plugin-owned data never lives in core tables (except opaque `game_state_json`, versioned by the plugin itself).
