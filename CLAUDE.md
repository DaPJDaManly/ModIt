# ModIt: instructions for Claude Code

ModIt is a private Windows mod manager shared between its owner and a collaborator. Both use Claude Code on their own
computers and work straight on `main`. Read `CONTRIBUTING.md` for the project overview, and
`documentation/DESIGN_RULES.md` before any UI work.

## Sync routine (do this automatically for every change request)

Whenever you're asked to change the project, do the whole routine without asking for permission at each step:

1. **Get the latest first**, before touching any file: `git pull --rebase origin main`.
2. **Make the change**, with a test for each feature or fix. If it changes what people see or can do, add a short
   entry at the top of `documentation/WHATS_NEW.md`, written to `documentation/RELEASE_NOTES.md` (ModIt shows it once
   after the update; never edit a heading that's already pushed).
3. **Run the tests**: `dotnet test --solution ModIt.slnx`.
4. **If they pass, commit and push** to `main`: `git push origin main`.

Stop and ask the person instead of pushing when:

- any test fails;
- the pull or rebase reports a conflict (the other person changed the same lines);
- the working tree already had uncommitted changes you didn't make;
- the push is rejected because someone pushed in the meantime (pull again, rerun the tests, then push).

Questions or investigations that change no files need no commit.

## Rules the project relies on

- `src/` must not name specific games or mod sites; that knowledge goes in `plugins/`. The architecture tests enforce
  this.
- Plugins are sandboxed. Never weaken the sandbox or permission checks to make something work.
- Never commit secrets (tokens, keys, passwords) or other people's copyrighted files (game art, mod files).
- Build output goes to `%LOCALAPPDATA%\ModIt-build`, not the repository.
- For UI changes, run the rendering tests with `MODIT_SCREENSHOTS=<folder>` and check the pages against
  `documentation/DESIGN_RULES.md`.
