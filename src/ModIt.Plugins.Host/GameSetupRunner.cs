using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

/// <summary>
/// Carries out a game plugin's setup plan (game/setup) for an installation ModIt manages. The plugin only describes;
/// the host checks everything first and then does the work:
/// <list type="bullet">
/// <item>every path stays inside the two folders ModIt owns for the setup ("install" and "instance");</item>
/// <item>every download comes from a host in the plugin's net.http scope and is verified by a published hash or a
/// trusted Authenticode signer before it is used;</item>
/// <item>a program is run only if this same plan downloaded and verified it (e.g. a Java runtime from its vendor's
/// hash-listed manifest), and only with the game.setup permission;</item>
/// <item>the launch program must also be one the plan verified.</item>
/// </list>
/// Programs run by setup steps run without a sandbox (installers need the network and the install folder); that is
/// what the game.setup permission tells the user.
/// </summary>
public sealed class GameSetupRunner
{
    public const int MaxSteps = 20_000;
    private const long MaxTextBytes = 8 * 1024 * 1024;

    private readonly PluginManager _manager;
    private readonly string _pluginId;
    private readonly string _install;
    private readonly string _instance;
    private readonly IProgress<JobProgress>? _progress;
    private readonly HashSet<string> _verified = new(StringComparer.OrdinalIgnoreCase);

    public GameSetupRunner(PluginManager manager, string pluginId, string installRoot, string instanceRoot, IProgress<JobProgress>? progress)
    {
        _manager = manager;
        _pluginId = pluginId;
        _install = Path.GetFullPath(installRoot).TrimEnd(Path.DirectorySeparatorChar);
        _instance = Path.GetFullPath(instanceRoot).TrimEnd(Path.DirectorySeparatorChar);
        _progress = progress;
    }

