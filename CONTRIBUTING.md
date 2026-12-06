# Working on ModIt

ModIt is a private project shared between its owner and invited collaborators. This page is the quick start. The
README covers what the app does, and the `documentation/` folder covers how it's built.

## Who decides what

- **The owner** decides what ModIt should do: which games, which modding workflows, and what the experience should
  be.
- **Collaborators** make the technical decisions needed to get there.
- **The look and feel** follows [documentation/DESIGN_RULES.md](documentation/DESIGN_RULES.md). It's the design
  authority for every screen. Check UI changes against its checklist before calling them done.

## Set up (Windows 10/11)

1. Install the **.NET 10 SDK** (the version is pinned in `global.json`) and Git.
2. Clone the repository. Avoid OneDrive or other synced folders for build output; the build already puts it in
   `%LOCALAPPDATA%\ModIt-build`.
3. Build and test:

   ```powershell
   dotnet build ModIt.slnx
   dotnet test --solution ModIt.slnx
   ```

4. Run the app:

   ```powershell
   dotnet run --project src/ModIt.Desktop -- --home "$env:TEMP\modit-dev"
   ```

   `--home` keeps your test data apart from your real ModIt data.
5. Make a portable zip to try or share: `scripts/publish.ps1 -Zip` (it also writes the zip's `.sha256` and
   `ModIt-Setup.exe`).
6. To publish a release that ModIt Setup installs: raise `AppVersion` in `src/ModIt.Core/ModItApp.cs`, commit and push,
   then run `scripts/publish.ps1 -Release`. It creates the GitHub release `v<version>` with the zip, its checksum, the
   setup and this version's What's New notes, and refuses to reuse a version. The native setup needs Visual Studio's
   "Desktop development with C++"; without it a larger single-file setup is built.

A few tests are opt-in and talk to real websites. They're skipped unless their variable is set, for example
`MODIT_LIVE_MODRINTH=1` or `MODIT_LIVE_MINECRAFT=1`. The Minecraft one downloads a few hundred MB into a temp folder.
`MODIT_SCREENSHOTS=<folder>` makes the UI tests save a screenshot of every page.

## How the code is organised

- `src/` is the app: core logic, storage, the plugin host, and the desktop UI (`src/ModIt.Desktop`).
- `plugins/` holds game and mod-site support (R.E.P.O., Skyrim, Minecraft, Thunderstore, Modrinth, GitHub).
- `tests/` holds the tests, and `documentation/` the design documents.

Two rules the tests enforce:

- **Game knowledge lives in plugins.** `src/` must not mention specific games or mod sites; the architecture tests
  fail if it does. Add game-specific behaviour through the plugin protocol (see `documentation/PLUGIN_SDK.md`).
- **Plugins are sandboxed.** They can't touch files or the network directly; the host does it on their behalf,
  within their declared permissions (`documentation/SECURITY_MODEL.md`).

## Day to day

Everyone works straight on `main`, using the same routine for every change:

1. **Get the latest** before touching anything: `git pull --rebase origin main`.
2. **Make the change.** Add a test with each feature or fix.
3. **Run the tests**: `dotnet test --solution ModIt.slnx`. Don't push if anything fails.
4. **Commit and push**: `git push origin main`. The other person gets it the next time they pull.

If the pull reports a conflict (you both changed the same lines), stop and sort it out together rather than
overwriting the other person's work. Using Claude Code? `CLAUDE.md` tells it to follow this routine automatically.

Other rules:

- Keep `dotnet test --solution ModIt.slnx` green.
- For UI changes, run the rendering tests with `MODIT_SCREENSHOTS` set and look at the pages you changed.
- **Never commit secrets.** No tokens, keys or passwords. Users' tokens live only in Windows Credential Manager.
- Don't commit other people's copyrighted art or files (for example game logos or mod files). ModIt reads official
  game pictures from the user's own installed game instead.

## Where to look first

| If you're working on… | Start with |
|---|---|
| How a screen should look | `documentation/DESIGN_RULES.md`, `documentation/UI_ARCHITECTURE.md` |
| A game's behaviour | `plugins/games/…`, `documentation/GAME_INTEGRATION_SPEC.md` |
| A mod site | `plugins/sources/…`, `documentation/MOD_SOURCE_INTEGRATION_SPEC.md` |
| Plugins and their protocol | `documentation/PLUGIN_SDK.md` |
| Modlists | `documentation/MODLIST_FORMAT.md` |
| What's next | `documentation/DEVELOPMENT_ROADMAP.md` |
