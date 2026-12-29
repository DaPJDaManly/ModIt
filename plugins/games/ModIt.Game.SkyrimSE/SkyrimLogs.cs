using System.Globalization;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Game.SkyrimSE;

/// <summary>
/// Reads what the script extender and Crash Logger write to Documents\My Games\Skyrim Special Edition\SKSE: which SKSE
/// plugins (.dll) didn't load at the last start and why, and crash logs. Each failing plugin is matched to the mod that
/// brings it, with the usual fix for that failure.
/// </summary>
public static partial class SkyrimLogs
{
    public const string Folder = "${known:Documents}/My Games/Skyrim Special Edition/SKSE";
    public const string SkseLog = "skse64.log";
    public const string LoaderLog = "skse64_loader.log";
    private const string CrashLoggerDll = "CrashLogger.dll";
    private const string Nexus = "https://www.nexusmods.com/skyrimspecialedition/mods/";
    private const string AddressLibrary = "Address-Library-for-SKSE-Plugins-32444";

    /// <summary>Failing plugins shown one by one; the rest are counted.</summary>
    private const int MostShown = 6;

    /// <summary>Crashes older than this aren't reported as a problem (their logs stay listed).</summary>
    private static readonly TimeSpan CrashMaxAge = TimeSpan.FromDays(7);

    /// <summary>Libraries mods ship for their own use. The script extender tries every .dll and says these have no version data; nothing is wrong.</summary>
    [GeneratedRegex(@"^(msdia\d+|msvcp\w*|vcruntime\w*|concrt\w*|tbb\w*|d3dcompiler_\d+|dxcompiler|dxil|fmod\w*|bink2w64|nvngx\w*|onnxruntime\w*|libcrypto\S*|libssl\S*|zlib1?|lua\d*)\.dll$", RegexOptions.IgnoreCase)]
    private static partial Regex Helper();

