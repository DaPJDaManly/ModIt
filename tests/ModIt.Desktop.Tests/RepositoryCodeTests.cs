using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;
using Xunit;

namespace ModIt.Desktop.Tests;

/// <summary>Repository codes: one button copies a code, a friend clicks Paste code, confirms, and the repository is added.</summary>
public sealed class RepositoryCodeTests
{
    private const string GitHub = "modit.source.github";

    [Fact]
    public void Code_RoundTrips_IsFoundInAMessage_AndRejectsAlteredOrForeignText()
    {
        var code = RepositoryCode.Encode(GitHub, "example-owner/our-mods");
        Assert.StartsWith(RepositoryCode.Prefix, code, StringComparison.Ordinal);
        Assert.DoesNotContain(code[RepositoryCode.Prefix.Length..], c => c is 'I' or 'L' or 'O' or 'U' || char.IsLower(c));
        Assert.Equal((GitHub, "example-owner/our-mods"), RepositoryCode.Find(code));
        Assert.Equal((GitHub, "example-owner/our-mods"), RepositoryCode.Find($"hey! ModIt repository code for our mods:\r\n{code}\r\nsee you online"));

        // One character changed, or the end cut off: refused, never "close enough".
        var last = code[^1] == '0' ? '1' : '0';
        Assert.Null(RepositoryCode.Find(code[..^1] + last));
        Assert.Null(RepositoryCode.Find(code[..^3]));
        Assert.Null(RepositoryCode.Find(code.Replace("MODIT-R1-", "MODIT-R1-0", StringComparison.Ordinal)));
        Assert.Null(RepositoryCode.Find("example-owner/our-mods"));
        Assert.Null(RepositoryCode.Find("MODIT-R1-NOTAREALCODEATALL"));
        Assert.Null(RepositoryCode.Find(""));
        Assert.Null(RepositoryCode.Find(null));
    }

    [Fact]
    public async Task ShareCode_Copies_PasteCode_AddsAfterConfirming_AndReadsTheClipboardOnlyWhenClicked()
    {
        using var env = new DesktopTestEnv(withPlugins: true, withUploadSource: true);
        await env.Plugins!.SetSettingsAsync(GitHub, new Dictionary<string, string> { ["repositories"] = "alex/our-mods" });
        env.Dialogs.Clipboard = "a password someone copied";
        var page = new RepositoriesViewModel(env.Services);
        await page.LoadAsync();
        var provider = Assert.Single(page.Providers);
        Assert.Equal(0, env.Dialogs.ClipboardReads); // opening the page doesn't look at the clipboard

        // Owner: Share code copies a message with the code in it.
        await provider.ShareCodeCommand.ExecuteAsync(provider.Repositories.Single());
        Assert.Equal((GitHub, "alex/our-mods"), RepositoryCode.Find(env.Dialogs.CopiedText));
        Assert.Contains("Paste code", env.Dialogs.CopiedText, StringComparison.Ordinal);
        Assert.Equal(0, env.Dialogs.ClipboardReads);

        // Friend: nothing usable on the clipboard adds nothing (and asks nothing).
        await page.PasteCodeCommand.ExecuteAsync(null);
        Assert.Equal(1, env.Dialogs.ClipboardReads);
        Assert.Empty(env.Dialogs.ConfirmTitles);

        // A code for a kind of sharing that isn't turned on: refused.
        env.Dialogs.Clipboard = RepositoryCode.Encode("someone.else.storage", "sam/sam-mods");
        await page.PasteCodeCommand.ExecuteAsync(null);
        Assert.Empty(env.Dialogs.ConfirmTitles);

        // Declining the confirmation adds nothing; accepting adds it.
        env.Dialogs.Clipboard = "my code: " + RepositoryCode.Encode(GitHub, "sam/sam-mods");
        env.Dialogs.Confirms.Enqueue(false);
        await page.PasteCodeCommand.ExecuteAsync(null);
        Assert.Equal(["alex/our-mods"], provider.Repositories.Select(r => r.Name));
        env.Dialogs.Confirms.Enqueue(true);
        await page.PasteCodeCommand.ExecuteAsync(null);
        Assert.Equal(["Add sam/sam-mods?", "Add sam/sam-mods?"], env.Dialogs.ConfirmTitles);
        Assert.Equal(["alex/our-mods", "sam/sam-mods"], provider.Repositories.Select(r => r.Name));

        // The same code again: already there, nothing to confirm.
        await page.PasteCodeCommand.ExecuteAsync(null);
        Assert.Equal(2, env.Dialogs.ConfirmTitles.Count);
        Assert.Equal(["alex/our-mods", "sam/sam-mods"], provider.Repositories.Select(r => r.Name));
    }
}
