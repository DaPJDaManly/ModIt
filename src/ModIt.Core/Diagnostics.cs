using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ModIt.Core;

/// <summary>
/// Removes personal data before anything leaves this PC: the user's profile path and account name, e-mail
/// addresses, and values that look like credentials (API keys, tokens, passwords, bearer headers).
/// </summary>
public sealed partial class Redactor
{
    private readonly List<(string Value, string Replacement)> _literals = [];

    public Redactor(string? userProfile = null, string? userName = null)
    {
        userProfile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        userName ??= Environment.UserName;
        if (!string.IsNullOrEmpty(userProfile))
        {
            _literals.Add((userProfile, "%USERPROFILE%"));
            _literals.Add((userProfile.Replace('\\', '/'), "%USERPROFILE%"));
        }

        if (userName is { Length: >= 3 })
        {
            _literals.Add((userName, "<user>"));
        }
    }

    public static Redactor Default { get; } = new();

    public string Apply(string text)
    {
        foreach (var (value, replacement) in _literals)
        {
            text = text.Replace(value, replacement, StringComparison.OrdinalIgnoreCase);
        }

        text = Email().Replace(text, "<email>");
        text = Bearer().Replace(text, "${1}<redacted>");
        text = SecretAssignment().Replace(text, "${1}<redacted>");
        return text;
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"(?i)(bearer\s+)[A-Za-z0-9._~+/=-]{8,}")]
    private static partial Regex Bearer();

    [GeneratedRegex(@"(?i)((?:api[_-]?key|apikey|token|secret|password|passwd|authorization|x-api-key)[""']?\s*[:=]\s*[""']?)[^\s""',;}]{4,}")]
    private static partial Regex SecretAssignment();
}

/// <summary>Writes crash reports to the logs folder. They stay on this PC; the user may attach them to a diagnostics bundle.</summary>
public static class CrashLog
{
    public static string Directory(ModItApp app) => Path.Combine(app.Paths.Home, "logs");

    public static string? Write(string logsDirectory, Exception exception, string context)
    {
        try
        {
            System.IO.Directory.CreateDirectory(logsDirectory);
            var path = Path.Combine(logsDirectory, $"crash-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.txt");
            var text = $"ModIt {ModItApp.AppVersion} crash ({context}) at {DateTimeOffset.UtcNow:u}\n{RuntimeInformation.OSDescription} · {RuntimeInformation.FrameworkDescription}\n\n{exception}";
            File.WriteAllText(path, Redactor.Default.Apply(text));

            // Keep the folder small: the 20 most recent crash reports.
            foreach (var old in new DirectoryInfo(logsDirectory).GetFiles("crash-*.txt").OrderByDescending(f => f.Name).Skip(20))
            {
                old.Delete();
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // never let crash reporting crash
        }
    }
}

/// <summary>
/// A zip the user can attach to a bug report: versions, games and profiles (no mod files), recent operations,
/// crash reports, plus sections the caller adds (e.g. plugin states and audit logs). Everything is redacted, and
/// nothing is sent anywhere: the user decides whether to share the file.
/// </summary>
public static class DiagnosticsBundle
{
    private static string CultureName => System.Globalization.CultureInfo.CurrentCulture.Name;

    public static IReadOnlyList<string> Write(ModItApp app, string zipPath, IEnumerable<(string Name, string Content)>? extraSections = null, Redactor? redactor = null)
    {
        redactor ??= Redactor.Default;
        var sections = new List<(string Name, string Content)>
        {
            ("system.txt", SystemInfo()),
            ("games.txt", Games(app)),
            ("operations.txt", Operations(app)),
        };
        sections.AddRange(extraSections ?? []);

        var crashDir = CrashLog.Directory(app);
        if (Directory.Exists(crashDir))
        {
            foreach (var crash in new DirectoryInfo(crashDir).GetFiles("crash-*.txt").OrderByDescending(f => f.Name).Take(10))
            {
                sections.Add(("crashes/" + crash.Name, File.ReadAllText(crash.FullName)));
            }
        }

        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (name, content) in sections)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(Encoding.UTF8.GetBytes(redactor.Apply(content)));
        }

        return sections.Select(s => s.Name).ToList();
    }

    private static string SystemInfo() => $"""
        ModIt {ModItApp.AppVersion}
        OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})
        Runtime: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})
        Culture: {CultureName}
        Generated: {DateTimeOffset.UtcNow:u}
        """;

    private static string Games(ModItApp app)
    {
        var sb = new StringBuilder();
        foreach (var g in app.Library.ListGames())
        {
            var definition = GameDefinition.FromJson(g.DefinitionJson);
            sb.AppendLine($"{g.GameId}  plugin={g.PluginId}  type={definition.GameType ?? "-"}  settings={string.Join(",", definition.Settings.Select(s => $"{s.Key}={s.Value}"))}");
            foreach (var inst in app.Library.ListInstallations(g.Id))
            {
                sb.AppendLine($"  installation: {inst.RootPath}  store={inst.Store ?? "-"}");
                foreach (var (root, path) in ModItApp.RootsOf(inst))
                {
                    sb.AppendLine($"    root {root}: {path}");
                }

                foreach (var p in app.Library.ListProfiles(inst.Id))
                {
                    var mods = app.Library.ListProfileMods(p.Id);
                    sb.AppendLine($"    profile '{p.Name}': {mods.Count} mod(s), {mods.Count(m => m.Enabled)} enabled, strategy {p.Strategy}");
                }

                var deployment = app.Library.FindDeployment(inst.Id);
                sb.AppendLine($"    deployed files: {app.Library.GetDeployedFiles(inst.Id).Count}, deployment: {(deployment is null ? "none" : deployment.Strategy)}");
            }
        }

        return sb.Length == 0 ? "No games added.\n" : sb.ToString();
    }

    private static string Operations(ModItApp app)
    {
        var sb = new StringBuilder();
        foreach (var t in app.FindInterrupted())
        {
            sb.AppendLine($"INTERRUPTED {t.Kind} {t.State} started {DateTimeOffset.FromUnixTimeMilliseconds(t.CreatedAt):u}");
        }

        foreach (var g in app.Library.ListGames())
        {
            foreach (var inst in app.Library.ListInstallations(g.Id))
            {
                foreach (var t in app.Journal.ListRecent(inst.Uid, 20))
                {
                    var finished = t.FinishedAt is long f ? DateTimeOffset.FromUnixTimeMilliseconds(f).ToString("u") : "-";
                    sb.AppendLine($"{g.GameId}  {t.Kind,-8} {t.State,-12} {DateTimeOffset.FromUnixTimeMilliseconds(t.CreatedAt):u} → {finished}");
                }
            }
        }

        return sb.Length == 0 ? "No operations yet.\n" : sb.ToString();
    }
}
