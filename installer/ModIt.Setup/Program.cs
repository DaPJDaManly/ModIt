using System.Diagnostics;
using System.Net.Http.Headers;

namespace ModIt.Setup;

/// <summary>
/// ModIt Setup. With no arguments: installs ModIt, or updates it to the newest release, then starts it.
///   --uninstall   removes ModIt (its data folder stays)
///   --quiet       asks nothing and doesn't start ModIt afterwards
///   --no-launch   doesn't start ModIt afterwards
/// </summary>
public static class Program
{
    private const string RelaunchedFlag = "--relaunched";

    public static async Task<int> Main(string[] args)
    {
        var uninstall = args.Contains("--uninstall");
        var quiet = args.Contains("--quiet");
        var launch = !quiet && !args.Contains("--no-launch");
        var install = Installation.ForCurrentUser();
        Console.Title = "ModIt Setup";
        Console.WriteLine("ModIt Setup");
        Console.WriteLine();

        // Started by ModIt to update it ("--wait-for <its process id>"): wait for it to close first.
        var waitIndex = Array.IndexOf(args, "--wait-for");
        if (waitIndex >= 0 && waitIndex + 1 < args.Length && int.TryParse(args[waitIndex + 1], out var pid))
        {
            WaitForExit(pid);
        }

        try
        {
            // Setup can't replace or delete the folder it's running from: run a copy from the temp folder instead.
            if (!args.Contains(RelaunchedFlag) && Environment.ProcessPath is { } self
                && self.StartsWith(install.InstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                var copy = Path.Combine(Path.GetTempPath(), $"ModIt-Setup-{Guid.NewGuid():N}.exe");
                File.Copy(self, copy);
                var start = new ProcessStartInfo(copy) { UseShellExecute = false };
                foreach (var arg in args.Append(RelaunchedFlag))
                {
                    start.ArgumentList.Add(arg);
                }

                Process.Start(start);
                return 0;
            }

            return uninstall ? Uninstall(install, quiet) : await InstallAsync(install, quiet, launch);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidDataException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Console.WriteLine();
            Console.WriteLine("Setup couldn't finish: " + ex.Message);
            Console.WriteLine("Nothing that was already installed has been changed. Check your internet connection and try again.");
            Pause(quiet);
            return 1;
        }
    }

    private static async Task<int> InstallAsync(Installation install, bool quiet, bool launch)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ModIt-Setup", "1.0"));
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        Console.WriteLine("Looking for the newest ModIt release…");
        var release = Releases.Newest(await http.GetStringAsync(Releases.ListUrl));
        if (release is null)
        {
            Console.WriteLine("No ModIt release is available to install yet.");
            Pause(quiet);
            return 1;
        }

        var installed = install.IsInstalled ? install.InstalledVersion() : null;
        Console.WriteLine(installed is null ? $"Installing ModIt {release.Tag}." : $"Updating ModIt {installed} to {release.Tag}.");
        Console.WriteLine($"Program folder: {install.InstallDir}");
        Console.WriteLine("Your modlists, library and settings are kept in their own folder and aren't changed.");
        Console.WriteLine();

        WaitUntilClosed(install, quiet);

        var temp = Path.Combine(Path.GetTempPath(), "ModIt-Setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var zip = Path.Combine(temp, release.ZipName);
            await DownloadAsync(http, release.ZipUrl, zip, release.ZipSize);
            Console.WriteLine("Checking the download…");
            var expected = Releases.ExpectedHash(await http.GetStringAsync(release.ShaUrl))
                           ?? throw new InvalidDataException("The release's checksum file is unreadable.");
            if (!string.Equals(Releases.HashOf(zip), expected, StringComparison.Ordinal))
            {
                throw new InvalidDataException("The download doesn't match the release's checksum (it may be damaged). Nothing was installed.");
            }

            Console.WriteLine("Installing…");
            var unpacked = install.Unpack(zip);
            install.Replace(unpacked);
            var setupCopy = install.KeepSetupCopy(Environment.ProcessPath!);
            install.Register(release.Tag.TrimStart('v'), setupCopy);
            Shortcuts.Create(install.StartMenuShortcut, install.ExePath);
            Shortcuts.Create(install.DesktopShortcut, install.ExePath);
        }
        finally
        {
            Installation.DeleteFolder(temp);
        }

        Console.WriteLine();
        Console.WriteLine($"ModIt {release.Tag} is installed. It's on the Start menu and the desktop.");
        Console.WriteLine("To update ModIt later, run this setup again. To remove it: Settings, Apps, Installed apps, ModIt.");
        if (launch)
        {
            Process.Start(new ProcessStartInfo(install.ExePath) { UseShellExecute = true, WorkingDirectory = install.InstallDir });
        }
        else
        {
            Pause(quiet);
        }

        return 0;
    }

