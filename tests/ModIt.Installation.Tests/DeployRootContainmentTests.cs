using ModIt.Core;
using ModIt.Installation;

namespace ModIt.Installation.Tests;

/// <summary>
/// A plugin's deploy folders stay inside the game, or inside a named subfolder of Documents or LocalAppData, and never
/// overlap ModIt's own data (SECURITY_AUDIT SEC-01).
/// </summary>
public sealed class DeployRootContainmentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "roots-" + Guid.NewGuid().ToString("N")[..10]);

    private string Game => Path.Combine(_root, "game");
    private string Docs => Path.Combine(_root, "docs");
    private string Local => Path.Combine(_root, "local");

    [Theory]
    [InlineData("")]
    [InlineData("Data")]
    [InlineData("Data Files")]
    [InlineData("BepInEx/plugins")]
    [InlineData("${known:Documents}/My Games/OpenMW")]
    [InlineData("${known:Documents}/My Games/Skyrim Special Edition")]
    [InlineData("${known:LocalAppData}/Skyrim Special Edition")]
    public void TheBundledGamesFolders_AreAccepted(string template)
    {
        Assert.Null(GameDefinition.RootTemplateProblem(template));
        var roots = Definition(template).ResolveRoots(Game, Overrides(), Path.Combine(Local, "ModIt"));
        Assert.StartsWith(_root, roots["r"], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("${known:LocalAppData}/../Roaming/Microsoft/Windows/Start Menu/Programs/Startup")]
    [InlineData("${known:Documents}/My Games/../../Desktop")]
    [InlineData("${known:Documents}/./x")]
    [InlineData("${known:Documents}")]
    [InlineData("${known:Documents}/")]
    [InlineData("${known:LocalAppData}//x")]
    [InlineData("${known:LocalAppData}/ModIt")]
    [InlineData("${known:LocalAppData}/modit/plugins")]
    [InlineData("${known:LocalAppData}/Microsoft/WindowsApps")]
    [InlineData("${known:LocalAppData}/Programs/x")]
    [InlineData("${known:Documents}/WindowsPowerShell")]
    [InlineData("${known:Documents}/x:stream")]
    [InlineData("${known:Documents}/x.")]
    [InlineData("${known:Windows}/System32")]
    [InlineData("${known:Documents")]
    [InlineData("../outside")]
    [InlineData("Data/../../outside")]
    [InlineData("C:/Windows")]
    [InlineData("C:x")]
    [InlineData("/x")]
    [InlineData("Data/${known:Documents}")]
    public void FoldersThatCouldEscape_AreRefused(string template)
    {
        Assert.NotNull(GameDefinition.RootTemplateProblem(template));
        Assert.Throws<InvalidDataException>(() => Definition(template).ResolveRoots(Game, Overrides(), Path.Combine(Local, "ModIt")));
    }

    [Fact]
    public void AKnownFolderRoot_ThatOverlapsModItsHome_IsRefused()
    {
        // ModIt's home moved (MODIT_HOME) into a folder a plugin names: it still may not deploy there or above it.
        var home = Path.Combine(Docs, "My Games", "Shared", "ModItData");
        Assert.Throws<InvalidDataException>(() => Definition("${known:Documents}/My Games/Shared").ResolveRoots(Game, Overrides(), home));
        Assert.Throws<InvalidDataException>(() => Definition("${known:Documents}/My Games/Shared/ModItData/x").ResolveRoots(Game, Overrides(), home));
        Definition("${known:Documents}/My Games/Other").ResolveRoots(Game, Overrides(), home);
    }

    private Dictionary<string, string> Overrides() => new() { ["Documents"] = Docs, ["LocalAppData"] = Local };

    private static GameDefinition Definition(string template) =>
        new() { Roots = new() { ["r"] = template }, DefaultInstallPlan = InstallPlan.Everything("r") };

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
