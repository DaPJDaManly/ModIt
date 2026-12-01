using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Tests;

/// <summary>Deleting a modlist from a game's page: once confirmed, its tile shows the deletion's progress until it's gone.</summary>
public sealed class ModlistDeletionTests
{
    [Fact]
    public Task DeletingAModlist_ShowsProgressOnItsTile_ThenRemovesIt() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv();
        env.Core.RegisterGame("g", "Game", GamesViewModel.FolderGamePluginId, new ModIt.Core.GameDefinition
        {
            Roots = new() { ["game"] = "" },
            DefaultInstallPlan = ModIt.Installation.InstallPlan.Everything("game"),
        });
        env.Core.AddInstallation("g", env.GameDir);
        env.Core.CreateProfile("g", "Keep");
        env.Core.CreateProfile("g", "Remove me");

        var page = new GameGroupViewModel(env.Services, GameGroupViewModel.SingleGamePrefix + "g");
        Ui.Wait(page.LoadAsync());
        var tile = page.Instances.Single(i => i.Name == "Remove me");
        Assert.False(tile.IsWorking);

        // Declined: nothing changes.
        env.Dialogs.Confirms.Enqueue(false);
        Ui.Wait(page.DeleteInstanceCommand.ExecuteAsync(tile));
        Assert.Contains(page.Instances, i => i.Name == "Remove me" && !i.IsWorking);

        // Confirmed: the tile shows the job at once (and can't be opened), then the list is read again without it.
        tile = page.Instances.Single(i => i.Name == "Remove me");
        env.Dialogs.Confirms.Enqueue(true);
        var deleting = page.DeleteInstanceCommand.ExecuteAsync(tile);
        var during = page.Instances.Single(i => i.Name == "Remove me");
        Assert.True(during is { IsDeleting: true, IsWorking: true, IsImporting: false });
        Assert.Same(during.Deleting, during.Working);
        Ui.Wait(deleting);
        Assert.Equal(["Keep"], page.Instances.Select(i => i.Name));
    });
}
