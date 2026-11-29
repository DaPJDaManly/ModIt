namespace ModIt.Platform;

/// <summary>
/// Resolves OS known folders. On Windows, <see cref="Environment.GetFolderPath(Environment.SpecialFolder)"/>
/// uses SHGetKnownFolderPath, so redirected folders (e.g. Documents moved into OneDrive) resolve correctly.
/// Never build these paths from %USERPROFILE% by string concatenation.
/// </summary>
public static class KnownFolders
{
    public static string LocalAppData =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);

    public static string Documents =>
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>Default ModIt data directory (overridable with the MODIT_HOME environment variable).</summary>
    public static string DefaultModItHome()
    {
        var overridden = Environment.GetEnvironmentVariable("MODIT_HOME");
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return Path.GetFullPath(overridden);
        }

        return Path.Combine(LocalAppData, "ModIt");
    }
}