    public GameSetupOutcome Run(GameSetupResult plan, CancellationToken cancellationToken)
    {
        var granted = _manager.Get(_pluginId)?.Permissions.Where(p => p.Granted).Select(p => p.Name).ToHashSet() ?? [];
        if (!granted.Contains(Permissions.GameSetup))
        {
            throw new ModItException("The game's plugin isn't allowed to set up games (the \"set up its games\" permission is off in Plugins).");
        }

        if (plan.Steps.Count > MaxSteps)
        {
            throw new ModItException("The game's plugin asked for an unreasonably large setup; nothing was done.");
        }

        var scope = _manager.NetScope(_pluginId);
        foreach (var step in plan.Steps)
        {
            Validate(step, scope, allowRun: true);
        }

        if (plan.Launch is { } launch)
        {
            Resolve(launch.Program);
            foreach (var a in launch.Args)
            {
                Arg(a);
            }

            foreach (var b in launch.Before)
            {
                if (b.Kind != "setJson")
                {
                    throw Invalid("only setJson steps may run before launching");
                }

                Validate(b, scope, allowRun: false);
            }

            foreach (var r in launch.OnRemove)
            {
                if (r.Kind != "setJson" || r.Target is null || r.Pointer is not { Count: > 0 and <= 16 })
                {
                    throw Invalid("only setJson key paths may be removed when an installation is removed");
                }

                Resolve(r.Target);
            }
        }

        // Everything checked: do the work, in order. Consecutive downloads run a few at a time.
        var done = 0;
        for (var i = 0; i < plan.Steps.Count;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (plan.Steps[i].Kind == "download")
            {
                var batch = plan.Steps.Skip(i).TakeWhile(s => s.Kind == "download").ToList();
                DownloadAll(batch, scope, cancellationToken);
                i += batch.Count;
                done += batch.Count;
                continue;
            }

            var step = plan.Steps[i];
            _progress?.Report(new JobProgress("setup", done, plan.Steps.Count, step.Label));
            switch (step.Kind)
            {
                case "writeText":
                    WriteText(step);
                    break;
                case "setJson":
                    SetJson(step, keepNow: false);
                    break;
                case "run":
                    RunProgram(step, cancellationToken);
                    break;
            }

            i++;
            done++;
        }

        LaunchCommand? command = null;
        if (plan.Launch is { } l)
        {
            var program = Resolve(l.Program);
            if (!_verified.Contains(program))
            {
                throw new ModItException("The game's plugin named a start program this setup didn't download and verify; it won't be used.");
            }

            command = new LaunchCommand
            {
                Program = program,
                Args = l.Args.Select(Arg).ToList(),
                WorkingDirectory = _install,
                Before = l.Before.Select(b => new JsonEdit(Resolve(b.Target!), b.Pointer!.ToList(),
                    (JsonFileEdit.Replace(b.Value, s => Placeholders(s, keepNow: true))?.ToJsonString() ?? "null"))).ToList(),
                OnRemove = l.OnRemove.Select(r => new JsonEdit(Resolve(r.Target!), r.Pointer!.ToList(), "null")).ToList(),
            };
        }

        _manager.Audit.Record(_pluginId, "setup", "allowed", $"{plan.Steps.Count} step(s) in {Path.GetFileName(_instance)}");
        return new GameSetupOutcome(command, plan.Notes.Take(50).Select(n => n.Length > 300 ? n[..300] : n).ToList())
        {
            Settings = plan.Settings.Where(s => s.Key.Length is > 0 and <= 60 && s.Value.Length <= 100).Take(20).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal),
        };
    }

    // ------------------------------------------------------------------ validation

    private void Validate(SetupStepDto step, IReadOnlyList<string> scope, bool allowRun)
    {
        switch (step.Kind)
        {
            case "download":
                Resolve(step.Target ?? throw Invalid("a download needs a target"));
                if (!Uri.TryCreate(step.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !ManifestValidator.HostInScope(uri, scope))
                {
                    throw new ModItException($"The game's plugin asked to download from a site it isn't allowed to use ({Clip(step.Url)}); nothing was done.");
                }

                var hasHash = step.Sha1 is not null || step.Sha256 is not null || step.Sha512 is not null;
                if ((step.Sha1 is not null && !Hex(step.Sha1, 40)) || (step.Sha256 is not null && !Hex(step.Sha256, 64)) || (step.Sha512 is not null && !Hex(step.Sha512, 128)))
                {
                    throw Invalid("a download hash is malformed");
                }

                if (!hasHash && step.Signers is not { Count: > 0 and <= 5 })
                {
                    throw Invalid("every download needs a published hash or the expected signer");
                }

                if (step.Size is < 0)
                {
                    throw Invalid("a download size is negative");
                }

                break;
            case "writeText":
                Resolve(step.Target ?? throw Invalid("writeText needs a target"));
                if (step.Text is null || Encoding.UTF8.GetByteCount(step.Text) > MaxTextBytes)
                {
                    throw Invalid("writeText needs text of at most 8 MiB");
                }

                break;
            case "setJson":
                Resolve(step.Target ?? throw Invalid("setJson needs a target"));
                if (step.Pointer is not { Count: > 0 and <= 16 } || step.Pointer.Any(k => k.Length is 0 or > 200))
                {
                    throw Invalid("setJson needs a key path");
                }

                break;
            case "run" when allowRun:
                Resolve(step.Program ?? throw Invalid("run needs a program"));
                foreach (var a in step.Args ?? [])
                {
                    Arg(a);
                }

                if (step.Unless is not null)
                {
                    Resolve(step.Unless);
                }

                break;
            default:
                throw Invalid($"unknown step '{Clip(step.Kind)}'");
        }
    }

    /// <summary>An absolute path inside the install or instance folder, or an error.</summary>
    private string Resolve(PathRefDto p)
    {
        var root = p.Root switch
        {
            "install" => _install,
            "instance" => _instance,
            _ => throw Invalid($"unknown folder '{Clip(p.Root)}'"),
        };
        var rel = p.Path.Replace('\\', '/');
        if (rel.Length is 0 or > 400 || rel.StartsWith('/') || rel.Contains(':') || rel.Split('/').Any(s => s is "" or "." or ".."))
        {
            throw Invalid($"path '{Clip(p.Path)}' isn't a plain relative path");
        }

        var full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? full
            : throw Invalid($"path '{Clip(p.Path)}' leaves its folder");
    }

    private string Arg(SetupArgDto a) => a switch
    {
        { Path: { } p, Text: null } => Resolve(p),
        { Text: { Length: <= 2000 } t, Path: null } => Placeholders(t, keepNow: false),
        _ => throw Invalid("an argument must be text (at most 2000 characters) or a path"),
    };

    private string Placeholders(string s, bool keepNow)
    {
        var r = s.Replace("${install}", _install, StringComparison.Ordinal).Replace("${instance}", _instance, StringComparison.Ordinal);
        return keepNow ? r : r.Replace("${now}", DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static ModItException Invalid(string what) => new($"The game's plugin sent an invalid setup ({what}); nothing was done.");

    private static bool Hex(string s, int length) => s.Length == length && s.All(char.IsAsciiHexDigit);

    private static string Clip(string? s) => s is null ? "" : s.Length <= 80 ? s : s[..80] + "…";

    // ------------------------------------------------------------------ steps

    private void DownloadAll(List<SetupStepDto> batch, IReadOnlyList<string> scope, CancellationToken cancellationToken)
    {
        var label = batch.Select(s => s.Label).FirstOrDefault(l => l is not null) ?? "Downloading";
        _progress?.Report(new JobProgress("setup", 0, batch.Count, $"Checking {label.ToLowerInvariant()}…"));
        var needed = batch.Where(s => !Verified(Resolve(s.Target!), s)).ToList();
        foreach (var s in batch.Except(needed))
        {
            lock (_verified)
            {
                _verified.Add(Resolve(s.Target!));
            }
        }

        if (needed.Count == 0)
        {
            return;
        }

        var totalBytes = needed.Sum(s => s.Size ?? 0);
        long doneBytes = 0;
        var files = 0;
        var maxBytes = _manager.Options.MaxDownloadBytes;
        Parallel.ForEachAsync(needed, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken }, async (step, ct) =>
        {
            var target = Resolve(step.Target!);
            var limit = step.Size is long size ? Math.Min(maxBytes, size + size / 10 + 1024 * 1024) : maxBytes;
            long last = 0;
            var progress = new SyncProgress<(long Done, long? Total)>(p =>
            {
                var delta = p.Done - Interlocked.Exchange(ref last, p.Done);
                var now = Interlocked.Add(ref doneBytes, delta);
                _progress?.Report(new JobProgress("download", now, totalBytes, $"{step.Label ?? label} ({Volatile.Read(ref files)} of {needed.Count} files)"));
            });
            var temp = target + ".modit-new";
            try
            {
                await _manager.Http.DownloadAsync(step.Url!, scope, temp, limit, progress, ct).ConfigureAwait(false);
                if (!Verified(temp, step))
                {
                    throw new ModItException($"{Path.GetFileName(target)} from {new Uri(step.Url!).Host} didn't match its published hash or signature, so it was discarded.");
                }

                File.Move(temp, target, overwrite: true);
            }
            catch (HttpRequestException ex)
            {
                throw new ModItException($"Couldn't download {Path.GetFileName(target)}: {ex.Message}");
            }
            catch (NetworkDeniedException ex)
            {
                throw new ModItException($"Couldn't download {Path.GetFileName(target)}: {ex.Message}");
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }

            lock (_verified)
            {
                _verified.Add(target);
            }

            Interlocked.Increment(ref files);
        }).GetAwaiter().GetResult();
        _manager.Audit.Record(_pluginId, "setup.download", "allowed", $"{needed.Count} file(s), {doneBytes:N0} bytes ({label})");
    }

    /// <summary>The file exists and matches the step's strongest published hash, or is signed by an expected signer.</summary>
    private bool Verified(string file, SetupStepDto step)
    {
        if (!File.Exists(file))
        {
            return false;
        }

        if (step.Sha512 is not null || step.Sha256 is not null || step.Sha1 is not null)
        {
            using var stream = File.OpenRead(file);
            var (expected, actual) = step.Sha512 is { } h512 ? (h512, SHA512.HashData(stream))
                : step.Sha256 is { } h256 ? (h256, SHA256.HashData(stream))
                : (step.Sha1!, SHA1.HashData(stream));
            return string.Equals(Convert.ToHexStringLower(actual), expected, StringComparison.OrdinalIgnoreCase);
        }

        var signer = _manager.Options.FileSigner?.Invoke(file);
        return signer is not null && step.Signers!.Contains(signer, StringComparer.Ordinal);
    }

    private void WriteText(SetupStepDto step)
    {
        var target = Resolve(step.Target!);
        lock (_verified)
        {
            _verified.Remove(target); // a written file is never a verified program
        }

        if (File.Exists(target) && File.ReadAllText(target) == step.Text)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, step.Text);
    }

    private void SetJson(SetupStepDto step, bool keepNow)
    {
        var target = Resolve(step.Target!);
        lock (_verified)
        {
            _verified.Remove(target);
        }

        JsonFileEdit.Set(target, step.Pointer!, JsonFileEdit.Replace(step.Value, s => Placeholders(s, keepNow)));
    }

    private void RunProgram(SetupStepDto step, CancellationToken cancellationToken)
    {
        if (step.Unless is not null && File.Exists(Resolve(step.Unless)))
        {
            return;
        }

        var program = Resolve(step.Program!);
        if (!_verified.Contains(program))
        {
            throw new ModItException($"The game's plugin asked to run {Path.GetFileName(program)}, which this setup didn't download and verify; it wasn't run.");
        }

        var args = (step.Args ?? []).Select(Arg).ToList();
        var info = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _install,
        };
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        _manager.Audit.Record(_pluginId, "setup.run", "allowed", Clip($"{Path.GetFileName(program)} {string.Join(' ', args.Select(a => Path.GetFileName(a)))}"));
        Directory.CreateDirectory(Path.Combine(_install, "logs"));
        var log = Path.Combine(_install, "logs", "modit-setup.log");
        var tail = new Queue<string>();
        using var process = Process.Start(info) ?? throw new ModItException($"{Path.GetFileName(program)} couldn't be started.");
        using var writer = new StreamWriter(log, append: true);
        writer.WriteLine($"==== {DateTime.Now:u} {step.Label}");
        writer.WriteLine($"> {program} {string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
        void Line(string? line)
        {
            if (line is null)
            {
                return;
            }

            lock (tail)
            {
                writer.WriteLine(line);
                tail.Enqueue(line);
                if (tail.Count > 8)
                {
                    tail.Dequeue();
                }
            }
        }

        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_manager.Options.SetupRunTimeout);
        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            cancellationToken.ThrowIfCancellationRequested();
            throw new ModItException($"{step.Label ?? Path.GetFileName(program)} took too long and was stopped.");
        }

        process.WaitForExit(); // flush output
        if (process.ExitCode != 0)
        {
            string last;
            lock (tail)
            {
                last = string.Join(" | ", tail.Select(t => t.Length > 160 ? t[..160] : t));
            }

            throw new ModItException($"{step.Label ?? Path.GetFileName(program)} failed (exit code {process.ExitCode}). The full output is in {log}. Last lines: {last}");
        }
    }

    /// <summary>Reports synchronously (Progress&lt;T&gt; would post to a captured context that may be blocked).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
