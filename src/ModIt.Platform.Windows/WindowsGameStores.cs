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

    public string? FindSteamApp(string appId)
    {
        if (!appId.All(char.IsAsciiDigit))
        {
            return null;
        }

        var steam = _steamRootOverride ?? Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (string.IsNullOrWhiteSpace(steam))
        {
            return null;
        }

        steam = Path.GetFullPath(steam);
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
}
