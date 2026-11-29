-- Modlists (MODLIST_FORMAT.md §12, DATABASE_SCHEMA.md §2.9): every exported or imported revision is kept.

CREATE TABLE modlists (
  id          INTEGER PRIMARY KEY,
  list_uid    TEXT NOT NULL UNIQUE,   -- the .mwlist "id"
  name        TEXT NOT NULL,
  game_key    TEXT NOT NULL,
  origin      TEXT NOT NULL CHECK (origin IN ('authored','imported')),
  created_at  INTEGER NOT NULL
);

CREATE TABLE modlist_revisions (
  modlist_id  INTEGER NOT NULL REFERENCES modlists(id) ON DELETE CASCADE,
  revision    INTEGER NOT NULL,
  doc_hash    TEXT NOT NULL,          -- "sha256:<hex>" of the canonical document
  prev_hash   TEXT,
  document    TEXT NOT NULL,
  added_at    INTEGER NOT NULL,
  PRIMARY KEY (modlist_id, revision)
);

ALTER TABLE profiles ADD COLUMN linked_modlist_uid TEXT;
ALTER TABLE profiles ADD COLUMN linked_modlist_revision INTEGER;
