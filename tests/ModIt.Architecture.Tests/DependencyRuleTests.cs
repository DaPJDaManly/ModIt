using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace ModIt.Architecture.Tests;

/// <summary>Enforces the dependency rules in TECHNICAL_DESIGN.md §3 and the "no hardcoded games or sources" rule.</summary>
public sealed partial class DependencyRuleTests
{
    public static TheoryData<string, string[]> AllowedModItReferences => new()
    {
        { "ModIt.Platform", [] },
        { "ModIt.Storage", [] },
        { "ModIt.Archives", [] },
        { "ModIt.Platform.Windows", ["ModIt.Platform"] },
        { "ModIt.Installation", ["ModIt.Platform", "ModIt.Storage", "ModIt.Archives"] },
        { "ModIt.Core", ["ModIt.Platform", "ModIt.Storage", "ModIt.Archives", "ModIt.Installation", "ModIt.Modlists"] },
        { "ModIt.Modlists", [] }, // the open format: BCL only, usable by other tools
        { "ModIt.UI", [] }, // design system: no app logic
        { "ModIt.Plugins.Protocol", [] }, // wire contracts: BCL only
        { "ModIt.Plugins.Sdk", ["ModIt.Plugins.Protocol"] }, // plugin authors get nothing of the app
        // The host adapts plugins to the core's IGameIntegrations seam; the core never references plugins.
        { "ModIt.Plugins.Host", ["ModIt.Plugins.Protocol", "ModIt.Platform", "ModIt.Core", "ModIt.Installation"] },
        // Desktop composes Core + UI + plugin host. It reads Storage/Installation records (rows, op kinds) for display;
        // writes always go through ModIt.Core. ModIt.Archives must not be used directly by the UI.
        { "ModIt", ["ModIt.Core", "ModIt.UI", "ModIt.Platform", "ModIt.Platform.Windows", "ModIt.Storage", "ModIt.Installation", "ModIt.Plugins.Host", "ModIt.Modlists"] },
    };

    [Theory]
    [MemberData(nameof(AllowedModItReferences))]
    public void Assembly_ReferencesOnlyAllowedModItAssemblies(string assemblyName, string[] allowed)
    {
        var assembly = Assembly.Load(assemblyName);
        var actual = assembly.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(n => n.StartsWith("ModIt", StringComparison.Ordinal))
            .ToList();

        var forbidden = actual.Except(allowed).ToList();
        Assert.True(forbidden.Count == 0, $"{assemblyName} must not reference: {string.Join(", ", forbidden)}");
    }

    [Fact]
    public void CoreSources_DoNotHardcodeGamesOrRepositories()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in ForbiddenNames().Matches(text))
            {
                offenders.Add($"{Path.GetRelativePath(src, file)}: {m.Value}");
            }
        }

        Assert.True(offenders.Count == 0, "Game/repository names belong in plugins, not src/: " + string.Join("; ", offenders));
    }

    private static string RepoRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));

    [GeneratedRegex(@"\b(Skyrim|Fallout|Minecraft|Nexus|Thunderstore|Modrinth|CurseForge|BepInEx|R\.E\.P\.O)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenNames();
}
