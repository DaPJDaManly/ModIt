# Security policy

## Reporting a vulnerability

Please **don't open a public issue** for a security problem. Report it privately through GitHub instead:
open the repository's **Security** tab and choose **Report a vulnerability**. Only the maintainers can see the report.

Useful details:
- what an attacker could do, and what they need first (a malicious plugin, archive, modlist or website, or local
  access);
- the steps or a small sample that shows it (no real malware, please);
- the ModIt version (shown under Settings) and the Windows version.

We'll reply as soon as we can, keep you updated while it's fixed, and credit you in the release notes if you'd like.

## Supported versions

ModIt is in alpha. Only the latest version gets security fixes.

## What counts

In scope, for example:
- a plugin escaping its sandbox, reaching files, folders or websites it wasn't granted, or getting a saved token;
- a mod archive, modlist (`.mwlist`), imported profile or website response that writes outside the folders it should,
  runs code, or crashes ModIt in a way that damages a game folder;
- tokens or personal data leaking into logs, diagnostics bundles, shared modlists or network requests.

Not in scope:
- **Mods themselves:** mods are code, and ModIt doesn't claim to make an unsafe mod safe. Only install mods you trust.
- **Malware already running on the same Windows account.**
- **Tools ModIt downloads at your request** (such as LOOT or OpenMW): ModIt runs them as normal programs, after asking
  you. Report problems in those programs to their own projects.

## How ModIt protects you

- **Plugins:** they run in a Windows sandbox (AppContainer and a job object) and ask the host for every file, folder
  and website they use. They only get what their manifest declares and you allowed. They never see saved tokens.
- **Network:** HTTPS only, and only to the sites a plugin declares. ModIt sends no telemetry, analytics or crash
  reports; nothing leaves your PC unless you use a feature that needs a website.
- **Tokens:** they're kept in Windows Credential Manager.
- **Game folders:** files are deployed with a journal and a backup of the originals, so **Restore game folder** can
  always undo them.

The design is described in [documentation/SECURITY_MODEL.md](documentation/SECURITY_MODEL.md).
