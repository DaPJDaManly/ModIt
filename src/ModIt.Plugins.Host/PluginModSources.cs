using System.Text.Json;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

/// <summary>Adapts sandboxed source plugins to the core's <see cref="IModSources"/> seam.</summary>
public sealed class PluginModSources(PluginManager manager) : IModSources
{
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(120); // first search may build the index
    private volatile IReadOnlyList<ModSourceInfo> _sources = [];

    public IReadOnlyList<ModSourceInfo> All => _sources;

    /// <summary>Asks every enabled source plugin which games it serves.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<ModSourceInfo>();
        foreach (var plugin in manager.List().Where(p => p.Kind == "source" && p.Enabled && p.Problems.Count == 0))
        {
            try
            {
                var node = await manager.RequestAsync(plugin.Id, Methods.SourceDescribe, null, cancellationToken: cancellationToken).ConfigureAwait(false);
                var described = ProtocolJson.Read<SourceDescribeResult>(node);

                // A source that installs only with a saved credential (e.g. an API key) is browse-only until it's saved.
                var needed = described?.InstallsNeed is { } key ? plugin.Settings.FirstOrDefault(s => s.Secret && s.Key == key) : null;
                var missing = needed is not null && !manager.HasSecret(plugin.Id, needed.Key);
                foreach (var g in described?.Games ?? [])
                {
                    result.Add(new ModSourceInfo(plugin.Id, described!.DisplayName, g.GameKey)
                    {
                        ProfileImportLabel = described.ProfileImport?.Label is { Length: > 0 and <= 120 } label ? label : null,
                        ProfileImportPatterns = described.ProfileImport?.FilePatterns.Where(p => p.Length <= 40 && !p.Contains('/') && !p.Contains('\\')).Take(8).ToList() ?? [],
                        CanPublish = described.CanPublish,
                        ContentTypes = described.ContentTypes.Where(t => System.Text.RegularExpressions.Regex.IsMatch(t, "^[a-z][a-z0-9-]{0,23}$")).Take(10).DefaultIfEmpty("mod").ToList(),
                        BrowseOptions = described.BrowseOptions.Where(o => described.ContentTypes.Contains(o.Key)).Take(10)
                            .ToDictionary(o => o.Key, o => new BrowseOptions(Choices(o.Value.Sorts), Choices(o.Value.Tags)) { Filters = Filters(o.Value.Filters) }),
                        BrowseOnly = described.BrowseOnly || missing,
                        ListsFiles = described.ListsFiles,
                        MissingSetting = missing && !described.BrowseOnly ? needed!.Label : null,
                        LinkSchemes = described.LinkSchemes.Where(IsSafeScheme).Take(4).ToList(),
                    });
                }
            }
            catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException)
            {
            }
        }

        _sources = result;
    }

    /// <summary>Sort orders or tags as a plugin named them: plain ids and short readable labels only.</summary>
    private static List<BrowseChoice> Choices(IReadOnlyList<BrowseChoiceDto>? choices) =>
        (choices ?? []).Where(c => System.Text.RegularExpressions.Regex.IsMatch(c.Id, "^[a-z0-9][a-z0-9_-]{0,39}$") && c.Label is { Length: > 0 and <= 40 } && !c.Label.Any(char.IsControl))
            .DistinctBy(c => c.Id).Take(40).Select(c => new BrowseChoice(c.Id, c.Label)).ToList();

    private static List<BrowseFilter> Filters(IReadOnlyList<BrowseFilterDto>? filters) =>
        (filters ?? []).Where(f => System.Text.RegularExpressions.Regex.IsMatch(f.Id, "^[a-z0-9][a-z0-9_-]{0,39}$") && BrowseFilter.Kinds.Contains(f.Kind) && f.Label is { Length: > 0 and <= 40 } && !f.Label.Any(char.IsControl))
            .DistinctBy(f => f.Id).Take(20)
            .Select(f => new BrowseFilter(f.Id, f.Label, f.Kind) { Unit = f.Unit is { Length: <= 10 } ? f.Unit : null, Hint = f.Hint is { Length: <= 120 } ? f.Hint : null, Adult = f.Adult }).ToList();

    /// <summary>
    /// A link scheme a source may claim: 2–16 lowercase letters or digits, starting with a letter, and never one of the
    /// web's or Windows' own schemes.
    /// </summary>
    public static bool IsSafeScheme(string scheme) =>
        System.Text.RegularExpressions.Regex.IsMatch(scheme, "^[a-z][a-z0-9]{1,15}$") &&
        scheme is not ("http" or "https" or "file" or "ftp" or "mailto" or "javascript" or "data" or "ms" or "search" or "shell" or "steam" or "modit");

    /// <summary>
    /// Reads a download link with the enabled source that claims its scheme. The source must still serve the game it
    /// names and be able to install; what it returns is checked before anyone sees it.
    /// </summary>
    public SourceLink OpenLink(string url, CancellationToken cancellationToken)
    {
        if (url.Length is 0 or > 2048 || url.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new ModItException("That link isn't one ModIt can open.");
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        var source = _sources.FirstOrDefault(s => s.LinkSchemes.Contains(scheme) && manager.IsUsable(s.PluginId))
                     ?? throw new ModItException($"No mod source in ModIt opens {scheme}:// links. Check that its plugin is turned on.");
        if (source.MissingSetting is { } setting)
        {
            throw new ModItException($"To install from {source.DisplayName}, save your {setting} for {source.DisplayName} on the Plugins page first.");
        }

        RequireInstallable(source.PluginId);
        var link = Call<SourceLinkDto>(source.PluginId, Methods.SourceOpenLink, new SourceOpenLinkParams(url), SearchTimeout, cancellationToken);
        var served = _sources.Where(s => s.PluginId == source.PluginId).Select(s => s.GameKey).ToHashSet(StringComparer.Ordinal);
        static bool Plain(string? text, int max) => text is { Length: > 0 } && text.Length <= max && !text.Any(char.IsControl);
        if (!served.Contains(link.GameKey) || !Plain(link.PackageId, 120) || !Plain(link.Version, 100) || !Plain(link.Name, 200) ||
            (link.Label is not null && !Plain(link.Label, 200)))
        {
            throw new ModItException($"{source.DisplayName} couldn't read that link.");
        }

        var context = (link.Context ?? new Dictionary<string, string>())
            .Where(c => System.Text.RegularExpressions.Regex.IsMatch(c.Key, "^[A-Za-z][A-Za-z0-9]{0,31}$") && Plain(c.Value, 200))
            .Take(8).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        manager.Audit.Record(source.PluginId, "link", "opened", $"{scheme}:// → {link.PackageId} {link.Version}");
        return new SourceLink(source.PluginId, source.DisplayName, link.GameKey, link.PackageId, link.Version, link.Name) { Label = link.Label, Context = context };
    }

    /// <summary>A browse-only source lists mods but never installs them, whatever a caller asks.</summary>
    private void RequireInstallable(string sourcePluginId)
    {
        if (_sources.Any(s => s.PluginId == sourcePluginId && s.BrowseOnly))
        {
            throw new ModItException("This mod site is browse-only in ModIt: open the mod's page to download it from the site.");
        }
    }

    public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) =>
        _sources.Where(s => (s.GameKey == gameKey || s.GameKey == "*") && manager.IsUsable(s.PluginId)).ToList();

    public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
    {
        return SearchPage(sourcePluginId, gameKey, query, limit, cancellationToken, context).Packages;
    }

    public SourceSearchPage SearchPage(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
    {
        // ModIt asks for a refresh with the context key "modit.fresh"; the plugin gets it as Fresh, not as a search setting.
        var fresh = context?.ContainsKey(ModSourcesExtensions.FreshKey) == true;
        var settings = fresh ? context!.Where(e => e.Key != ModSourcesExtensions.FreshKey).ToDictionary() : context;
        var result = Call<SourceSearchResult>(sourcePluginId, Methods.SourceSearch,
            new SourceSearchParams(gameKey, query, Math.Clamp(limit, 1, 200)) { Context = settings, Fresh = fresh }, SearchTimeout, cancellationToken);
        return new SourceSearchPage(result.Packages.Take(200).Select(ToPackage).ToList(), Categories(result.Categories), result.Total is >= 0 ? result.Total : null)
        {
            FilterChoices = result.FilterChoices.Take(20).ToDictionary(c => c.Key, c => (IReadOnlyList<BrowseChoice>)Categories(c.Value, 300), StringComparer.Ordinal),
        };
    }

    /// <summary>Categories as a plugin named them: ids and labels the site uses (spaces, commas, slashes allowed), kept short and printable.</summary>
    private static List<BrowseChoice> Categories(IReadOnlyList<BrowseChoiceDto>? choices, int most = 200) =>
        (choices ?? []).Where(c => c.Id is { Length: > 0 and <= 80 } && !c.Id.Any(char.IsControl) && c.Label is { Length: > 0 and <= 60 } && !c.Label.Any(char.IsControl))
            .DistinctBy(c => c.Id).Take(most).Select(c => new BrowseChoice(c.Id, c.Label)).ToList();

    /// <summary>Details of packages by id (e.g. installed mods), at most 100 per call; empty if the source can't list them.</summary>
    public IReadOnlyList<SourcePackage> Packages(string sourcePluginId, string gameKey, IReadOnlyList<string> packageIds, CancellationToken cancellationToken) =>
        Packages(sourcePluginId, gameKey, packageIds, cancellationToken, fresh: false);

    public IReadOnlyList<SourcePackage> Packages(string sourcePluginId, string gameKey, IReadOnlyList<string> packageIds, CancellationToken cancellationToken, bool fresh)
    {
        if (packageIds.Count == 0)
        {
            return [];
        }

        try
        {
            return Call<SourcePackagesResult>(sourcePluginId, Methods.SourcePackages,
                    new SourcePackagesParams(gameKey, packageIds.Take(100).ToList()) { Fresh = fresh }, SearchTimeout, cancellationToken)
                .Packages.Take(100).Select(ToPackage).ToList();
        }
        catch (ModItException)
        {
            return [];
        }
    }

    private static SourcePackage ToPackage(SourcePackageDto p) => new(p.PackageId, p.Name, p.Owner, p.Summary, p.LatestVersion, p.Downloads, p.Categories, p.Deprecated, p.Nsfw, p.WebsiteUrl)
    {
        IconUrl = HttpsUrl(p.IconUrl),
        Images = p.Images.Select(HttpsUrl).OfType<string>().Distinct().Take(20).ToList(),
        Endorsements = p.Endorsements is >= 0 ? p.Endorsements : null,
        Updated = p.Updated,
        Requirements = p.Requirements?
            .Where(r => r is not null && r.Name is { Length: > 0 and <= 200 })
            .Select(r => new ModRequirement(r.Name, r.PackageId is { Length: > 0 and <= 200 } id ? id : null, HttpsUrl(r.Url), r.Notes is { Length: > 0 } n ? (n.Length > 500 ? n[..500] + "…" : n) : null) { Over = r.Over })
            .Take(50).ToList(),
    };

    private static string? HttpsUrl(string? url) =>
        url is { Length: <= 1000 } && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.AbsoluteUri : null;

    private const long MaxImageBytes = 12L * 1024 * 1024;

    /// <summary>
    /// Downloads a picture a source listed, only from the source's own allowed sites, up to 12 MiB, and keeps it only if
    /// its bytes are a PNG, JPEG, GIF, WebP or BMP image. Cached by URL in the plugin data folder.
    /// </summary>
    public string? Image(string sourcePluginId, string url, CancellationToken cancellationToken)
    {
        if (HttpsUrl(url) is not { } safe || manager.NetScope(sourcePluginId) is not { Count: > 0 } scope || !ManifestValidator.HostInScope(new Uri(safe), scope))
        {
            return null;
        }

        var cache = Path.Combine(manager.Options.DataRoot, ".image-cache");
        var key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(safe)));
        var existing = Directory.Exists(cache)
            ? Directory.GetFiles(cache, key + ".*").FirstOrDefault(f => Path.GetExtension(f) is ".png" or ".jpg" or ".gif" or ".webp" or ".bmp")
            : null;
        if (existing is not null)
        {
            return existing;
        }

        Directory.CreateDirectory(cache);
        var temp = Path.Combine(cache, key + ".download");
        try
        {
            manager.Http.DownloadAsync(safe, scope, temp, MaxImageBytes, null, cancellationToken).GetAwaiter().GetResult();
            var extension = ImageExtension(temp);
            if (extension is null)
            {
                return null;
            }

            var target = Path.Combine(cache, key + extension);
            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is HttpRequestException or NetworkDeniedException or IOException or TaskCanceledException)
        {
            return null;
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>The file's real image type from its first bytes, or null if it isn't a picture ModIt shows.</summary>
    internal static string? ImageExtension(string path)
    {
        Span<byte> head = stackalloc byte[12];
        using var stream = File.OpenRead(path);
        var n = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        head = head[..n];
        return head switch
        {
            [0x89, 0x50, 0x4E, 0x47, ..] => ".png",
            [0xFF, 0xD8, 0xFF, ..] => ".jpg",
            [0x47, 0x49, 0x46, 0x38, ..] => ".gif",
            [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50] => ".webp",
            [0x42, 0x4D, ..] => ".bmp",
            _ => null,
        };
    }

    public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
    {
        RequireInstallable(sourcePluginId);
        var r = Call<SourceReleaseDto>(sourcePluginId, Methods.SourceResolve, new SourceResolveParams(gameKey, packageId, version) { Context = context }, SearchTimeout, cancellationToken);
        return new PackageRelease(r.PackageId, r.Version, r.Dependencies.Select(d => new PackageDependency(d.PackageId, d.Version) { Source = d.Source }).ToList(), r.FileSize) { FileType = r.FileType is { } t && System.Text.RegularExpressions.Regex.IsMatch(t, "^[a-z][a-z0-9-]{0,23}$") ? t : null, Fits = r.Fits };
    }

    public IReadOnlyList<SourceVersion> Versions(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
    {
        RequireInstallable(sourcePluginId);
        var r = Call<SourceVersionsResult>(sourcePluginId, Methods.SourceVersions, new SourceVersionsParams(gameKey, packageId) { Context = context }, SearchTimeout, cancellationToken);
        static string? Label(string? text) => text is { Length: > 0 and <= 200 } && !text.Any(char.IsControl) ? text : null;
        return r.Versions.Select((v, i) => new SourceVersion(v, i < r.Files.Count ? HttpsUrl(r.Files[i]) : null) { Label = i < r.Labels.Count ? Label(r.Labels[i]) : null })
            .Where(v => v.Version.Length is > 0 and <= 100).Take(50).ToList();
    }

    /// <summary>
    /// Every file on a package's page. Only looks: it works for browse-only sources too, and installing one goes through
    /// Resolve and Download like any other version.
    /// </summary>
    public IReadOnlyList<SiteFile> Files(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken)
    {
        var r = Call<SourceFilesResult>(sourcePluginId, Methods.SourceFiles, new SourceFilesParams(gameKey, packageId), SearchTimeout, cancellationToken);
        static bool Plain(string? text, int max) => text is { Length: > 0 } && text.Length <= max && !text.Any(char.IsControl);
        return r.Files.Where(f => f is not null && Plain(f.PackageId, 120) && Plain(f.Version, 100) && Plain(f.Name, 200) && Plain(f.Category, 60))
            .Take(300)
            .Select(f =>
            {
                var separate = Plain(f.SeparateId, 120) ? f.SeparateId : null;
                return new SiteFile(f.PackageId, f.Version, f.Name, f.Category)
                {
                    SeparateId = separate,
                    Separate = f.Separate && separate is not null,
                    DisplayVersion = Plain(f.DisplayVersion, 100) ? f.DisplayVersion : null,
                    Size = f.Size is > 0 ? f.Size : null,
                    Uploaded = f.Uploaded,
                    Description = f.Description is { Length: > 0 } d ? (d.Length > 500 ? d[..500] + "…" : d) : null,
                    PageUrl = HttpsUrl(f.PageUrl),
                };
            }).ToList();
    }

    /// <summary>
    /// Reads small named files from inside an archive on the source's own site, by range requests, within the source's
    /// allowed hosts (each redirect too). Entries over 256 KiB are skipped.
    /// </summary>
    public IReadOnlyDictionary<string, string>? PeekArchive(string sourcePluginId, string url, IReadOnlyCollection<string> entries, CancellationToken cancellationToken, string? nestedHint = null)
    {
        var scope = manager.NetScope(sourcePluginId);
        if (scope.Count == 0 || HttpsUrl(url) is null || entries.Count is 0 or > 8)
        {
            return null;
        }

        try
        {
            var found = RemoteZip.ReadEntriesAsync(manager.Http, new Uri(url), scope, entries, 256 * 1024, cancellationToken, nestedHint).GetAwaiter().GetResult();
            manager.Audit.Record(sourcePluginId, "peek", found is null ? "unreadable" : "allowed", new Uri(url).Host);
            return found;
        }
        catch (Exception ex) when (ex is HttpRequestException or NetworkDeniedException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            manager.Audit.Record(sourcePluginId, "peek", "failed", ex.Message);
            return null;
        }
    }

    public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
    {
        RequireInstallable(sourcePluginId);
        var ticket = Call<DownloadTicket>(sourcePluginId, Methods.SourceDownload, new SourceDownloadParams(gameKey, release.PackageId, release.Version) { Context = context }, TimeSpan.FromSeconds(30), cancellationToken);
        var scope = manager.NetScope(sourcePluginId);
        if (scope.Count == 0)
        {
            throw new ModItException($"The mod source '{sourcePluginId}' isn't allowed to download (no network permission).");
        }

        // The host performs the download; the plugin only says from where. File name is ours, not the plugin's.
        var safeName = string.Concat(Path.GetFileName(ticket.FileName).Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+' ? c : '_'));
        var path = Path.Combine(targetDirectory, string.IsNullOrEmpty(safeName) ? "download.zip" : safeName);
        var limit = Math.Min(manager.Options.MaxDownloadBytes, (ticket.ExpectedSize ?? release.FileSize ?? manager.Options.MaxDownloadBytes) * 2 + 1024 * 1024);
        try
        {
            var (bytes, _) = manager.Http.DownloadAsync(ticket.Url, scope, path, limit,
                    progress is null ? null : new Progress<(long Done, long? Total)>(p => progress.Report(new JobProgress("download", p.Done, p.Total ?? 0, release.PackageId))),
                    cancellationToken)
                .GetAwaiter().GetResult(); // runs on a background job thread
            if (ticket.ExpectedSize is long expected && expected > 0 && bytes != expected)
            {
                File.Delete(path);
                throw new ModItException($"Download of {release.PackageId} {release.Version} was {bytes:N0} bytes, expected {expected:N0}. Discarded.");
            }

            if (ticket.Sha256 is { Length: 64 } sha256Expected)
            {
                using var stream256 = File.OpenRead(path);
                var actual256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream256));
                stream256.Dispose();
                if (!string.Equals(actual256, sha256Expected, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(path);
                    throw new ModItException($"Download of {release.PackageId} {release.Version} doesn't match the SHA-256 the source published. Discarded.");
                }
            }

            if (ticket.Sha512 is { Length: 128 } sha512)
            {
                using var stream = File.OpenRead(path);
                var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA512.HashData(stream));
                stream.Dispose();
                if (!string.Equals(actual, sha512, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(path);
                    throw new ModItException($"Download of {release.PackageId} {release.Version} doesn't match the SHA-512 the source published. Discarded.");
                }
            }

            manager.Audit.Record(sourcePluginId, "download", "allowed", $"{release.PackageId} {release.Version} ({bytes:N0} bytes)");
            return path;
        }
        catch (NetworkDeniedException ex)
        {
            manager.Audit.Record(sourcePluginId, "download", "denied", ex.Message);
            throw new ModItException($"Download blocked: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            throw new ModItException($"Download of {release.PackageId} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Posts a mod. The plugin gets a read-only handle to a private copy of just that file; the upload itself is a
    /// brokered request, with the user's saved credential added by the host (the plugin never sees it).
    /// </summary>
    public PublishedMod Publish(string sourcePluginId, string gameKey, ModToPublish mod, IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(mod.ArchivePath))
        {
            throw new ModItException($"'{mod.ArchivePath}' doesn't exist.");
        }

        var folder = Path.Combine(Path.GetTempPath(), "modit-publish-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var fileName = Path.GetFileName(mod.ArchivePath);
        File.Copy(mod.ArchivePath, Path.Combine(folder, fileName));
        var handle = manager.Handles.Register(sourcePluginId, folder, "import");
        try
        {
            progress?.Report(new JobProgress("upload", 0, 1, mod.Name));
            var r = Call<SourcePublishResult>(sourcePluginId, Methods.SourcePublish,
                new SourcePublishParams(gameKey, mod.Name, mod.Version, mod.Notes, handle, fileName) { Target = mod.Target, FileType = mod.FileType, Replaces = mod.Replaces }, TimeSpan.FromMinutes(70), cancellationToken);
            manager.Audit.Record(sourcePluginId, "publish", "allowed", $"{r.PackageId} {r.Version}" + (r.Removed.Count > 0 ? $", removed {string.Join(", ", r.Removed)}" : ""));
            return new PublishedMod(r.PackageId, r.Version, r.Url) { Removed = r.Removed, NotRemoved = r.NotRemoved };
        }
        finally
        {
            manager.Handles.Revoke(handle);
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    public ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken)
    {
        var handle = manager.Handles.Register(sourcePluginId, folder, "import");
        try
        {
            var r = Call<SourceReadProfileResult>(sourcePluginId, Methods.SourceReadProfile, new SourceReadProfileParams(gameKey, handle), TimeSpan.FromMinutes(3), cancellationToken); // may look up hundreds of mods
            return new ForeignProfile(r.ProfileName, r.Format, r.Mods.Select(m => new ForeignMod(m.PackageId, m.Version, m.Enabled)).ToList())
            {
                Notes = r.Notes.Take(200).Select(n => n.Length > 300 ? n[..300] : n).ToList(),
                Settings = r.Settings.Where(s => System.Text.RegularExpressions.Regex.IsMatch(s.Key, "^[A-Za-z][A-Za-z0-9_]{0,31}$") && s.Value.Length <= 60).Take(16)
                    .ToDictionary(s => s.Key, s => s.Value),
                Unavailable = r.Unavailable.Take(2000).Select(u => new UnavailableMod(
                    u.Name.Length > 200 ? u.Name[..200] : u.Name,
                    u.Reason.Length > 200 ? u.Reason[..200] : u.Reason,
                    Uri.TryCreate(u.Url, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps && u.Url!.Length <= 500 ? page.AbsoluteUri : null)).ToList(),
                // Plain folder names only (no paths): the core copies what's inside them, within the installation.
                FileFolders = r.FileFolders.Where(f => System.Text.RegularExpressions.Regex.IsMatch(f, "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$") && !f.Contains("..", StringComparison.Ordinal))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList(),
            };
        }
        finally
        {
            manager.Handles.Revoke(handle);
        }
    }

    private T Call<T>(string pluginId, string method, object request, TimeSpan timeout, CancellationToken cancellationToken) where T : class
    {
        try
        {
            var node = manager.RequestAsync(pluginId, method, request, timeout, cancellationToken).GetAwaiter().GetResult();
            return ProtocolJson.Read<T>(node);
        }
        catch (PluginUnavailableException ex)
        {
            throw new ModItException(ex.Message);
        }
        catch (RemoteRpcException ex)
        {
            throw new ModItException(ex.Message) { SiteOnly = ex.ModItCode == "MIT-SOURCE-PREMIUM-ONLY" };
        }
        catch (JsonException ex)
        {
            throw new ModItException($"The mod source '{pluginId}' sent an invalid response: {ex.Message}");
        }
    }
}
