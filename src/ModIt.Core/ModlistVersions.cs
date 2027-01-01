using System.Text;
using ModIt.Modlists;

namespace ModIt.Core;

/// <summary>
/// A shared modlist's version in ModIt, for whoever shared it and whoever imported it: everyone with the same version has
/// the same mods. <c>Changed</c>: this copy's mods were changed since.
/// </summary>
public sealed record ModlistVersion(FollowedModlist Shared, bool Changed)
{
    public string Text => $"Version {Shared.Version}{(Changed ? " · changed" : "")}";
}

public sealed partial class ModItApp
{
    /// <summary>The shared modlist a profile is a version of (shared from here, or imported); null when it's neither.</summary>
    public FollowedModlist? SharedVersionOf(string gameId, string profileName)
    {
        var uid = ResolveProfile(gameId, profileName).Uid;
        return VersionOf(ReadFollowed().GetValueOrDefault(uid), ReadShared().GetValueOrDefault(uid));
    }

    /// <summary>That version, and whether the profile's mods still are that version's.</summary>
    public ModlistVersion? ModlistVersionOf(string gameId, string profileName) =>
        SharedVersionOf(gameId, profileName) is { } shared ? new ModlistVersion(shared, IsChanged(ResolveProfile(gameId, profileName).Id, shared)) : null;

    /// <summary>What was shared from here, unless a friend's newer version of it is in since.</summary>
    private static FollowedModlist? VersionOf(FollowedModlist? followed, SharedModlist? shared) =>
        shared is null || (followed is not null && followed.Source == shared.Source && followed.PackageId == shared.PackageId && LooseVersion.Newer(followed.Version, shared.Version) is null)
            ? followed
            : new FollowedModlist(shared.Source, shared.PackageId, shared.Name, shared.Version);

    /// <summary>The same mods, at the same versions, on or off alike, and in the same order as the version has. What can't be told counts as the same.</summary>
    private bool IsChanged(long profileId, FollowedModlist shared)
    {
        var (listUid, revision) = shared is { ListUid: { } uid, Revision: { } r } ? (uid, r) : Library.GetProfileModlistLink(profileId) ?? default;
        if (listUid is null || Library.ListModlistRevisions(listUid).FirstOrDefault(x => x.Revision == revision) is not { } saved)
        {
            return false;
        }

        var version = ModlistFile.Parse(Encoding.UTF8.GetBytes(saved.Document)).Mods.OrderBy(m => m.Priority)
            .Select(m => (ModlistService.LocalName(m).ToUpperInvariant(), m.Version, m.Enabled));
        var now = Library.ListProfileMods(profileId).OrderBy(m => m.Priority).Select(m => (m.ModName.ToUpperInvariant(), m.Version, m.Enabled));
        return !version.SequenceEqual(now);
    }
}