    /// <summary>SKSE plugins many mods need, and their pages on Nexus Mods, where the version for each game version is.</summary>
    private static readonly Dictionary<string, (string Name, int Page)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JContainers64.dll"] = ("JContainers SE", 16495),
        ["PapyrusUtil.dll"] = ("PapyrusUtil SE", 13048),
        ["skee64.dll"] = ("RaceMenu", 19080),
        ["EngineFixes.dll"] = ("SSE Engine Fixes", 17230),
        ["hdtsmp64.dll"] = ("FSMP - Faster HDT-SMP", 57339),
        ["po3_PapyrusExtender.dll"] = ("powerofthree's Papyrus Extender", 22854),
        ["po3_Tweaks.dll"] = ("powerofthree's Tweaks", 51073),
        ["po3_SpellPerkItemDistributor.dll"] = ("Spell Perk Item Distributor", 36869),
        ["po3_KeywordItemDistributor.dll"] = ("Keyword Item Distributor", 55728),
        ["po3_BaseObjectSwapper.dll"] = ("Base Object Swapper", 60805),
        ["ConsoleUtilSSE.dll"] = ("ConsoleUtilSSE NG", 76649),
        ["SkyrimSoulsRE.dll"] = ("Skyrim Souls RE", 27859),
        ["TrueDirectionalMovement.dll"] = ("True Directional Movement", 51614),
        ["OpenAnimationReplacer.dll"] = ("Open Animation Replacer", 92109),
        ["DynamicAnimationReplacer.dll"] = ("Open Animation Replacer (it replaces Dynamic Animation Replacer)", 92109),
        ["MCMHelper.dll"] = ("MCM Helper", 53000),
        ["BehaviorDataInjector.dll"] = ("Behavior Data Injector Universal Support", 78159),
        ["ImprovedCameraSE.dll"] = ("Improved Camera SE", 93962),
        [CrashLoggerDll] = ("Crash Logger", 59818),
    };

    /// <summary>A plugin that didn't load: its file, and the script extender's reason or Windows' error number.</summary>
    public sealed record Failure(string Dll, string Reason, int? Error);

    // "plugin JContainers64.dll (00000001 JContainers64 00000004) disabled, incompatible with … 0 (handle 0)"
    [GeneratedRegex(@"^plugin (?<dll>.+?\.dll) \([^)]*\) (?<why>.+?)(?: -?\d+)?(?: \(handle \d+\))?\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex PluginLine();

    // "couldn't load plugin X.dll (Error code 126)"
    [GeneratedRegex(@"^couldn'?t load plugin ""?(?<dll>.+?\.dll)""?.*?(?<code>\d+)\)?[^\d\r\n]*\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex LoadError();

    [GeneratedRegex(@"initialize \(version = \S+ (?<v>[0-9A-F]{8}) ", RegexOptions.IgnoreCase)]
    private static partial Regex RuntimeVersion();

    [GeneratedRegex(@"^plugin directory = (?<dir>.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex PluginDirectory();

    /// <summary>The plugins skse64.log says didn't load (each once), without helper libraries.</summary>
    public static IReadOnlyList<Failure> ReadFailures(string log) =>
        PluginLine().Matches(log).Where(m => !m.Groups["why"].Value.StartsWith("loaded correctly", StringComparison.OrdinalIgnoreCase))
            .Select(m => new Failure(m.Groups["dll"].Value, m.Groups["why"].Value, null))
            .Concat(LoadError().Matches(log).Select(m => new Failure(m.Groups["dll"].Value, "couldn't load", int.Parse(m.Groups["code"].Value, CultureInfo.InvariantCulture))))
            .Where(f => !Helper().IsMatch(f.Dll)).DistinctBy(f => f.Dll, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The game version the script extender ran in, e.g. "1.6.1170" (01064920 in its log).</summary>
    public static string? GameVersion(string log) =>
        RuntimeVersion().Match(log) is { Success: true } m && uint.TryParse(m.Groups["v"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            ? $"{v >> 24}.{(v >> 16) & 0xFF}.{(v >> 4) & 0xFFF}" : null;

    public static async Task<GameReadLogsResult> ReadAsync(IHostApi host, GameReadLogsParams request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // SKSE plugins by file name; of two mods with the same one, the last wins, as in the game folder.
        var mods = request.Libraries.Where(l => l.RootId == "data" && l.RelPath.StartsWith("SKSE/Plugins/", StringComparison.OrdinalIgnoreCase) && l.RelPath.Count(c => c == '/') == 2)
            .GroupBy(l => l.RelPath[(l.RelPath.LastIndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        var diagnostics = new List<DiagnosticDto>();

        var skse = request.Logs.FirstOrDefault(l => l.Name.Equals(SkseLog, StringComparison.OrdinalIgnoreCase));
        if (skse is not null && request.GameFolder is { } game)
        {
            var log = (await host.ReadTextAsync(request.Handle, skse.Name, 1024 * 1024, cancellationToken)).Text;
            if (PluginDirectory().Match(log) is { Success: true } dir && Path.GetFullPath(dir.Groups["dir"].Value).StartsWith(Path.GetFullPath(game).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.AddRange(PluginProblems(log, skse.Modified, mods));
            }
        }

        // Nothing loads when the script extender itself doesn't know the game's version.
        if (request.Logs.FirstOrDefault(l => l.Name.Equals(LoaderLog, StringComparison.OrdinalIgnoreCase)) is { } loader && request.GameFolder is not null && (skse is null || loader.Modified >= skse.Modified))
        {
            var log = (await host.ReadTextAsync(request.Handle, loader.Name, 64 * 1024, cancellationToken)).Text;
            if (log.Contains("newer version of Skyrim than this version of SKSE", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(new DiagnosticDto("error", "SKY-SKSE-VERSION", "SKSE doesn't support your version of Skyrim, so it didn't start.")
                {
                    Details = "At the last start, SKSE said the game is newer than it supports. Get the SKSE version made for your game version.",
                    Actions = [Page("Open SKSE's page", 30379)],
                });
            }
        }

        var crashLogger = mods.GetValueOrDefault(CrashLoggerDll) is { } logger ? logger.ModName : null;
        var reports = new List<CrashReportDto>();
        foreach (var file in request.Logs.Where(l => CrashFile().IsMatch(l.Name)).OrderByDescending(l => l.Modified).Take(10))
        {
            var text = (await host.ReadTextAsync(request.Handle, file.Name, 1024 * 1024, cancellationToken)).Text;
            var crash = ReadCrash(text, mods);
            reports.Add(new CrashReportDto(file.Name, file.Modified, crash.Title) { Summary = crash.Summary });

            // Only the newest crash, while the game hasn't been started since and the mod is still the one that crashed.
            if (reports.Count == 1 && crash.Mod is { } mod && request.GameFolder is not null && now - file.Modified < CrashMaxAge && mod.Installed < file.Modified && !(skse?.Modified > file.Modified))
            {
                var dll = mod.RelPath[(mod.RelPath.LastIndexOf('/') + 1)..];
                diagnostics.Add(new DiagnosticDto("warning", "SKY-CRASH", $"Skyrim's last crash {(crash.Certain ? "happened in" : "may involve")} {dll} from {mod.ModName}.")
                {
                    Details = crash.Summary + (crash.Certain ? "\nTry another version of the mod. If it keeps crashing, take it out and check its page for requirements and known problems." : ""),
                    Actions = Fixes(dll, mod.ModName),
                });
            }
        }

        return new GameReadLogsResult { CrashLogger = crashLogger, Reports = reports, Diagnostics = diagnostics };
    }

    /// <summary>A .dll SKSE loads: directly in its Plugins folder.</summary>
    public static bool IsPluginPath(string path) =>
        path.StartsWith("SKSE/Plugins/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && path.Count(c => c == '/') == 2;

    /// <summary>The same sentence before the game starts and after SKSE refused it, so it's shown (and dismissed) once.</summary>
    private static string WrongVersionMessage(string dll, string mod, string version) => $"{dll} from {mod} isn't made for {version}, so it won't load.";

    /// <summary>Plugins whose files say they're for other game versions.</summary>
    public static IEnumerable<DiagnosticDto> WrongVersion(IReadOnlyList<(string Dll, string Mod)> plugins, string version)
    {
        foreach (var (dll, mod) in plugins.Take(MostShown))
        {
            yield return new DiagnosticDto("error", "SKY-DLL", WrongVersionMessage(dll, mod, version))
            {
                Details = "The file itself says which game versions it supports. Get the mod's file for your game version (its Files tab usually names the versions). If there is none, take the mod out.",
                Actions = Fixes(dll, mod),
            };
        }

        if (plugins.Count > MostShown)
        {
            yield return new DiagnosticDto("error", "SKY-DLL", $"{plugins.Count - MostShown} more SKSE plugins aren't made for {version}.")
            {
                Details = string.Join("\n", plugins.Skip(MostShown).Select(p => $"{p.Dll} ({p.Mod})")),
            };
        }
    }

    private static IEnumerable<DiagnosticDto> PluginProblems(string log, DateTimeOffset logged, Dictionary<string, ModLibraryDto> mods)
    {
        var version = GameVersion(log) is { } v ? $"Skyrim {v}" : "your version of Skyrim";
        // A plugin installed after that start may be fixed already; one no mod of this modlist brings isn't its problem.
        var failures = ReadFailures(log).Where(f => mods.TryGetValue(f.Dll, out var mod) && mod.Installed < logged).ToList();

        var needAddresses = failures.Where(f => f.Reason.Contains("address library", StringComparison.OrdinalIgnoreCase)).ToList();
        if (needAddresses.Count > 0)
        {
            yield return new DiagnosticDto("error", "SKY-DLL-ADDRESS", $"{(needAddresses.Count == 1 ? $"{needAddresses[0].Dll} needs" : $"{needAddresses.Count} SKSE plugins need")} Address Library for {version}.")
            {
                Details = $"{string.Join(", ", needAddresses.Select(f => $"{f.Dll} ({mods[f.Dll].ModName})"))} didn't load at the last start: Address Library is missing, or older than your game. Get its file for your game version (the \"All in one\" file for 1.6 and later).",
                Actions = [new DiagnosticActionDto("install", "Get Address Library") { ModId = AddressLibrary }, Page("Open its page", 32444)],
            };
        }

        var others = failures.Except(needAddresses).ToList();
        foreach (var f in others.Take(MostShown))
        {
            var mod = mods[f.Dll].ModName;
            var (cause, fix) = Explain(f, version);
            var wrongVersion = f.Error is null && (f.Reason.Contains("no version data", StringComparison.OrdinalIgnoreCase) || f.Reason.Contains("incompatible with current version", StringComparison.OrdinalIgnoreCase));
            yield return new DiagnosticDto("error", "SKY-DLL", wrongVersion ? WrongVersionMessage(f.Dll, mod, version) : $"{f.Dll} from {mod} didn't load: {cause}.")
            {
                Details = $"{fix}\nSKSE said: {(f.Error is { } code ? $"couldn't load plugin (error {code})" : f.Reason)}.",
                Actions = f.Error == 126 ? [.. Fixes(f.Dll, mod), new DiagnosticActionDto("open-page", "Get Visual C++ runtime") { Url = "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist" }] : Fixes(f.Dll, mod),
            };
        }

        if (others.Count > MostShown)
        {
            yield return new DiagnosticDto("error", "SKY-DLL", $"{others.Count - MostShown} more SKSE plugins didn't load.")
            {
                Details = string.Join("\n", others.Skip(MostShown).Select(f => $"{f.Dll} ({mods[f.Dll].ModName}): {Explain(f, version).Cause}")),
            };
        }
    }

    /// <summary>What a failure means in plain words, and what usually fixes it.</summary>
    private static (string Cause, string Fix) Explain(Failure f, string version)
    {
        bool Says(string text) => f.Reason.Contains(text, StringComparison.OrdinalIgnoreCase);
        return f.Error switch
        {
            126 => ("a file it needs is missing", "Usually the Microsoft Visual C++ runtime (x64) is missing or old, or another mod it needs isn't installed. Install the runtime, then check the mod's page for requirements."),
            127 => ("a file it needs is the wrong version", "It expects a different version of a library or of another mod. Update this mod and the ones its page lists as required."),
            193 => ("it's for the original 32-bit Skyrim", "This file is for Skyrim from 2011, not Special Edition. Get the mod's Special Edition version."),
            1114 => ("it failed while starting", "It stopped itself while loading, often because another mod it needs is missing or old. Check the mod's page for requirements, or try another version."),
            5 or 225 => ("Windows blocked it", "An antivirus or Windows itself stopped the file from loading. Check your antivirus' history. Only allow the file if you trust where the mod came from."),
            { } => ("Windows couldn't open it", "The file may be damaged or for another system. Install the mod again, or try another version."),
            _ when Says("no version data") => ($"it isn't made for {version}", "It has no version information, which SKSE needs since Skyrim 1.6. It's most likely the file for Skyrim 1.5.97. Get the version for your game (often marked AE or 1.6)."),
            _ when Says("incompatible with current version") || Says("only compatible with versions earlier") => ($"it's made for another game version than {version}", "Get the mod's file for your game version (its Files tab usually names the versions: 1.5.97 or SE, 1.6.x or AE). If there is none, take the mod out."),
            _ when Says("version independence") || Says("bad version data") => ("its version information isn't valid", "It was built with old or broken tools. Get a newer version of the mod."),
            _ when Says("fatal error") || Says("reported as incompatible") => ("it stopped itself while loading", $"The plugin refused to start, often because a mod it needs is missing or the game version isn't supported. Its own log ({Path.GetFileNameWithoutExtension(f.Dll)}.log, in the same folder as SKSE's) may say why."),
            _ => ("SKSE turned it off", "Try another version of the mod, made for your game version."),
        };
    }

    private static List<DiagnosticActionDto> Fixes(string dll, string mod)
    {
        var fixes = new List<DiagnosticActionDto> { new("change-version", "Choose another version") { Mods = [mod] } };
        if (Known.TryGetValue(dll, out var known))
        {
            fixes.Add(Page($"Open {(known.Name.Length > 40 ? "its replacement" : known.Name)}'s page", known.Page));
        }

        fixes.Add(new DiagnosticActionDto("remove", "Remove from modlist") { Mods = [mod] });
        return fixes;
    }

    private static DiagnosticActionDto Page(string label, int page) => new("open-page", label) { Url = Nexus + page.ToString(CultureInfo.InvariantCulture) };

    // ------------------------------------------------------------------ crash logs

    /// <summary>What a crash log says. Mod: the first mod whose .dll is where it crashed (Certain), or on the way there.</summary>
    public sealed record Crash(string Title, string Summary, ModLibraryDto? Mod, bool Certain);

    [GeneratedRegex(@"^crash-.+\.log$", RegexOptions.IgnoreCase)]
    private static partial Regex CrashFile();

    [GeneratedRegex(@"^Unhandled exception(?: ""(?<error>[^""]+)"")?.*? at 0x[0-9A-F]+\s+(?<module>[^\s+]+(?: [^\s+]+)*)\+", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Exception();

    [GeneratedRegex(@"^\s*\[\s*\d+\](?<kind>\[[PS]\])?\s+0x[0-9A-F]+\s+(?<module>[^\s+]+(?: [^\s+]+)*)\+", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Frame();

    [GeneratedRegex(@"""(?<file>[^""\r\n]{1,150}\.(?:esp|esm|esl|nif|hkx|dds))""", RegexOptions.IgnoreCase)]
    private static partial Regex NamedFile();

    public static Crash ReadCrash(string text, IReadOnlyDictionary<string, ModLibraryDto> mods)
    {
        var exception = Exception().Match(text);
        var module = exception.Success ? exception.Groups["module"].Value : null;
        var error = exception.Groups["error"].Value;

        var frames = Frame().Matches(Section(text, "CALL STACK") ?? "").Where(m => m.Groups["kind"].Value != "[S]").Select(m => m.Groups["module"].Value).ToList();
        var certain = module is not null && mods.ContainsKey(module);
        var suspects = (module is null ? frames : frames.Prepend(module)).Where(m => mods.ContainsKey(m) && !m.Equals(CrashLoggerDll, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var lines = new List<string>
        {
            certain ? $"The game crashed inside {module}, from {mods[module!].ModName}."
                : suspects.Count > 0 ? $"The game crashed in {module ?? "an unknown place"} while {suspects[0]} from {mods[suspects[0]].ModName} was involved, so that mod may be the cause."
                : module is not null ? $"The game crashed in {module}. No mod's SKSE plugin is directly involved, so the log doesn't name a cause."
                : "The log doesn't say where the game crashed.",
        };
        lines.AddRange(error switch
        {
            "EXCEPTION_ACCESS_VIOLATION" => ["Error: it tried to use memory that wasn't there (EXCEPTION_ACCESS_VIOLATION, the most common kind)."],
            "EXCEPTION_STACK_OVERFLOW" => ["Error: something called itself without end (EXCEPTION_STACK_OVERFLOW)."],
            { Length: > 0 } => [$"Error: {error}."],
            _ => Array.Empty<string>(),
        });
        if (suspects.Count > 1)
        {
            lines.Add($"Also involved: {string.Join(", ", suspects.Skip(1).Take(5).Select(s => $"{s} ({mods[s].ModName})"))}.");
        }

        var named = NamedFile().Matches(Section(text, "POSSIBLE RELEVANT OBJECTS") ?? "").Select(m => m.Groups["file"].Value)
            .Where(f => !SkyrimSEGame.OfficialMasters.Contains(f, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
        if (named.Count > 0)
        {
            lines.Add($"The game was working with: {string.Join(", ", named)}.");
        }

        return new Crash(module is null ? "Crash" : certain ? $"Crash in {module} ({mods[module].ModName})" : $"Crash in {module}", string.Join("\n", lines),
            suspects.Count > 0 ? mods[suspects[0]] : null, certain);
    }

    /// <summary>The indented lines under a heading ("CALL STACK …:").</summary>
    private static string? Section(string text, string heading)
    {
        var lines = text.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, l => l.StartsWith(heading, StringComparison.OrdinalIgnoreCase));
        return start < 0 ? null : string.Join("\n", lines.Skip(start + 1).TakeWhile(l => l.Length == 0 || char.IsWhiteSpace(l[0])));
    }
}
