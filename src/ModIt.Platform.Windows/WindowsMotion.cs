using System.Runtime.InteropServices;

namespace ModIt.Platform.Windows;

/// <summary>Windows' "Animation effects" setting (Settings, Accessibility, Visual effects), for reduced motion.</summary>
public static class WindowsMotion
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);

    /// <summary>True when the user turned animation effects off. False when it can't be read (or not on Windows).</summary>
    public static bool AnimationsOff()
    {
        try
        {
            return OperatingSystem.IsWindows() && SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var on, 0) && on == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
