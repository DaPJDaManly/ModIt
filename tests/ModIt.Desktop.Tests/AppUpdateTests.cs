using ModIt.Desktop.Services;
using ModIt.Setup;

namespace ModIt.Desktop.Tests;

/// <summary>ModIt's own updates: which release counts as newer, what's remembered, and which copies can update themselves.</summary>
public sealed class AppUpdateTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "modit-tests", "app-updates-" + Guid.NewGuid().ToString("N")[..10]);

    public void Dispose()
    {
        if (Directory.Exists(_home))
        {
            Directory.Delete(_home, recursive: true);
        }
    }

    private static string Release(string tag) => $$"""
        [{ "tag_name": "{{tag}}", "draft": false, "prerelease": true, "assets": [
            { "name": "ModIt-{{tag[1..]}}-win-x64.zip", "browser_download_url": "https://github.com/{{Releases.Repository}}/releases/download/{{tag}}/ModIt-{{tag[1..]}}-win-x64.zip", "size": 1 },
            { "name": "ModIt-{{tag[1..]}}-win-x64.zip.sha256", "browser_download_url": "https://github.com/{{Releases.Repository}}/releases/download/{{tag}}/ModIt-{{tag[1..]}}-win-x64.zip.sha256" } ] }]
        """;

    [Theory]
    [InlineData("v0.9.0-alpha", "0.8.0-alpha", true)]
    [InlineData("v0.8.0-alpha", "0.8.0-alpha", false)] // the same version
    [InlineData("v0.7.2-alpha", "0.8.0-alpha", false)] // older
    [InlineData("v0.10.0-alpha", "0.9.0-alpha", true)] // by number, not as text
    public void OnlyANewerRelease_IsOffered(string tag, string current, bool offered) =>
        Assert.Equal(offered, AppUpdates.NewerThan(Release(tag), current) is not null);

    [Fact]
    public void NoReleases_MeansNothingToOffer() => Assert.Null(AppUpdates.NewerThan("[]", "0.8.0-alpha"));

    [Fact]
    public void ThePreferences_DefaultToCheckingAtStart_AndRememberASkippedVersion()
    {
        Directory.CreateDirectory(_home);
        Assert.Equal(new UpdatePreferences(true, null), AppUpdates.Preferences(_home));

        AppUpdates.Save(_home, new UpdatePreferences(CheckAtStart: false, Skipped: "v0.9.0-alpha"));
        Assert.Equal(new UpdatePreferences(false, "v0.9.0-alpha"), AppUpdates.Preferences(_home));

        File.WriteAllText(Path.Combine(_home, "app-updates.json"), "not json");
        Assert.Equal(new UpdatePreferences(), AppUpdates.Preferences(_home)); // a damaged file means the defaults
    }

    [Fact]
    public void OnlyTheCopyModItSetupInstalled_UpdatesItself()
    {
        Assert.Null(AppUpdates.InstalledSetup(Path.Combine(_home, "portable", "ModIt.exe"))); // a zip or a build
        Assert.Null(AppUpdates.InstalledSetup(Path.Combine(Path.GetTempPath(), "ModIt.exe")));
    }
}
