using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Win32;

namespace ModIt.Setup;

/// <summary>
/// Where ModIt goes and what Setup adds to Windows. Everything is per user: no administrator rights. ModIt's own data
/// (%LOCALAPPDATA%\ModIt: modlists, library, settings) is a different folder and is never touched.
/// </summary>
public sealed record Installation(string InstallDir, string StartMenuDir, string DesktopDir, string UninstallKey, string ClassesKey)
{
    public const string ExeName = "ModIt.exe";
    public const string SetupCopyName = "ModIt Setup.exe";
    public const long MaxUnpackedBytes = 2L * 1024 * 1024 * 1024;
    public const int MaxEntries = 20_000;

    public static Installation ForCurrentUser() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ModIt"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs)),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ModIt",
        @"Software\Classes");

    public string ExePath => Path.Combine(InstallDir, ExeName);

    public string StartMenuShortcut => Path.Combine(StartMenuDir, "ModIt.lnk");

    public string DesktopShortcut => Path.Combine(DesktopDir, "ModIt.lnk");

    public bool IsInstalled => File.Exists(ExePath);

    public string? InstalledVersion() => ReadValue("DisplayVersion");

    /// <summary>
    /// Unpacks the app zip next to the install folder and checks it: no file outside it (the zip library refuses those),
    /// at most 20,000 files and 2 GiB, and ModIt.exe at the top. Returns the unpacked folder.
    /// </summary>
    public string Unpack(string zipPath)
    {
        var parent = Path.GetDirectoryName(InstallDir)!;
        Directory.CreateDirectory(parent);
        var target = InstallDir + ".new";
        DeleteFolder(target);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            if (zip.Entries.Count > MaxEntries || zip.Entries.Sum(e => e.Length) > MaxUnpackedBytes)
            {
                throw new InvalidDataException("The download is larger than a ModIt release can be.");
            }
        }

        ZipFile.ExtractToDirectory(zipPath, target);
        if (!File.Exists(Path.Combine(target, ExeName)))
        {
            DeleteFolder(target);
            throw new InvalidDataException("The download doesn't contain ModIt.exe.");
        }

        return target;
    }

    /// <summary>
    /// Puts the unpacked release in place of the installed one. The old one is kept until the new one is in place, and
    /// put back if that fails.
    /// </summary>
    public void Replace(string unpacked)
    {
        var old = InstallDir + ".old";
        DeleteFolder(old);
        var hadOld = Directory.Exists(InstallDir);
        if (hadOld)
        {
            Directory.Move(InstallDir, old);
        }

        try
        {
            Directory.Move(unpacked, InstallDir);
        }
        catch
        {
            if (hadOld && !Directory.Exists(InstallDir))
            {
                Directory.Move(old, InstallDir);
            }

            throw;
        }

        DeleteFolder(old);
    }

    /// <summary>Keeps a copy of Setup with the app, for updating and uninstalling from Apps &amp; features.</summary>
    public string KeepSetupCopy(string setupPath)
    {
        var copy = Path.Combine(InstallDir, SetupCopyName);
        if (!string.Equals(Path.GetFullPath(setupPath), Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(setupPath, copy, overwrite: true);
        }

        return copy;
    }

    /// <summary>The entry in Settings, Apps &amp; features (Add or remove programs), for the current user.</summary>
    public void Register(string version, string setupCopy)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "ModIt");
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", "ModIt contributors");
        key.SetValue("DisplayIcon", ExePath);
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{setupCopy}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{setupCopy}\" --uninstall --quiet");
        key.SetValue("ModifyPath", $"\"{setupCopy}\"");
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, FolderSize(InstallDir) / 1024), RegistryValueKind.DWord);
    }

    /// <summary>
    /// Removes ModIt: shortcuts, the Apps &amp; features entry, download-link registrations that open this ModIt, and the
    /// program folder. ModIt's data folder stays.
    /// </summary>
    public void Remove()
    {
        foreach (var shortcut in new[] { StartMenuShortcut, DesktopShortcut })
        {
            if (File.Exists(shortcut))
            {
                File.Delete(shortcut);
            }
        }

        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        RemoveLinkHandlers();
        DeleteFolder(InstallDir);
        DeleteFolder(InstallDir + ".old");
        DeleteFolder(InstallDir + ".new");
    }

    /// <summary>Link schemes (e.g. a mod site's download links) ModIt registered to open with this copy: only those are removed.</summary>
    private void RemoveLinkHandlers()
    {
        using var classes = Registry.CurrentUser.OpenSubKey(ClassesKey, writable: true);
        if (classes is null)
        {
            return;
        }

        foreach (var scheme in classes.GetSubKeyNames())
        {
            using var command = classes.OpenSubKey(scheme + @"\shell\open\command");
            if (command?.GetValue(null) is string line && line.Contains(ExePath, StringComparison.OrdinalIgnoreCase))
            {
                classes.DeleteSubKeyTree(scheme, throwOnMissingSubKey: false);
            }
        }
    }

    /// <summary>Copies of ModIt.exe from this install folder that are running now.</summary>
    public IReadOnlyList<Process> RunningCopies()
    {
        var running = new List<Process>();
        foreach (var process in Process.GetProcessesByName("ModIt"))
        {
            try
            {
                if (process.MainModule?.FileName is { } file && file.StartsWith(InstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    running.Add(process);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // another user's or an exited process
            }
        }

        return running;
    }

    private string? ReadValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        return key?.GetValue(name) as string;
    }

    private static long FolderSize(string folder) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    public static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(folder, recursive: true);
    }
}
