using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;

namespace ModIt.Game.Minecraft;

/// <summary>
/// Reads the instance's newest crash report (crash-reports/crash-*.txt) and, when it shows which mod caused the crash
/// and that mod is still installed at the same version, adds a problem naming it, with fixes (another version, remove).
/// Old crashes are left alone: the report must be recent and the game must not have run since (logs/latest.log
/// still ends with that crash).
/// </summary>
public sealed partial class MinecraftGame
{
    /// <summary>Crashes older than this aren't shown.</summary>
    public static readonly TimeSpan CrashMaxAge = TimeSpan.FromDays(7);

    /// <summary>What a crash report says: when, the error, and the mod that caused it (when it can be told).</summary>
    public sealed record CrashInfo(DateTime? Time, string? Error, string? ModId, string? ModVersion, string? JarFile);

    /// <summary>Module names on stack frames that belong to the game, the loaders or Java, never to a mod.</summary>
    private static readonly HashSet<string> NotMods = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "neoforge", "forge", "fml_loader", "fml_core", "fmlcore", "fmlloader", "javafml", "lowcodefml",
        "mixinextras", "mixin", "fabricloader", "fabric-loader", "quilt_loader", "connector",
    };

    /// <summary>
    /// Reads a crash report. The culprit is the first stack frame that belongs to a mod, looking at the deepest
    /// "Caused by" first; failing that, a mixin "from mod x" in an error message, or the report's own
    /// "Suspected Mods" / "Mod loading issue for" lines.
    /// </summary>
    public static CrashInfo ReadCrashReport(string text, string? fileName = null)
    {
        var lines = text.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        var time = CrashTime(fileName) ?? ReportTime(lines);

        // The main trace: from "Description:" to the first blank line after the frames.
        var start = Array.FindIndex(lines, l => l.StartsWith("Description:", StringComparison.Ordinal));
        var sections = new List<(string Error, List<string> Frames)>();
        if (start >= 0)
        {
            var i = start + 1;
            while (i < lines.Length && lines[i].Trim().Length == 0)
            {
                i++;
            }

            for (; i < lines.Length; i++)
            {
                var line = lines[i];
                var trimmed = line.Trim();
                if (trimmed.StartsWith("at ", StringComparison.Ordinal) || trimmed.StartsWith("... ", StringComparison.Ordinal))
                {
                    if (sections.Count > 0)
                    {
                        sections[^1].Frames.Add(trimmed);
                    }

                    continue;
                }

                if (trimmed.Length == 0 && sections.Count > 0)
                {
                    break;
                }

                if (trimmed.StartsWith("A detailed walkthrough", StringComparison.Ordinal))
                {
                    break;
                }

                if (trimmed.Length > 0)
                {
                    var error = trimmed.StartsWith("Caused by: ", StringComparison.Ordinal) ? trimmed["Caused by: ".Length..] : trimmed;
                    if (sections.Count > 0 && sections[^1].Frames.Count == 0)
                    {
                        sections[^1] = (sections[^1].Error + " " + error, sections[^1].Frames); // a message on several lines
                    }
                    else
                    {
                        sections.Add((error, []));
                    }
                }
            }
        }

        var rootError = sections.Count > 0 ? sections[^1].Error : null;
        for (var s = sections.Count - 1; s >= 0; s--)
        {
            foreach (var frame in sections[s].Frames)
            {
                if (ModOfFrame(frame) is { } culprit)
                {
                    return new CrashInfo(time, rootError, culprit.Id, culprit.Version, culprit.Jar);
                }
            }
        }

        foreach (var (error, _) in Enumerable.Reverse(sections))
        {
            if (FromMod().Match(error) is { Success: true } m)
            {
                return new CrashInfo(time, rootError, m.Groups["id"].Value, null, null);
            }
        }

        foreach (var line in lines)
        {
            if (SuspectedMod().Match(line) is { Success: true } suspected)
            {
                return new CrashInfo(time, rootError, suspected.Groups["id"].Value, null, null);
            }

            if (LoadingIssue().Match(line) is { Success: true } issue)
            {
                return new CrashInfo(time, rootError, issue.Groups["id"].Value, null, null);
            }
        }

        return new CrashInfo(time, rootError, null, null, null);
    }

    /// <summary>The mod a stack frame belongs to: its module (modid@version/...), or a mixin handler's mod id.</summary>
    private static (string Id, string? Version, string? Jar)? ModOfFrame(string frame)
    {
        var m = Frame().Match(frame);
        if (!m.Success)
        {
            return null;
        }

        var jar = m.Groups["jar"].Success ? JarName().Match(m.Groups["jar"].Value) is { Success: true } j ? j.Groups["file"].Value : null : null;
        var module = m.Groups["module"].Success ? m.Groups["module"].Value : null;
        if (module is not null && !module.Contains('.', StringComparison.Ordinal) && !NotMods.Contains(module))
        {
            return (module, m.Groups["version"].Value, jar);
        }

        // Code a mod injected into the game's own classes: handler$abc000$modid$method.
        if (MixinHandler().Match(m.Groups["method"].Value) is { Success: true } h && !NotMods.Contains(h.Groups["id"].Value))
        {
            return (h.Groups["id"].Value, null, null);
        }

        return null;
    }

    /// <summary>The time in a crash report's file name (crash-2026-11-30_03.17.03-client.txt).</summary>
    public static DateTime? CrashTime(string? fileName) =>
        fileName is not null && CrashFileTime().Match(fileName) is { Success: true } m &&
        DateTime.TryParseExact(m.Groups["t"].Value, "yyyy-MM-dd_HH.mm.ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    private static DateTime? ReportTime(string[] lines) =>
        lines.FirstOrDefault(l => l.StartsWith("Time: ", StringComparison.Ordinal)) is { } line &&
        DateTime.TryParse(line["Time: ".Length..].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    /// <summary>
    /// The problem for the newest crash report, or null when there is nothing to show: the crash is old, the game ran
    /// since (<paramref name="latestLogTail"/>, the end of logs/latest.log, doesn't name the report), the culprit
    /// can't be told, or that mod has been removed or changed to another version since.
    /// </summary>
    public static DiagnosticDto? CrashProblem(IReadOnlyList<JarInfo> jars, string reportFile, string reportText, string? latestLogTail, DateTime now,
        IReadOnlyDictionary<string, string>? modOfFile = null)
    {
        var crash = ReadCrashReport(reportText, reportFile);
        if (crash.Time is { } crashed0 && now - crashed0 > CrashMaxAge)
        {
            return null;
        }

        if (latestLogTail is not null && !latestLogTail.Contains(Path.GetFileName(reportFile), StringComparison.OrdinalIgnoreCase))
        {
            return null; // the game was started again after this crash
        }

        if (crash.ModId is null)
        {
            return null;
        }

        // The installed jar: by the file name the report gives, else by the mod id (also mods bundled inside a jar).
        var sameFile = crash.JarFile is { } file ? jars.FirstOrDefault(j => j.File.Equals(file, StringComparison.OrdinalIgnoreCase)) : null;
        var jar = sameFile
                  ?? jars.FirstOrDefault(j => j.Mods.Any(m => m.Id.Equals(crash.ModId, StringComparison.OrdinalIgnoreCase)))
                  ?? jars.FirstOrDefault(j => j.NestedMods.Any(n => n.Mod.Id.Equals(crash.ModId, StringComparison.OrdinalIgnoreCase)));
        if (jar is null)
        {
            return null; // removed since
        }

        var mod = jar.Mods.FirstOrDefault(m => m.Id.Equals(crash.ModId, StringComparison.OrdinalIgnoreCase));
        var nested = mod is null ? jar.NestedMods.Select(n => n.Mod).FirstOrDefault(m => m.Id.Equals(crash.ModId, StringComparison.OrdinalIgnoreCase)) : null;
        var installedVersion = (mod ?? nested)?.Version;

        // The same jar file is the same build. Found by id instead (or bundled), the versions must still match;
        // "2.0.0" and "1.21-2.0.0" count as the same (descriptions and manifests spell versions differently).
        if (sameFile is null && crash.ModVersion is { Length: > 0 } crashed && installedVersion is { Length: > 0 } installed &&
            !installed.Contains(crashed, StringComparison.OrdinalIgnoreCase) && !crashed.Contains(installed, StringComparison.OrdinalIgnoreCase))
        {
            return null; // changed to another version since
        }

        var version = crash.ModVersion is { Length: > 0 } v ? v : installedVersion;
        var culprit = (mod ?? nested)?.Name is { Length: > 0 } name ? name : crash.ModId;
        culprit += version is null ? "" : " " + Clip(version, 30);
        culprit += nested is not null && jar.Mods.Count > 0 ? $" (inside {DisplayName(jar, jar.Mods[0])})" : $" ({jar.File})";

        var when = crash.Time is { } t ? $" on {t.ToString("d MMM", CultureInfo.CurrentCulture)} at {t:HH:mm}" : "";
        var error = crash.Error is { Length: > 0 } e ? $" The error: {Clip(ShortError(e).TrimEnd('.'), 300)}." : "";

        // One short sentence with the mod's plain name; the file, version and error go in the details.
        var plainName = (mod ?? nested) is { } m ? Plain(m) : crash.ModId;
        var host = nested is not null && jar.Mods.Count > 0 ? $" (included in {Plain(jar.Mods[0])})" : "";
        var message = $"Minecraft crashed{when} because of {plainName}{host}.";
        var details = $"The newest crash report points at {culprit}.{error} Try another version of it, or remove it.";

        var owner = modOfFile is null ? Path.GetFileNameWithoutExtension(jar.File) : modOfFile.GetValueOrDefault(jar.File);
        var label = Clip(jar.Mods.FirstOrDefault()?.Name is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(jar.File), 40);
        IReadOnlyList<DiagnosticActionDto> actions = owner is null
            ? []
            : new List<DiagnosticActionDto>
            {
                new("change-version", Clip($"Change {label} version", 60)) { Mods = [owner], ModId = jar.Mods.FirstOrDefault()?.Id },
                new("remove", $"Remove {label}") { Mods = [owner] },
            };
        return new DiagnosticDto("error", "crash", message) { Details = details, Actions = actions };
    }

    /// <summary>"java.lang.IllegalStateException: msg" → "IllegalStateException: msg".</summary>
    private static string ShortError(string error)
    {
        var colon = error.IndexOf(':', StringComparison.Ordinal);
        var type = colon < 0 ? error : error[..colon];
        var dot = type.LastIndexOf('.');
        return dot < 0 || type.Contains(' ', StringComparison.Ordinal) ? error : error[(dot + 1)..];
    }

    /// <summary>Reads the newest crash report and the end of logs/latest.log, and turns them into a problem.</summary>
    private async Task<DiagnosticDto?> CheckCrashAsync(string handle, IReadOnlyList<JarInfo> jars, IReadOnlyDictionary<string, string> modOfFile, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<string> names;
            try
            {
                names = await Host.ListAsync(handle, "crash-reports", cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return null; // no crash-reports folder
            }

            var newest = names.Select(n => n.Replace('\\', '/').Split('/')[^1])
                .Where(n => CrashTime(n) is not null)
                .OrderByDescending(n => CrashTime(n))
                .FirstOrDefault();
            if (newest is null || DateTime.Now - CrashTime(newest) > CrashMaxAge)
            {
                return null;
            }

            var report = await Host.ReadTextAsync(handle, "crash-reports/" + newest, 512 * 1024, cancellationToken);
            string? tail = null;
            try
            {
                var size = (await Host.ReadBytesAsync(handle, "logs/latest.log", 0, 0, cancellationToken)).FileLength;
                var take = (int)Math.Min(size, 64 * 1024);
                tail = Encoding.UTF8.GetString((await Host.ReadBytesAsync(handle, "logs/latest.log", size - take, take, cancellationToken)).Data);
            }
            catch (Exception ex) when (ex is RemoteRpcException or RpcErrorException)
            {
                // no log: judge by the report's age alone
            }

            return CrashProblem(jars, newest, report.Text, tail, DateTime.Now, modOfFile);
        }
        catch (Exception ex) when (ex is RemoteRpcException or RpcErrorException)
        {
            return null; // a crash report that can't be read never blocks the check
        }
    }

    [GeneratedRegex(@"^at\s+(?:[A-Z][A-Z_-]*/)?(?:(?<module>[^/@\s]+)@(?<version>[^/\s]+)/)?(?<method>[^\s(]+)\([^)]*\)(?:\s*~?\[(?<jar>[^\]]*)\])?")]
    private static partial Regex Frame();

    [GeneratedRegex(@"^(?<file>[^%!:/\\]+?\.jar)")]
    private static partial Regex JarName();

    [GeneratedRegex(@"\$[a-z]{3}\d{3}\$(?<id>[a-z0-9_-]+)\$")]
    private static partial Regex MixinHandler();

    [GeneratedRegex(@"\bfrom mod (?<id>[a-z0-9_-]+)")]
    private static partial Regex FromMod();

    [GeneratedRegex(@"Suspected Mods?:\s*[^(\n]*\((?<id>[a-z0-9_-]+)\)")]
    private static partial Regex SuspectedMod();

    [GeneratedRegex(@"Mod loading issue for:\s*(?<id>[a-z0-9_-]+)")]
    private static partial Regex LoadingIssue();

    [GeneratedRegex(@"^crash-(?<t>\d{4}-\d{2}-\d{2}_\d{2}\.\d{2}\.\d{2})-.*\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex CrashFileTime();
}
