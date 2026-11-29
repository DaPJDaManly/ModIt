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

        // Crash reports stay on this PC (redacted); the user can include them in a diagnostics bundle.
        var logs = Path.Combine(HomeOverride ?? ModIt.Platform.KnownFolders.DefaultModItHome(), "logs");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                ModIt.Core.CrashLog.Write(logs, ex, "unhandled");
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) => ModIt.Core.CrashLog.Write(logs, e.Exception, "unobserved task");

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            ModIt.Core.CrashLog.Write(logs, ex, "startup/UI");
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
