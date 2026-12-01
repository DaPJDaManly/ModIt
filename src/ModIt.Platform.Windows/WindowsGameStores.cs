using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace ModIt.Platform.Windows;

/// <summary>Steam detection: SteamPath from the registry, libraries from libraryfolders.vdf, apps from appmanifest_*.acf.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsGameStores : IGameStoreLocator
{
    private readonly string? _steamRootOverride;

    public WindowsGameStores(string? steamRootOverride = null) => _steamRootOverride = steamRootOverride;

    private static readonly Dictionary<string, string[]> ArtworkNames = new(StringComparer.Ordinal)
    {
        ["header"] = ["library_header.jpg", "header.jpg"],
        ["hero"] = ["library_hero.jpg"],
        ["logo"] = ["logo.png"],
        ["capsule"] = ["library_600x900.jpg"],
    };

    private string? SteamRoot()
    {
        var steam = _steamRootOverride ?? Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        return string.IsNullOrWhiteSpace(steam) ? null : Path.GetFullPath(steam);
    }

    /// <summary>
    /// Steam's own image cache (appcache/librarycache/&lt;appid&gt;/…, sometimes one folder deeper). Read-only; if Steam
    /// hasn't cached an image, there simply is none.
    /// </summary>
    public string? FindArtwork(string appId, string kind)
    {
        if (!appId.All(char.IsAsciiDigit) || appId.Length == 0 || !ArtworkNames.TryGetValue(kind, out var names) || SteamRoot() is not { } steam)
        {
            return null;
        }

        var dir = Path.Combine(steam, "appcache", "librarycache", appId);
        if (!Directory.Exists(dir))
        {
            return null;
        }

        try
        {
            foreach (var name in names)
            {
                var direct = Path.Combine(dir, name);
                if (File.Exists(direct))
                {
                    return direct;
                }

                var nested = Directory.EnumerateDirectories(dir).Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
                if (nested is not null)
                {
                    return nested;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    public string? FindSteamApp(string appId)
    {
        if (!appId.All(char.IsAsciiDigit))
        {
            return null;
        }

        var steam = SteamRoot();
        if (steam is null)
        {
            return null;
        }
        var libraries = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            libraries.AddRange(SteamLibraryParser.ParseLibraryFolders(File.ReadAllText(vdf)));
        }

        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var manifest = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(manifest))
            {
                continue;
            }

            var dir = SteamLibraryParser.ParseInstallDir(File.ReadAllText(manifest));
            if (dir is null || dir.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(dir))
            {
                continue;
            }

            var full = Path.Combine(library, "steamapps", "common", dir);
            if (Directory.Exists(full))
            {
                return full;
            }
        }

        return null;
    }
}

[SupportedOSPlatform("windows")]
public sealed partial class WindowsUriLauncher : IUriLauncher
{
    private static readonly HashSet<string> AllowedSchemes = new(StringComparer.OrdinalIgnoreCase) { "steam", "https" };

    public void Open(Uri uri)
    {
        if (!AllowedSchemes.Contains(uri.Scheme))
        {
            throw new InvalidOperationException($"Opening '{uri.Scheme}:' links is not allowed.");
        }

        using var _ = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    public void Start(string program, IReadOnlyList<string> args, string? workingDirectory)
    {
        // Started like Explorer would: a separate program that inherits none of ModIt's open handles (plugin pipes).
        var info = new ProcessStartInfo(program)
        {
            UseShellExecute = true,
            WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(program)!,
            Arguments = string.Join(' ', args.Select(Quote)),
        };
        using var _ = Process.Start(info);
    }

    public int RunAndWait(string program, string commandLine, CancellationToken cancellationToken)
    {
        // Through the shell, so a setup program that needs administrator rights gets Windows' prompt.
        var info = new ProcessStartInfo(program)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(program)!,
            Arguments = commandLine,
        };
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{Path.GetFileName(program)} didn't start.");
        process.WaitForExitAsync(cancellationToken).GetAwaiter().GetResult();
        return process.ExitCode;
    }

    /// <summary>Quotes one argument the way the Windows C runtime splits a command line.</summary>
    internal static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0)
        {
            return arg;
        }

        var sb = new System.Text.StringBuilder("\"");
        var backslashes = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\')
            {
                backslashes++;
                continue;
            }

            sb.Append('\\', ch == '"' ? backslashes * 2 + 1 : backslashes);
            backslashes = 0;
            sb.Append(ch);
        }

        return sb.Append('\\', backslashes * 2).Append('"').ToString();
    }

    public IReadOnlyList<RunningProgram> ProgramsUnder(string folder)
    {
        var prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var windowed = VisibleWindowOwners();
        var result = new List<RunningProgram>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id <= 4 || ImagePath(process.Id) is not { } path || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    result.Add(new RunningProgram(process.Id, path, windowed.Contains(process.Id), process.TotalProcessorTime));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // exited meanwhile, or another user's process
                }
            }
        }

        return result;
    }

    public void End(RunningProgram program)
    {
        try
        {
            using var process = Process.GetProcessById(program.Id);
            if (string.Equals(ImagePath(program.Id), program.Path, StringComparison.OrdinalIgnoreCase))
            {
                process.Kill();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // already gone
        }
    }

    private static unsafe string? ImagePath(int processId)
    {
        var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = stackalloc char[1024];
            var size = 1024u;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Process ids that own a visible, titled top-level window (what a person sees on the taskbar).</summary>
    private static HashSet<int> VisibleWindowOwners()
    {
        var owners = new HashSet<int>();
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(owners);
        try
        {
            unsafe
            {
                EnumWindows(&OnWindow, System.Runtime.InteropServices.GCHandle.ToIntPtr(handle));
            }
        }
        finally
        {
            handle.Free();
        }

        return owners;
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static int OnWindow(IntPtr window, IntPtr state)
    {
        if (IsWindowVisible(window) && GetWindowTextLengthW(window) > 0)
        {
            GetWindowThreadProcessId(window, out var pid);
            ((HashSet<int>)System.Runtime.InteropServices.GCHandle.FromIntPtr(state).Target!).Add((int)pid);
        }

        return 1;
    }

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    private static partial IntPtr OpenProcess(uint access, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool inherit, uint processId);

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(IntPtr process, uint flags, char* buffer, ref uint size);

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static unsafe partial int EnumWindows(delegate* unmanaged<IntPtr, IntPtr, int> callback, IntPtr state);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr window);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(IntPtr window);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
