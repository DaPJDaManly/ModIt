using System.Runtime.Versioning;
using Microsoft.Win32;

namespace ModIt.Platform.Windows;

/// <summary>
/// Makes ModIt the program Windows opens a URL scheme with (e.g. a mod site's "download with a mod manager" links), for
/// the current user only (HKEY_CURRENT_USER\Software\Classes; no administrator rights). Only done when the user asks;
/// ModIt only removes a registration that is its own.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UrlSchemeRegistration(string classesKey = @"Software\Classes")
{
    /// <summary>The argument ModIt.exe is started with, followed by the link.</summary>
    public const string OpenLinkArgument = "--open-link";

    /// <summary>The command Windows runs for a link: this ModIt.exe, its data folder when not the default, then the link.</summary>
    public static string CommandFor(string exePath, string? home) =>
        $"\"{exePath}\"{(home is null ? "" : $" --home \"{home}\"")} {OpenLinkArgument} \"%1\"";

    /// <summary>The command another program registered for the scheme, or null when none is.</summary>
    public string? CurrentCommand(string scheme)
    {
        using var command = Registry.CurrentUser.OpenSubKey($@"{classesKey}\{Check(scheme)}\shell\open\command");
        return command?.GetValue(null) as string;
    }

    /// <summary>Whether this ModIt opens the scheme now.</summary>
    public bool IsRegistered(string scheme, string exePath, string? home) =>
        string.Equals(CurrentCommand(scheme), CommandFor(exePath, home), StringComparison.OrdinalIgnoreCase);

    /// <summary>Makes this ModIt open the scheme (replacing any other program's registration for it).</summary>
    public void Register(string scheme, string exePath, string? home, string description)
    {
        using var root = Registry.CurrentUser.CreateSubKey($@"{classesKey}\{Check(scheme)}");
        root.SetValue(null, $"URL:{description}");
        root.SetValue("URL Protocol", "");
        using (var icon = root.CreateSubKey("DefaultIcon"))
        {
            icon.SetValue(null, $"\"{exePath}\",0");
        }

        using var command = root.CreateSubKey(@"shell\open\command");
        command.SetValue(null, CommandFor(exePath, home));
    }

    /// <summary>Removes the scheme's registration, only when it is this ModIt's (another program's is left alone).</summary>
    public bool Unregister(string scheme, string exePath, string? home)
    {
        if (!IsRegistered(scheme, exePath, home))
        {
            return false;
        }

        Registry.CurrentUser.DeleteSubKeyTree($@"{classesKey}\{scheme}", throwOnMissingSubKey: false);
        return true;
    }

    private static string Check(string scheme) =>
        System.Text.RegularExpressions.Regex.IsMatch(scheme, "^[a-z][a-z0-9]{1,15}$") ? scheme : throw new ArgumentException($"'{scheme}' isn't a plain URL scheme.", nameof(scheme));

    /// <summary>The program in a registered command, for telling the user what they're replacing ("Vortex.exe").</summary>
    public static string? ProgramIn(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        var text = command.Trim();
        var exe = text.StartsWith('"') ? text[1..].Split('"')[0] : text.Split(' ')[0];
        var name = Path.GetFileName(exe);
        return name.Length is > 0 and <= 80 ? name : null;
    }
}