    private static int Uninstall(Installation install, bool quiet)
    {
        if (!install.IsInstalled && !Directory.Exists(install.InstallDir))
        {
            Console.WriteLine("ModIt isn't installed for this user.");
            install.Remove(); // any leftover shortcuts or entries
            Pause(quiet);
            return 0;
        }

        Console.WriteLine($"This removes ModIt from {install.InstallDir}, its shortcuts and its Apps & features entry.");
        Console.WriteLine("Your modlists, library and settings stay (in %LOCALAPPDATA%\\ModIt); delete that folder too to remove everything.");
        Console.WriteLine("Mods ModIt deployed into games stay deployed: use Restore game folder in ModIt first to remove them.");
        if (!quiet)
        {
            Console.Write("Remove ModIt? Type Y and press Enter: ");
            if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Nothing was removed.");
                return 0;
            }
        }

        WaitUntilClosed(install, quiet);
        install.Remove();
        Console.WriteLine("ModIt has been removed.");
        Pause(quiet);
        return 0;
    }

    /// <summary>Waits (up to a minute) for the ModIt that started this update to close.</summary>
    private static void WaitForExit(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            Console.WriteLine("Waiting for ModIt to close…");
            process.WaitForExit(60_000);
        }
        catch (ArgumentException)
        {
            // already closed
        }
    }

    /// <summary>ModIt's files can't be replaced while it runs: asks the user to close it.</summary>
    private static void WaitUntilClosed(Installation install, bool quiet)
    {
        while (install.RunningCopies().Count > 0)
        {
            if (quiet)
            {
                throw new IOException("ModIt is running. Close it, then run setup again.");
            }

            Console.Write("ModIt is running. Close it, then press Enter to continue: ");
            Console.ReadLine();
        }
    }

    private static async Task DownloadAsync(HttpClient http, string url, string path, long expectedSize)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? expectedSize;
        if (total > Installation.MaxUnpackedBytes)
        {
            throw new InvalidDataException("The download is larger than a ModIt release can be.");
        }

        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = File.Create(path);
        var buffer = new byte[81920];
        long done = 0;
        var lastShown = -1;
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read));
            done += read;
            if (done > Installation.MaxUnpackedBytes)
            {
                throw new InvalidDataException("The download is larger than a ModIt release can be.");
            }

            var percent = total > 0 ? (int)(done * 100 / total) : -1;
            if (percent != lastShown)
            {
                lastShown = percent;
                Console.Write(percent >= 0 ? $"\rDownloading… {percent}% of {total / 1048576.0:N0} MB   " : $"\rDownloading… {done / 1048576.0:N0} MB   ");
            }
        }

        Console.WriteLine();
    }

    private static void Pause(bool quiet)
    {
        if (!quiet)
        {
            Console.WriteLine();
            Console.Write("Press Enter to close.");
            Console.ReadLine();
        }
    }
}

/// <summary>Start menu and desktop shortcuts (made by Windows' own shortcut object, through PowerShell).</summary>
public static class Shortcuts
{
    public static void Create(string shortcut, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcut)!);
        static string Quote(string s) => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";
        var script = $"$s = (New-Object -ComObject WScript.Shell).CreateShortcut({Quote(shortcut)}); $s.TargetPath = {Quote(target)}; " +
                     $"$s.WorkingDirectory = {Quote(Path.GetDirectoryName(target)!)}; $s.IconLocation = {Quote(target + ",0")}; $s.Description = 'ModIt mod manager'; $s.Save()";
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script })
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new IOException("Windows didn't make the shortcut.");
        process.WaitForExit(30_000);
        if (process.ExitCode != 0 || !File.Exists(shortcut))
        {
            throw new IOException($"Windows didn't make the shortcut {Path.GetFileName(shortcut)}.");
        }
    }
}
