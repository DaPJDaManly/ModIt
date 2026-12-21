using System.Runtime.InteropServices;

namespace ModIt.Platform.Windows;

/// <summary>Plays a WAV file through Windows' own sound playback (winmm PlaySound), without waiting for it to finish.</summary>
public static class WindowsSound
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndFilename = 0x00020000;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(string? sound, IntPtr module, uint flags);

    /// <summary>Starts playing the file; false when Windows couldn't (no sound device, unreadable file). Never beeps instead.</summary>
    public static bool Play(string wavPath) =>
        OperatingSystem.IsWindows() && File.Exists(wavPath) && PlaySound(wavPath, IntPtr.Zero, SndFilename | SndAsync | SndNoDefault);
}
