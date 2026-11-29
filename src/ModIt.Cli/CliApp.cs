using System.Globalization;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Platform;
using ModIt.Platform.Windows;

namespace ModIt.Cli;

/// <summary>
/// The `modit` command line. Milestone 1 surface for driving the core without a UI.
/// </summary>
public static class CliApp
{
    private const string Usage = """
        ModIt 0.8.0-alpha (developer CLI)

        Usage: modit [--home <dir>] <command> [options]

          games                                         List registered games
          game add-test <id> --path <dir> [--name <n>]  Register a folder as a DEVELOPER TEST GAME (one root: the folder).
                                                        Not real game support; game plugins arrive in Milestone 3.
          install <game> <archive> [--name <n>] [--version <v>]
                                                        Import an archive into the store and stage it
          mods <game>                                   List installed mods
          profile create <game> <name> [--strategy hardlink|copy]
          profile list <game>
          profile show <game> <profile>                 Mods in priority order (last wins conflicts)
          profile add <game> <profile> <mod> [--version <v>] [--disabled]
          profile remove <game> <profile> <mod>
          profile enable|disable <game> <profile> <mod>
          profile move <game> <profile> <mod> <position>   0 = lowest priority
          plan <game> <profile>                         Show what deploy would do, and file conflicts
          deploy <game> <profile>                       Make the game folder match the profile
          purge <game>                                  Remove all deployed files and restore originals
          verify <game> [--repair]                      Check deployed files and the staging store
          recover [<game>] [--resume]                   Roll back (default) or finish interrupted operations
          status                                        Summary of games, deployments and interrupted operations
          diagnostics [--out <file.zip>]                Write a diagnostics bundle (redacted) to share when reporting a problem

        Plugin publishing tools (no data directory needed):
          plugin keygen --out <key.json>                Create a signing key (keep the file private; publish only its public key)
          plugin pack <plugin-folder> --out <file.mitplugin> [--key <key.json>]
                                                        Package a built plugin, signed when a key is given
          plugin verify <file.mitplugin>                Check a package's files and signature
          registry sign <index.json> --key <key.json>   Sign a registry index (writes index.json.sig)

        Data directory: --home, else MODIT_HOME, else %LOCALAPPDATA%\ModIt
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            var parsed = ParsedArgs.Parse(args);
            if (parsed.Positional.Count == 0 || parsed.Has("help") || parsed.Positional[0] is "help" or "-h")
            {
                output.WriteLine(Usage);
                return parsed.Positional.Count == 0 && !parsed.Has("help") ? 1 : 0;
            }

            if (parsed.Positional[0] is "plugin" or "registry")
            {
                return PluginTools.Run(parsed, output);
            }

            var home = parsed.Get("home") ?? KnownFolders.DefaultModItHome();
            var app = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), new EnvironmentCrashInjector());
            return Dispatch(app, parsed, output);
        }
        catch (RecoveryRequiredException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            foreach (var t in ex.Interrupted)
            {
                error.WriteLine($"  {t.Uid}  {t.Kind}  started {DateTimeOffset.FromUnixTimeMilliseconds(t.CreatedAt):u}");
            }

            return 3;
        }
        catch (Exception ex) when (ex is ModItException or UsageException or InvalidDataException or DeploymentConflictException
                                       or DeploymentFailedException or ModIt.Archives.UnsafeArchiveException or FileNotFoundException
                                       or InvalidOperationException or ArgumentException)
        {
            error.WriteLine($"error: {ex.Message}");
            return 2;
        }
        catch (Exception ex)
        {
            error.WriteLine($"internal error ({ex.GetType().Name}): {ex.Message}");
            error.WriteLine("Run 'modit status' to check for interrupted operations.");
            return 70;
        }
    }

    private static int Dispatch(ModItApp app, ParsedArgs a, TextWriter o)
    {
        var cmd = a.Positional[0];
        switch (cmd)
        {
            case "diagnostics":
            {
                var path = Path.GetFullPath(a.Get("out") ?? $"modit-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
                var sections = DiagnosticsBundle.Write(app, path);
                o.WriteLine($"Wrote {path} ({sections.Count} section(s): {string.Join(", ", sections)}).");
                o.WriteLine("Personal data (your user folder, account name, e-mail addresses, keys) was removed. Nothing was sent; share the file only if you choose to.");
                return 0;
            }

            case "games":
                foreach (var g in app.Library.ListGames())
                {
                    var inst = app.Library.ListInstallations(g.Id);
                    o.WriteLine($"{g.GameId,-20} {g.DisplayName,-30} {g.PluginId,-16} {string.Join("; ", inst.Select(i => i.RootPath))}");
                }

                return 0;

            case "game" when a.Arg(1) == "add-test":
            {
                var id = a.Arg(2);
                var path = a.Require("path");
                var definition = new GameDefinition
                {
                    Roots = new() { ["game"] = "" },
                    DefaultInstallPlan = InstallPlan.Everything("game"),
                };
                app.RegisterGame(id, a.Get("name") ?? id, "dev.testgame", definition);
                var installation = app.AddInstallation(id, path);
                o.WriteLine($"Registered developer test game '{id}' at {installation.RootPath}");
                return 0;
            }

            case "install":
            {
                var result = app.InstallMod(a.Arg(1), a.Arg(2), a.Get("name"), a.Get("version"));
                o.WriteLine($"{(result.ReusedExistingStaging ? "Already staged" : "Installed")}: {result.Mod.Name} {result.Version.Version} " +
                            $"({result.Staging.FileCount} files, {result.Staging.TotalSize:N0} bytes)");
                if (result.UnmappedFiles.Count > 0)
                {
                    o.WriteLine($"  {result.UnmappedFiles.Count} file(s) were not selected by the install plan.");
                }

                return 0;
            }

            case "mods":
            {
                var game = app.ResolveGame(a.Arg(1));
                foreach (var m in app.Library.ListMods(game.Id))
                {
                    var versions = app.Library.ListModVersions(m.Id).Select(v => v.Version);
                    o.WriteLine($"{m.Name,-40} versions: {string.Join(", ", versions)}");
                }

                return 0;
            }

            case "profile":
                return Profile(app, a, o);

            case "plan":
            {
                var preview = app.PreviewDeploy(a.Arg(1), a.Arg(2));
                var byKind = preview.Plan.Ops.GroupBy(op => op.Kind).Select(g => $"{g.Key}: {g.Count()}");
                o.WriteLine($"Unchanged: {preview.Plan.UnchangedFiles}; operations: {preview.Plan.Ops.Count} ({string.Join(", ", byKind)})");
                foreach (var op in preview.Plan.Ops.Take(a.Has("all") ? int.MaxValue : 50))
                {
                    o.WriteLine($"  {op.Kind,-10} {op.RootId}/{op.RelPath}");
                }

                if (!a.Has("all") && preview.Plan.Ops.Count > 50)
                {
                    o.WriteLine($"  … {preview.Plan.Ops.Count - 50} more (use --all)");
                }

                if (preview.Conflicts.Count > 0)
                {
                    var names = app.Library.ListProfileMods(app.ResolveProfile(a.Arg(1), a.Arg(2)).Id).ToDictionary(m => m.StagingUid, m => m.ModName);
                    string Name(string uid) => names.TryGetValue(uid, out var n) ? n : uid;
                    o.WriteLine($"File conflicts: {preview.Conflicts.Count} (winner listed first)");
                    foreach (var c in preview.Conflicts.Take(20))
                    {
                        o.WriteLine($"  {c.RootId}/{c.RelPath}: {Name(c.WinnerStagingUid)} over {string.Join(", ", c.LoserStagingUids.Select(Name))}");
                    }
                }

                return 0;
            }

            case "deploy":
                PrintReport(o, app.Deploy(a.Arg(1), a.Arg(2), ConsoleProgress()));
                return 0;

            case "purge":
                PrintReport(o, app.Purge(a.Arg(1), ConsoleProgress()));
                return 0;

            case "verify":
            {
                var r = app.Verify(a.Arg(1), a.Has("repair"), ConsoleProgress());
                o.WriteLine(r.Healthy ? "Healthy." : "Problems found:");
                foreach (var t in r.InterruptedTransactions)
                {
                    o.WriteLine($"  interrupted operation {t.Uid} ({t.Kind}) — run 'modit recover'");
                }

                foreach (var m in r.MissingDeployedFiles)
                {
                    o.WriteLine($"  missing:  {m}");
                }

                foreach (var m in r.ModifiedDeployedFiles)
                {
                    o.WriteLine($"  modified: {m}");
                }

                foreach (var s in r.CorruptStagings)
                {
                    o.WriteLine($"  staging:  {s}");
                }

                foreach (var action in r.RepairActions)
                {
                    o.WriteLine($"  repaired: {action}");
                }

                return r.Healthy || r.RepairActions.Count > 0 ? 0 : 4;
            }

            case "recover":
            {
                var gameId = a.Positional.Count > 1 ? a.Arg(1) : null;
                var outcomes = app.Recover(gameId, a.Has("resume") ? RecoveryMode.Resume : RecoveryMode.Rollback, ConsoleProgress());
                o.WriteLine(outcomes.Count == 0 ? "Nothing to recover." : string.Join(Environment.NewLine, outcomes.Select(x => $"{x.TxnUid}: {x.Action}")));
                return 0;
            }

            case "status":
            {
                o.WriteLine($"Data directory: {app.Paths.Home}");
                foreach (var g in app.Library.ListGames())
                {
                    foreach (var inst in app.Library.ListInstallations(g.Id))
                    {
                        var d = app.Library.FindDeployment(inst.Id);
                        var profile = d?.ProfileId is long pid ? app.Library.GetProfile(pid).Name : "(none)";
                        var files = app.Library.GetDeployedFiles(inst.Id).Count;
                        var originals = app.Library.GetBaselines(inst.Id).Count;
                        o.WriteLine($"{g.GameId}: {inst.RootPath}");
                        o.WriteLine($"  deployed profile: {profile}; {files} deployed file(s); {originals} original(s) backed up");
                    }
                }

                var interrupted = app.FindInterrupted();
                o.WriteLine(interrupted.Count == 0 ? "No interrupted operations." : $"{interrupted.Count} interrupted operation(s): run 'modit recover'.");
                return 0;
            }

            default:
                throw new UsageException($"Unknown command '{cmd}'. Run 'modit help'.");
        }
    }

    private static int Profile(ModItApp app, ParsedArgs a, TextWriter o)
    {
        var sub = a.Arg(1);
        var game = a.Arg(2);
        switch (sub)
        {
            case "create":
                var p = app.CreateProfile(game, a.Arg(3), a.Get("strategy") ?? Strategies.Hardlink);
                o.WriteLine($"Created profile '{p.Name}' ({p.Strategy}).");
                return 0;
            case "list":
                var installation = app.ResolveInstallation(game);
                var deployedProfile = app.Library.FindDeployment(installation.Id)?.ProfileId;
                foreach (var profile in app.Library.ListProfiles(installation.Id))
                {
                    o.WriteLine($"{(profile.Id == deployedProfile ? "*" : " ")} {profile.Name,-24} {profile.Strategy,-9} {app.Library.ListProfileMods(profile.Id).Count} mod(s)");
                }

                return 0;
            case "show":
                foreach (var m in app.Library.ListProfileMods(app.ResolveProfile(game, a.Arg(3)).Id))
                {
                    o.WriteLine($"{m.Priority,4}  [{(m.Enabled ? "x" : " ")}] {m.ModName} {m.Version}");
                }

                return 0;
            case "add":
                app.AddModToProfile(game, a.Arg(3), a.Arg(4), a.Get("version"), enabled: !a.Has("disabled"));
                o.WriteLine("Added.");
                return 0;
            case "remove":
                app.RemoveModFromProfile(game, a.Arg(3), a.Arg(4));
                o.WriteLine("Removed from profile (still installed).");
                return 0;
            case "enable":
            case "disable":
                app.SetModEnabled(game, a.Arg(3), a.Arg(4), sub == "enable");
                o.WriteLine(sub == "enable" ? "Enabled." : "Disabled.");
                return 0;
            case "move":
                app.MoveMod(game, a.Arg(3), a.Arg(4), int.Parse(a.Arg(5), CultureInfo.InvariantCulture));
                o.WriteLine("Moved.");
                return 0;
            default:
                throw new UsageException($"Unknown profile command '{sub}'.");
        }
    }

    private static void PrintReport(TextWriter o, DeploymentReport r)
    {
        o.WriteLine(r.NoChanges ? $"Already up to date ({r.Unchanged} file(s) unchanged)." :
            $"Done. linked {r.Linked}, copied {r.Copied}, removed {r.Removed}, originals backed up {r.BackedUp}, " +
            $"originals restored {r.Restored}, folders +{r.DirsCreated}/-{r.DirsRemoved}, unchanged {r.Unchanged}.");
        if (r.HardlinkFallbacks.Count > 0)
        {
            o.WriteLine($"  {r.HardlinkFallbacks.Count} file(s) were copied because hard links were not possible, e.g. {r.HardlinkFallbacks[0]}");
        }

        foreach (var q in r.Quarantined)
        {
            o.WriteLine($"  kept modified/unknown file: {q}");
        }

        foreach (var d in r.DirsKeptNotEmpty)
        {
            o.WriteLine($"  kept folder (contains files not managed by ModIt): {d}");
        }
    }

    private static Progress<JobProgress>? ConsoleProgress() =>
        Console.IsErrorRedirected ? null : new Progress<JobProgress>(p => Console.Error.Write($"\r{p.Stage}: {p.Current}/{p.Total}   "));
}

public sealed class UsageException(string message) : Exception(message);

public sealed class ParsedArgs
{
    public List<string> Positional { get; } = [];

    public Dictionary<string, string?> Options { get; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "repair", "resume", "disabled", "all", "help" };

    public static ParsedArgs Parse(string[] args)
    {
        var result = new ParsedArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var name = arg[2..];
                if (Flags.Contains(name))
                {
                    result.Options[name] = null;
                }
                else
                {
                    if (i + 1 >= args.Length)
                    {
                        throw new UsageException($"Option --{name} needs a value.");
                    }

                    result.Options[name] = args[++i];
                }
            }
            else
            {
                result.Positional.Add(arg);
            }
        }

        return result;
    }

    public bool Has(string name) => Options.ContainsKey(name);

    public string? Get(string name) => Options.TryGetValue(name, out var v) ? v : null;

    public string Require(string name) => Get(name) ?? throw new UsageException($"Missing required option --{name}.");

    public string Arg(int index) =>
        index < Positional.Count ? Positional[index] : throw new UsageException("Missing argument. Run 'modit help' for usage.");
}
