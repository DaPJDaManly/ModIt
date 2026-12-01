# ModIt — Release notes standard

Release notes live in `documentation/WHATS_NEW.md`. ModIt shows them once, in the **What's New** window, the first time
it starts after an update. Every push that changes what people see or can do adds an entry. This standard is permanent,
like `DESIGN_RULES.md`.

## Format

```markdown
## 2026-12-01 · Skyrim integration
Version: 0.8.0-alpha
Summary: Skyrim gains modlist import from other mod managers and a Tools page for common modding utilities.

### New Features
- Modlist Import [Skyrim]: Creates a modlist from a Mod Organizer 2 instance or Vortex staging folder, keeping mod order and enabled state.

### Fixes
- Store Artwork [R.E.P.O., Skyrim]: Game titles no longer appear twice on library tiles.
```

- **`## date · title`** starts an update. The date is `YYYY-MM-DD`. The whole line identifies the update (ModIt
  remembers the last one shown), so **never edit a heading after it is pushed**. Newest update first.
- **`Version:`** the ModIt version it shipped in (`ModItApp.AppVersion`).
- **`Summary:`** one sentence: what the update is about, as a whole.
- **`Link:`** (optional) an https page with the complete notes.
- **`### Category`**, then entries. Use only these categories, and only when they have entries:
  `New Features`, `Improvements`, `Game Integrations`, `Performance`, `Fixes`.
- **Entry:** `- Title [Game, Game]: Description`. The games are optional; name them only when the change is specific
  to them.

New Features and Game Integrations are shown prominently; Improvements, Performance and Fixes compactly.

## Writing

Release notes describe **what changed**, not how it was built, and not what the reader should do with their day.

- **Title:** the feature's name, in Title Case, two to four words (`Modlist Import`, `Import Validation`).
- **Description:** one sentence, at most about 20 words. Say the practical effect; don't repeat the title.
- Present tense, active, impersonal: "Detects missing masters…", "Adds…", "Opens…". No "you can now", no "we".
- No greetings, enthusiasm, exclamation marks, apologies or jokes.
- No implementation detail (file formats, class names, protocols) unless people need it to use the feature.
- Consistent terms: modlist, mod, game, plugin, tool, Get mods, Supported Games — as the app names them.
- One change per entry. Several small related changes can share one entry.
- Fixes say what now works: "Game titles no longer appear twice on library tiles", not "Fixed a bug where…".

**Example**

| Instead of | Write |
|---|---|
| After importing, ModIt checks the modlist for missing masters, plugin limits and file conflicts. | **Import Validation** [Skyrim]: Detects missing masters, plugin limit violations and file conflicts after an import. |
| Skyrim: import from Mod Organizer 2 or Vortex, and tools | Update title: `Skyrim integration`; one entry per change below it. |
