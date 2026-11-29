# Hello Game: a sample third-party plugin

The smallest useful ModIt game plugin. It manages a made-up game ("Hello Game", identified by `HelloGame.exe`). It
puts `.cfg` files from an archive's `config/` folder into `config/`, and everything else into `mods/`. It asks for no
permissions, because it only looks at file names, which ModIt passes in the request.

## Files

| File | What it is |
|---|---|
| `plugin.json` | The manifest: id, publisher, entry point, permissions (none) |
| `HelloGame.cs` | `DescribeAsync` (the game type and its folder layout) and `PlanInstallAsync` (where an archive's files go) |
| `ModIt.Sample.HelloGame.csproj` | References the plugin SDK. Outside this repository you'd reference the SDK package instead |

## Build, pack, sign, install

```powershell
dotnet build samples/ModIt.Sample.HelloGame -c Release
modit plugin keygen --out sample-key.json
modit plugin pack <output folder of the build> --out hello.mitplugin --key sample-key.json
modit plugin verify hello.mitplugin
```

`modit` is the ModIt command line (`src/ModIt.Cli`).

In the app, open **Plugins → Install from file…** and choose `hello.mitplugin`. ModIt shows:
- that it's signed by a publisher it can't verify, because there's no registry entry for your key;
- the permissions it asks for (none).

After you confirm, the plugin is installed **turned off**. Turn it on, and "Hello Game" appears under **My Games → Add game**.

## Things to try

- **Change a file after packing:** add a file inside the zip, and `modit plugin verify` reports it. ModIt refuses to install the package.
- **Change the installed plugin's files:** ModIt reports "Integrity check failed" and won't run it.
- **Pack an update with a different key:** ModIt refuses it ("signed by a different publisher").

The automated version of these checks is `tests/ModIt.Plugins.Tests/PackageRegistryTests.cs`.
