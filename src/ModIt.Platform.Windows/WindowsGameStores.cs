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
public sealed class WindowsUriLauncher : IUriLauncher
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
        var info = new ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(program)! };
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        using var _ = Process.Start(info);
    }
}
