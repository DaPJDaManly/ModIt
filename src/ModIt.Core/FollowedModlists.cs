using System.Text.Json;
using ModIt.Installation;
using ModIt.Modlists;

namespace ModIt.Core;

/// <summary>A modlist imported from a shared one (e.g. Community Modlists), followed so its updates can be offered.</summary>
public sealed record FollowedModlist(string Source, string PackageId, string Name, string Version)
{
    /// <summary>The saved list this version is, to tell whether the modlist was changed since (see ModlistVersions).</summary>
    public string? ListUid { get; init; }

    public int? Revision { get; init; }
}

/// <summary>A followed modlist whose shared version is newer than the one the profile was made from.</summary>
public sealed record ModlistUpdate(string GameId, string ProfileName, FollowedModlist Followed, string NewVersion);

public sealed partial class ModItApp
{
    private string FollowedFile => Path.Combine(Paths.Home, "followed-modlists.json");

    private Dictionary<string, FollowedModlist> ReadFollowed()
    {
        try
        {
            return File.Exists(FollowedFile)
                ? new Dictionary<string, FollowedModlist>(JsonSerializer.Deserialize<Dictionary<string, FollowedModlist>>(File.ReadAllText(FollowedFile)) ?? [], StringComparer.Ordinal)
                : new Dictionary<string, FollowedModlist>(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new Dictionary<string, FollowedModlist>(StringComparer.Ordinal);
        }
    }

    private void SaveFollowed(Dictionary<string, FollowedModlist> all)
    {
        var temp = FollowedFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(all));
        File.Move(temp, FollowedFile, overwrite: true);
    }

    /// <summary>Remembers that a profile was made from a shared modlist, at this version (replacing what was remembered).</summary>
    public void Follow(string gameId, string profileName, FollowedModlist followed)
    {
        var all = ReadFollowed();
        var profile = ResolveProfile(gameId, profileName);
        var list = Library.GetProfileModlistLink(profile.Id);
        all[profile.Uid] = followed with { ListUid = list?.ListUid, Revision = list?.Revision };
        SaveFollowed(all);
    }

    /// <summary>The shared modlist a profile follows, if any.</summary>
    public FollowedModlist? FollowedBy(string gameId, string profileName) =>
        ReadFollowed().GetValueOrDefault(ResolveProfile(gameId, profileName).Uid);

    /// <summary>
    /// Followed modlists, and ones shared from here (a friend may have updated those), of one game or all, whose shared version is newer than the one their profile has: one search
    /// per source and game. A source that can't be reached is skipped.
    /// </summary>
    public IReadOnlyList<ModlistUpdate> ModlistUpdates(string? gameId = null, bool fresh = false, CancellationToken cancellationToken = default)
    {
        var updates = new List<ModlistUpdate>();
        var followed = new List<(string GameId, string GameKey, string Profile, FollowedModlist Followed)>();
        var (imported, sharedFromHere) = (ReadFollowed(), ReadShared());
        foreach (var uid in imported.Keys.Union(sharedFromHere.Keys))
        {
            var f = VersionOf(imported.GetValueOrDefault(uid), sharedFromHere.GetValueOrDefault(uid))!;
            if (Library.FindProfileByUid(uid) is not { } profile)
            {
                continue; // the profile was deleted
            }

            var installation = Library.ListGames().SelectMany(g => Library.ListInstallations(g.Id).Select(i => (Game: g, Installation: i)))
                .FirstOrDefault(x => x.Installation.Id == profile.InstallationId);
            if (installation.Game is not { } game || (gameId is not null && game.GameId != gameId) || GameKey(game.GameId) is not { } key)
            {
                continue;
            }

            followed.Add((game.GameId, key, profile.Name, f));
        }

        foreach (var group in followed.GroupBy(x => (x.Followed.Source, x.GameKey)))
        {
            IReadOnlyList<SourcePackage> shared;
            try
            {
                var context = new Dictionary<string, string> { ["contentType"] = "modlist" };
                shared = Sources.Search(group.Key.Source, group.Key.GameKey, "", 200, cancellationToken, fresh ? ModSourcesExtensions.Fresh(context) : context);
            }
            catch (ModItException)
            {
                continue;
            }

            foreach (var x in group)
            {
                if (shared.FirstOrDefault(p => p.PackageId == x.Followed.PackageId) is { } package
                    && LooseVersion.Newer(x.Followed.Version, package.LatestVersion) is { } newer)
                {
                    updates.Add(new ModlistUpdate(x.GameId, x.Profile, x.Followed, newer));
                }
            }
        }

        return updates;
    }

    /// <summary>
    /// Downloads the newer version of a followed modlist and brings its profile in line with it, in place (see
    /// ModlistService.Update); remembers the new version when every mod is in.
    /// </summary>
    public ModlistImportResult UpdateFollowedModlist(ModlistUpdate update, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var gameKey = GameKey(update.GameId) ?? throw new ModItException("This game has no mod sources.");
        var dir = Path.Combine(Paths.TempDir, "shared-" + Storage.Ids.New());
        Directory.CreateDirectory(dir);
        try
        {
            var release = Sources.Resolve(update.Followed.Source, gameKey, update.Followed.PackageId, update.NewVersion, cancellationToken);
            var file = Sources.Download(update.Followed.Source, gameKey, release, dir, progress, cancellationToken);
            var list = ModlistFile.Read(file);
            if (list.Game.Id != gameKey)
            {
                throw new ModItException($"The new version of \"{update.Followed.Name}\" is for another game.");
            }

            var preview = Modlists.Preview(list) with { TargetGameId = update.GameId, GameProblem = null };
            var result = Modlists.Update(preview, update.ProfileName, progress, cancellationToken);
            if (result.Complete)
            {
                Follow(update.GameId, update.ProfileName, update.Followed with { Version = release.Version });
            }

            return result;
        }
        finally
        {
            ContentStore.DeleteDirectoryPublic(dir);
        }
    }
}
