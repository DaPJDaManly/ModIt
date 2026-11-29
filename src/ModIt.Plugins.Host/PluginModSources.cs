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
                foreach (var g in described?.Games ?? [])
                {
                    result.Add(new ModSourceInfo(plugin.Id, described!.DisplayName, g.GameKey)
                    {
                        ProfileImportLabel = described.ProfileImport?.Label is { Length: > 0 and <= 120 } label ? label : null,
                        ProfileImportPatterns = described.ProfileImport?.FilePatterns.Where(p => p.Length <= 40 && !p.Contains('/') && !p.Contains('\\')).Take(8).ToList() ?? [],
                        CanPublish = described.CanPublish,
                    });
                }
            }
            catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException)
            {
            }
        }

        _sources = result;
    }

    public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) =>
        _sources.Where(s => (s.GameKey == gameKey || s.GameKey == "*") && manager.IsUsable(s.PluginId)).ToList();

    public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
    {
        var result = Call<SourceSearchResult>(sourcePluginId, Methods.SourceSearch, new SourceSearchParams(gameKey, query, Math.Clamp(limit, 1, 200)) { Context = context }, SearchTimeout, cancellationToken);
        return result.Packages.Select(p => new SourcePackage(p.PackageId, p.Name, p.Owner, p.Summary, p.LatestVersion, p.Downloads, p.Categories, p.Deprecated, p.Nsfw, p.WebsiteUrl)).ToList();
    }

    public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
    {
        var r = Call<SourceReleaseDto>(sourcePluginId, Methods.SourceResolve, new SourceResolveParams(gameKey, packageId, version) { Context = context }, SearchTimeout, cancellationToken);
        return new PackageRelease(r.PackageId, r.Version, r.Dependencies.Select(d => new PackageDependency(d.PackageId, d.Version) { Source = d.Source }).ToList(), r.FileSize);
    }

    public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
    {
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
                new SourcePublishParams(gameKey, mod.Name, mod.Version, mod.Notes, handle, fileName) { Target = mod.Target }, TimeSpan.FromMinutes(70), cancellationToken);
            manager.Audit.Record(sourcePluginId, "publish", "allowed", $"{r.PackageId} {r.Version}");
            return new PublishedMod(r.PackageId, r.Version, r.Url);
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
            throw new ModItException(ex.Message);
        }
        catch (JsonException ex)
        {
            throw new ModItException($"The mod source '{pluginId}' sent an invalid response: {ex.Message}");
        }
    }
}
