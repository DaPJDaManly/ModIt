using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ModIt.Platform.Windows;

/// <summary>Deleting hard links without touching the read-only flag the other links share.</summary>
public sealed partial class WindowsPlatform
{
    private const uint DeleteAccess = 0x00010000;
    private const uint ShareAll = 0x7; // read, write, delete
    private const uint OpenExisting = 3;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const int FileDispositionInfoEx = 21;
    private const uint DispositionDelete = 0x1, DispositionPosix = 0x2, DispositionIgnoreReadOnly = 0x10;

    public void DeleteFileKeepingLinks(string path)
    {
        // FILE_DISPOSITION_INFO_EX (Windows 10 1809+, NTFS): delete now, even when read-only, leaving the flag as it is
        // for the other links (e.g. ModIt's stored copy).
        using (var handle = CreateFileW(Extended(path), DeleteAccess, ShareAll, IntPtr.Zero, OpenExisting, FlagOpenReparsePoint, IntPtr.Zero))
        {
            var flags = DispositionDelete | DispositionPosix | DispositionIgnoreReadOnly;
            if (!handle.IsInvalid && SetFileInformationByHandle(handle, FileDispositionInfoEx, ref flags, sizeof(uint)))
            {
                return;
            }
        }

        // Older Windows or another file system: clear the flag (for every link) and delete.
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }

        File.Delete(path);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string fileName, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref uint info, int size);
}
