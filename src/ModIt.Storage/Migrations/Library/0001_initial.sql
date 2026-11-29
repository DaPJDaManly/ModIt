-- ModIt library database, schema v1 (Milestone 1 subset of DATABASE_SCHEMA.md).
-- Conventions: INTEGER unix-ms timestamps (UTC); hashes as BLOB; relative paths with '/' separators;
-- path_key = case-folded rel_path used for identity on case-insensitive volumes.

CREATE TABLE settings (
  key   TEXT PRIMARY KEY,
  value TEXT NOT NULL
);

CREATE TABLE stores (
  id         INTEGER PRIMARY KEY,
  root_path  TEXT NOT NULL UNIQUE,
  volume_id  TEXT NOT NULL,
  created_at INTEGER NOT NULL
);

CREATE TABLE games (
  id              INTEGER PRIMARY KEY,
  game_id         TEXT NOT NULL UNIQUE,
  plugin_id       TEXT NOT NULL,
  display_name    TEXT NOT NULL,
  definition_json TEXT NOT NULL,          -- roots + default install plan (supplied by the owning integration)
  added_at        INTEGER NOT NULL
);

CREATE TABLE game_installations (
  id           INTEGER PRIMARY KEY,
  uid          TEXT NOT NULL UNIQUE,
  game_id      INTEGER NOT NULL REFERENCES games(id),
  root_path    TEXT NOT NULL,
  roots_json   TEXT NOT NULL,             -- {"rootId": "absolute path", ...}
  store        TEXT,
  store_ref    TEXT,
  game_version TEXT,
  detected_at  INTEGER NOT NULL,
  UNIQUE (game_id, root_path)
);

CREATE TABLE archives (
  id          INTEGER PRIMARY KEY,
  sha256      BLOB NOT NULL UNIQUE,
  size        INTEGER NOT NULL,
  file_name   TEXT NOT NULL,
  store_id    INTEGER NOT NULL REFERENCES stores(id),
  added_at    INTEGER NOT NULL,
  quarantined INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE archive_provenance (
  id          INTEGER PRIMARY KEY,
  archive_id  INTEGER NOT NULL REFERENCES archives(id) ON DELETE CASCADE,
  source      TEXT NOT NULL,
  source_ref  TEXT NOT NULL,
  method      TEXT NOT NULL,
  obtained_at INTEGER NOT NULL
);

CREATE TABLE mods (
  id         INTEGER PRIMARY KEY,
  uid        TEXT NOT NULL UNIQUE,
  game_id    INTEGER NOT NULL REFERENCES games(id),
  name       TEXT NOT NULL,
  author     TEXT,
  created_at INTEGER NOT NULL,
  UNIQUE (game_id, name)
);

CREATE TABLE mod_versions (
  id          INTEGER PRIMARY KEY,
  mod_id      INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
  version     TEXT NOT NULL,
  metadata    TEXT,
  created_at  INTEGER NOT NULL,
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
  uid            TEXT NOT NULL UNIQUE,
  mod_version_id INTEGER NOT NULL REFERENCES mod_versions(id),
  archive_id     INTEGER NOT NULL REFERENCES archives(id),
  store_id       INTEGER NOT NULL REFERENCES stores(id),
  plan_hash      BLOB NOT NULL,
  plan_json      TEXT NOT NULL,
  file_count     INTEGER NOT NULL,
  total_size     INTEGER NOT NULL,
  state          TEXT NOT NULL DEFAULT 'ready' CHECK (state IN ('ready','corrupt')),
  created_at     INTEGER NOT NULL,
  UNIQUE (mod_version_id, plan_hash, store_id)
);

CREATE TABLE staging_files (
  staging_id INTEGER NOT NULL REFERENCES stagings(id) ON DELETE CASCADE,
  root_id    TEXT NOT NULL,
  path_key   TEXT NOT NULL,
  rel_path   TEXT NOT NULL,
  size       INTEGER NOT NULL,
  xxh128     BLOB NOT NULL,
  PRIMARY KEY (staging_id, root_id, path_key)
) WITHOUT ROWID;
CREATE INDEX ix_staging_files_path ON staging_files(root_id, path_key);

CREATE TABLE profiles (
  id              INTEGER PRIMARY KEY,
  uid             TEXT NOT NULL UNIQUE,
  installation_id INTEGER NOT NULL REFERENCES game_installations(id),
  name            TEXT NOT NULL,
  strategy        TEXT NOT NULL CHECK (strategy IN ('hardlink','copy')),
  created_at      INTEGER NOT NULL,
  last_deployed_at INTEGER,
  UNIQUE (installation_id, name)
);

CREATE TABLE profile_mods (
  profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
  mod_id     INTEGER NOT NULL REFERENCES mods(id),
  staging_id INTEGER NOT NULL REFERENCES stagings(id),
  enabled    INTEGER NOT NULL DEFAULT 1,
  priority   INTEGER NOT NULL,
  added_at   INTEGER NOT NULL,
  PRIMARY KEY (profile_id, mod_id)
);
CREATE UNIQUE INDEX ux_profile_priority ON profile_mods(profile_id, priority);

CREATE TABLE deployments (
  id              INTEGER PRIMARY KEY,
  installation_id INTEGER NOT NULL UNIQUE REFERENCES game_installations(id),
  profile_id      INTEGER REFERENCES profiles(id),
  strategy        TEXT NOT NULL,
  journal_txn_uid TEXT NOT NULL,
  deployed_at     INTEGER NOT NULL
);

CREATE TABLE deployed_files (
  deployment_id INTEGER NOT NULL REFERENCES deployments(id) ON DELETE CASCADE,
  root_id       TEXT NOT NULL,
  path_key      TEXT NOT NULL,
  rel_path      TEXT NOT NULL,
  method        TEXT NOT NULL CHECK (method IN ('hardlink','copy')),
  staging_id    INTEGER NOT NULL,
  xxh128        BLOB NOT NULL,
  size          INTEGER NOT NULL,
  PRIMARY KEY (deployment_id, root_id, path_key)
) WITHOUT ROWID;

-- Directories created by ModIt (only these are ever removed by ModIt).
CREATE TABLE deployed_dirs (
  deployment_id INTEGER NOT NULL REFERENCES deployments(id) ON DELETE CASCADE,
  root_id       TEXT NOT NULL,
  path_key      TEXT NOT NULL,
  rel_path      TEXT NOT NULL,
  PRIMARY KEY (deployment_id, root_id, path_key)
) WITHOUT ROWID;

-- Original files currently displaced into the backup store (content in backups/<inst>/baseline/<sha256>).
CREATE TABLE baseline_files (
  installation_id INTEGER NOT NULL REFERENCES game_installations(id),
  root_id     TEXT NOT NULL,
  path_key    TEXT NOT NULL,
  rel_path    TEXT NOT NULL,
  sha256      BLOB NOT NULL,
  size        INTEGER NOT NULL,
  captured_at INTEGER NOT NULL,
  PRIMARY KEY (installation_id, root_id, path_key)
) WITHOUT ROWID;
