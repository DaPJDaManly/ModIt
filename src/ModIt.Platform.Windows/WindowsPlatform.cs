using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ModIt.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed partial class WindowsPlatform : IPlatform
{
    private const int MaxPathWithoutPrefix = 259;

    public string Name => "windows";

    public bool TryCreateHardLink(string linkPath, string existingPath, out string? failureReason)
    {
        if (CreateHardLinkW(Extended(linkPath), Extended(existingPath), IntPtr.Zero))
        {
            failureReason = null;
            return true;
        }

        var error = Marshal.GetLastPInvokeError();
        failureReason = error switch
        {
            17 => "files are on different volumes (ERROR_NOT_SAME_DEVICE)",
            1 => "the file system does not support hard links (ERROR_INVALID_FUNCTION)",
            1142 => "too many links to the source file (ERROR_TOO_MANY_LINKS)",
            5 => "access denied",
            183 => "target already exists",
            _ => $"CreateHardLink failed with Win32 error {error}",
        };
        return false;
    }

    public string GetVolumeId(string path)
    {
        var full = Path.GetFullPath(path);
        var buffer = new StringBuilder(1024);
        var probe = full;

        // GetVolumePathName needs an existing path prefix; walk up until one exists.
        while (!Directory.Exists(probe) && !File.Exists(probe))
        {
            var parent = Path.GetDirectoryName(probe);
            if (parent is null || parent == probe)
            {
                break;
            }

            probe = parent;
        }

        if (GetVolumePathNameW(probe, buffer, (uint)buffer.Capacity))
        {
            return buffer.ToString().TrimEnd('\\').ToUpperInvariant();
        }

        return (Path.GetPathRoot(full) ?? full).TrimEnd('\\').ToUpperInvariant();
    }

    // NTFS directories are case-insensitive by default; per-directory case sensitivity (WSL) is rare
    // and not yet handled.
    public bool IsCaseInsensitive(string path) => true;

    public int GetHardLinkCount(string path)
    {
        using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!GetFileInformationByHandle(handle, out var info))
        {
            throw new IOException($"GetFileInformationByHandle failed with Win32 error {Marshal.GetLastPInvokeError()} for '{path}'.");
        }

        return (int)info.NumberOfLinks;
    }

    private static string Extended(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length <= MaxPathWithoutPrefix || full.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return full;
        }

        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string lpszFileName, StringBuilder lpszVolumePathName, uint cchBufferLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    // FILETIME fields are two DWORDs (4-byte aligned), hence Pack = 4 when declared as long.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
