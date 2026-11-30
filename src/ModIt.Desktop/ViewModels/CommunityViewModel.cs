using CommunityToolkit.Mvvm.Input;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>One area of the community page: what it's for, whether it works today, and where to do it now.</summary>
public sealed record CommunityArea(string Title, string Description, string IconKey, bool Available, string? ActionText, string? NavigateTo)
{
    public string StatusText => Available ? "Available now" : "Planned";

    public bool HasAction => ActionText is not null;
}

/// <summary>
/// Community features, kept modular: each area is a self-contained card. Areas that work today (sharing modlists, group
/// mods, plugin packages) link to where they live; online-only areas are labelled as planned rather than faked.
/// </summary>
public sealed partial class CommunityViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Community";

    public IReadOnlyList<CommunityArea> Areas { get; } =
    [
        new("Shared modlists", "Share a whole modlist to your group's GitHub repository with Share Modlist on a game's page. Friends open Shared modlists there and get the exact same mods, verified file by file.",
            "IconModlists", true, "Open My Games", "games"),
        new("Your group's mods", "Upload mods, resource packs and other files you made to a GitHub repository; friends with ModIt browse and install them in one click.",
            "IconUpload", true, "Open Upload Files", "upload"),
        new("Community game integrations", "Plugins made by others add new games and mod sites. Install a signed .mitplugin package and review what it may do first.",
            "IconPlugins", true, "Open Plugins", "plugins"),
        new("Collections, ratings and reviews", "Browse curated modlists from other players, rate them and leave reviews. This needs optional online services, so it comes later; ModIt keeps working fully without them.",
            "IconCommunity", false, null, null),
    ];

    [RelayCommand]
    private void Open(CommunityArea area)
    {
        if (area.NavigateTo is { } key)
        {
            Services.Navigator.Navigate(key);
        }
    }
}
