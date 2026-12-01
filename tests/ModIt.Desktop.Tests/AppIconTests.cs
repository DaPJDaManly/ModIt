using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;
using ModIt.Desktop.Views;

namespace ModIt.Desktop.Tests;

/// <summary>ModIt.exe and its window carry ModIt's own icon (the sidebar's brand mark), not the default one.</summary>
public sealed class AppIconTests : IDisposable
{
    private readonly DesktopTestEnv _env = new(withPlugins: false);

    public void Dispose() => _env.Dispose();

    [Fact]
    public Task TheWindow_HasModItsIcon() => Ui.Run(() =>
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel(_env.Services, new DialogHost()) };
        Assert.NotNull(window.Icon);
    });

    [Fact]
    public void TheIconFile_HoldsEverySizeWindowsUses()
    {
        var path = Path.Combine(RepoRoot(), "src", "ModIt.Desktop", "Assets", "ModIt.ico");
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(0, BitConverter.ToUInt16(bytes, 0));
        Assert.Equal(1, BitConverter.ToUInt16(bytes, 2)); // an icon, not a cursor
        var sizes = Enumerable.Range(0, BitConverter.ToUInt16(bytes, 4)).Select(i => bytes[6 + (16 * i)] is 0 ? 256 : bytes[6 + (16 * i)]).ToList();
        Assert.Subset(sizes.ToHashSet(), new HashSet<int> { 16, 24, 32, 48, 256 });

        var project = File.ReadAllText(Path.Combine(RepoRoot(), "src", "ModIt.Desktop", "ModIt.Desktop.csproj"));
        Assert.Contains(@"<ApplicationIcon>Assets\ModIt.ico</ApplicationIcon>", project, StringComparison.Ordinal);
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));
}
