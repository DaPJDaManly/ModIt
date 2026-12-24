using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ModIt.Platform.Windows;

/// <summary>Directory junctions: a folder that shows another folder's contents, with no copy and no special rights.</summary>
public sealed partial class WindowsPlatform
{
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint ReparseTagMountPoint = 0xA0000003;

    public bool TryCreateJunction(string linkPath, string targetDirectory, out string? failureReason)
    {
        var target = Path.GetFullPath(targetDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(target))
        {
            failureReason = "the folder to link to doesn't exist";
            return false;
        }

        if (Directory.Exists(linkPath) || File.Exists(linkPath))
        {
            failureReason = "something is already there";
            return false;
        }

        Directory.CreateDirectory(linkPath);
        using (var handle = CreateFileW(linkPath, GenericWrite, 0, IntPtr.Zero, OpenExisting, FlagBackupSemantics | FlagOpenReparsePoint, IntPtr.Zero))
        {
            if (!handle.IsInvalid)
            {
                // REPARSE_DATA_BUFFER for a mount point: tag, data length, reserved, then the substitute name
                // ("\??\" + path) and the print name (path), each null-terminated.
                var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
                var print = Encoding.Unicode.GetBytes(target);
                var pathBuffer = substitute.Length + 2 + print.Length + 2;
                var buffer = new byte[8 + 8 + pathBuffer];
                BitConverter.GetBytes(ReparseTagMountPoint).CopyTo(buffer, 0);
                BitConverter.GetBytes((ushort)(8 + pathBuffer)).CopyTo(buffer, 4);
                BitConverter.GetBytes((ushort)0).CopyTo(buffer, 8); // substitute name offset
                BitConverter.GetBytes((ushort)substitute.Length).CopyTo(buffer, 10);
                BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(buffer, 12); // print name offset
                BitConverter.GetBytes((ushort)print.Length).CopyTo(buffer, 14);
                substitute.CopyTo(buffer, 16);
                print.CopyTo(buffer, 16 + substitute.Length + 2);
                if (DeviceIoControl(handle, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                {
                    failureReason = null;
                    return true;
                }
            }

            failureReason = $"couldn't make the folder link (Win32 error {Marshal.GetLastPInvokeError()})";
        }

        Directory.Delete(linkPath);
        return false;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string fileName, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
