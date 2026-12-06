-- Choices made in a mod's installer (e.g. a FOMOD wizard) for one staged install, so modlists can replay them.

CREATE TABLE staging_choices (
  staging_id    INTEGER PRIMARY KEY REFERENCES stagings(id) ON DELETE CASCADE,
  installer     TEXT NOT NULL,          -- "fomod"
  choices_json  TEXT NOT NULL
);
