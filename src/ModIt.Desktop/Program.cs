using Avalonia;

namespace ModIt.Desktop;

internal static class Program
{
    /// <summary>Data directory from --home (otherwise MODIT_HOME, otherwise %LOCALAPPDATA%\ModIt).</summary>
    internal static string? HomeOverride { get; private set; }

    /// <summary>--developer: allows plugins to run without an OS sandbox where none is available. Off by default.</summary>
    internal static bool DeveloperMode { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        var homeIndex = Array.IndexOf(args, "--home");
        if (homeIndex >= 0 && homeIndex + 1 < args.Length)
        {
            HomeOverride = Path.GetFullPath(args[homeIndex + 1]);
        }

        DeveloperMode = args.Contains("--developer");

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
