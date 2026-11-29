namespace ModIt.Platform.Windows;

/// <summary>Composition-root helper: picks the platform implementation for the running OS.</summary>
public static class PlatformFactory
{
    public static IPlatform CreateForCurrentOs()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsPlatform();
        }

        throw new PlatformNotSupportedException(
            "ModIt currently implements only the Windows platform layer. Linux/SteamOS support is planned (see DEVELOPMENT_ROADMAP.md).");
    }
}
