-- ModIt deployment journal, schema v1. Opened with synchronous=FULL.
-- Self-sufficient for rollback: needs only these rows plus the content/backup stores.

CREATE TABLE txns (
  uid              TEXT PRIMARY KEY,
  installation_uid TEXT NOT NULL,
  profile_uid      TEXT,
  kind             TEXT NOT NULL CHECK (kind IN ('deploy','purge')),
  state            TEXT NOT NULL CHECK (state IN ('running','committed','rolling-back','rolled-back')),
  strategy         TEXT NOT NULL,
  created_at       INTEGER NOT NULL,
  finished_at      INTEGER,
  app_version      TEXT NOT NULL
);
CREATE INDEX ix_txns_state ON txns(state);

CREATE TABLE ops (
  txn_uid    TEXT NOT NULL REFERENCES txns(uid),
  seq        INTEGER NOT NULL,
  kind       TEXT NOT NULL,     -- mkdir | rmdir | link | copy | remove | quarantine | backup | restore
  target     TEXT NOT NULL,     -- absolute path
  source     TEXT,              -- staging file / baseline blob / quarantine destination
  root_id    TEXT NOT NULL,
  rel_path   TEXT NOT NULL,
  staging_id INTEGER,
  hash       BLOB,              -- xxh128 for link/copy/remove, sha256 for backup/restore
  size       INTEGER,
  state      TEXT NOT NULL CHECK (state IN ('pending','started','done','skipped','undone')),
  error      TEXT,
  PRIMARY KEY (txn_uid, seq)
) WITHOUT ROWID;
