using System.Text.Json;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

/// <summary>Adapts sandboxed game plugins to the core's <see cref="IGameIntegrations"/> seam.</summary>
public sealed class PluginGameIntegrations(PluginManager manager) : IGameIntegrations
{
    private volatile IReadOnlyList<GameTypeDescriptor> _gameTypes = [];

    public IReadOnlyList<GameTypeDescriptor> GameTypes => _gameTypes;

    /// <summary>Asks every enabled game plugin which game types it provides. Failing plugins are skipped (and shown as faulted).</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<GameTypeDescriptor>();
        var readFolders = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var plugin in manager.List().Where(p => p.Kind == "game" && p.Enabled && p.Problems.Count == 0))
        {
            try
            {
                var node = await manager.RequestAsync(plugin.Id, Methods.GameDescribe, null, cancellationToken: cancellationToken).ConfigureAwait(false);
                var described = ProtocolJson.Read<GameDescribeResult>(node);
                foreach (var g in described?.Games ?? [])
                {
                    // A game type whose deploy folders could point outside the game or a named Documents/LocalAppData
                    // subfolder is refused as a whole (SECURITY_AUDIT SEC-01).
                    if (g.Roots.Count == 0 || g.Roots.Count > 16 ||
                        g.Roots.Any(r => r.Key.Length is 0 or > 40 || GameDefinition.RootTemplateProblem(r.Value) is not null))
                    {
                        continue;
                    }

                    // Only store launchers are accepted as launch URIs.
                    var launch = g.LaunchUri is not null && g.LaunchUri.StartsWith("steam://rungameid/", StringComparison.Ordinal) &&
                                 g.LaunchUri["steam://rungameid/".Length..].All(char.IsAsciiDigit) ? g.LaunchUri : null;
                    result.Add(new GameTypeDescriptor(plugin.Id, g.GameType, g.DisplayName, g.Description, g.Roots, g.AddMode)
                    {
                        SteamAppId = g.SteamAppId is not null && g.SteamAppId.All(char.IsAsciiDigit) ? g.SteamAppId : null,
                        RequiredFiles = g.RequiredFiles.Where(f => !f.Contains("..", StringComparison.Ordinal) && !Path.IsPathRooted(f)).ToList(),
                        LaunchUri = launch,
                        GeneratesFiles = g.GeneratesFiles,
                        Settings = g.Settings.Where(s => System.Text.RegularExpressions.Regex.IsMatch(s.Key, "^[A-Za-z][A-Za-z0-9_]{0,31}$")).Take(16)
                            .Select(s => new GameSetting(s.Key, Clip(s.Label, 60), s.Options.Take(200).Select(o => Clip(o, 60)).ToList(), s.Default is null ? null : Clip(s.Default, 60), s.Description is null ? null : Clip(s.Description, 300)) { Locked = s.Locked, Kind = s.Kind is "memory" ? s.Kind : null, OptionsFrom = s.OptionsFrom.Where(k => k.Length is > 0 and <= 60).Take(8).ToList(), NeedsSetup = s.NeedsSetup })
                            .ToList(),
                        Views = SafeViews(g.Views),
                        ManagedFolder = g.Managed?.Folder is { } folder && System.Text.RegularExpressions.Regex.IsMatch(folder, "^[A-Za-z0-9](?:[A-Za-z0-9 _-]{0,38}[A-Za-z0-9_-])?$") ? folder : null,
                        InstanceTerm = g.Managed?.InstanceTerm is { Length: > 0 and <= 20 } term ? term : "Installation",
                        ArtworkHeader = manager.PluginPicture(plugin.Id, g.Artwork?.Header),
                        InstanceArtwork = manager.PluginPicture(plugin.Id, g.Artwork?.Instance),
                        ArtworkFromGameFiles = g.Artwork is { FromGameFiles: true },
                        ModInfoFiles = g.ModInfoFiles.Where(n => n.Length is > 0 and <= 100 && !n.Contains("..", StringComparison.Ordinal)).Take(8).ToList(),
                        Documents = g.Documents.Where(d => d.Id.Length is > 0 and <= 60 && d.Files.Count is > 0 and <= 4 && d.Files.All(SafeRelative))
                            .Take(8).Select(d => new GameDocument(d.Id, Clip(d.Label, 60), Clip(d.ColumnA, 40), Clip(d.ColumnB, 40), d.Files.ToList(), d.Description is null ? null : Clip(d.Description, 300))).ToList(),
                        ShareableFiles = g.ShareableFiles.Where(s => g.Roots.ContainsKey(s.Root) && SafeRelative(s.Path) && s.Label.Length > 0).Take(16)
                            .Select(s => new GameShareableFile(s.Root, s.Path.Replace('\\', '/').Trim('/'), Clip(s.Label, 60))).ToList(),
                        FileTypes = g.FileTypes.Where(t => System.Text.RegularExpressions.Regex.IsMatch(t.Id, "^[a-z][a-z0-9-]{0,23}$") && t.Label.Length > 0).DistinctBy(t => t.Id).Take(12)
                            .Select(t => new GameFileType(t.Id, Clip(t.Label, 40), t.Description is null ? null : Clip(t.Description, 200))).ToList(),
                        ManagerImportLabel = g.ManagerImport is { Label.Length: > 0 } mi ? Clip(mi.Label, 60) : null,
                        ManagerImportHint = g.ManagerImport is { FolderHint.Length: > 0 } mh ? Clip(mh.FolderHint, 200) : null,
                        Tools = SafeTools(g.Tools, g.Roots.Keys),
                        LogsFolder = g.LogsFolder is { } logs && logs.StartsWith("${known:", StringComparison.Ordinal) && GameDefinition.RootTemplateProblem(logs) is null ? logs : null,
                        LaunchPrograms = g.LaunchPrograms.Where(p => g.Roots.ContainsKey(p.Root) && (p.Tool is null || g.Tools.Any(t => t.Id == p.Tool)) && System.Text.RegularExpressions.Regex.IsMatch(p.Exe, @"^[A-Za-z0-9 _.()+-]{1,80}\.exe$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && p.Name.Length is > 0 and <= 40)
                            .Take(4).Select(p => new LaunchProgram(p.Root, p.Exe, p.Name) { Tool = p.Tool, RequiredAs = p.RequiredAs.Where(n => n.Trim().Length is >= 3 and <= 80).Take(8).ToList() }).ToList(),
                        // Only a plain program name and simple relative patterns: nothing outside the game folder.
                        ModlistLayout = g.ModlistLayout is { } ml
                            ? new ModlistLayoutSpec(
                                ml.Folders.Select(Clean).Where(f => f.Length is > 0 and <= 80 && SafeRelative(f)).Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToList(),
                                ml.ModsFolder is { } mods && Clean(mods) is { Length: > 0 and <= 40 } m && !m.Contains('/') && SafeRelative(m) ? m : null,
                                ml.ProfileFiles.Where(p => g.Roots.ContainsKey(p.Root) && SafeRelative(Clean(p.Path)) && SafeRelative(Clean(p.To))).Take(8)
                                    .Select(p => new ProfileFileSpec(p.Root, Clean(p.Path), Clean(p.To))).ToList(),
                                SafePatterns(ml.CopyPatterns))
                            {
                                RemovedByTools = SafePatterns(ml.RemovedByTools),
                            }
                            : null,
                        ModlistFolder = g.ModlistFolder is { } mf && g.Roots.Values.Contains("") && // the game folder itself is one of its roots
                                        System.Text.RegularExpressions.Regex.IsMatch(mf.Executable, @"^[A-Za-z0-9 _.()+-]{1,80}\.exe$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                            ? new ModlistFolderSpec(mf.Executable, mf.Link.Select(l => l.Replace('\\', '/').Trim('/'))
                                .Where(l => l.Length is > 0 and <= 120 && SafeRelative(l.Replace("*", "x", StringComparison.Ordinal))).Distinct().Take(16).ToList())
                            {
                                ProgramFolder = mf.ProgramFolder?.Replace('\\', '/').Trim('/') is { Length: > 0 and <= 120 } programFolder && SafeRelative(programFolder) ? programFolder : null,
                            }
                            : null,
                    });

                    readFolders[$"{plugin.Id}:{g.GameType}"] = (g.Artwork?.ReadFolders ?? []).Select(f => f.Replace('\\', '/').Trim('/'))
                        .Where(f => f.Length is > 0 and <= 100 && !f.Split('/').Any(s => s is "" or "." or "..") && !f.Contains(':')).Take(5).ToList();
                }
            }
            catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException)
            {
                // Visible on the Plugins page through the plugin's state/last error.
            }
        }

        _gameTypes = result;
        _artworkFolders = readFolders;
    }

    public bool IsAvailable(string pluginId) => manager.IsUsable(pluginId);

    private volatile Dictionary<string, IReadOnlyList<string>> _artworkFolders = [];

    private readonly Dictionary<string, (DateTime At, GameArtworkFiles? Files)> _artworkCache = [];

    /// <summary>
    /// Asks the plugin where the game's own pictures are in its install folder, showing it only a copy of the subfolders
    /// it declared (small files as they are, larger ones as empty placeholders). The host then copies each picture out
    /// (from a file, or an entry in a zip/jar), checks it's a PNG or JPEG, and caches it. Remembered for two minutes.
    /// </summary>
    /// <summary>A plain relative path inside the game folder ("options.txt", "config/x.json"): no "..", no root, no drive.</summary>
    /// <summary>
    /// Tools as a plugin declared them, checked: plain ids, a project "owner/name", a release-file pattern that compiles,
    /// a plain .exe file name, https pages only, and arguments that name only the game's own roots.
    /// </summary>
    private static List<GameTool> SafeTools(IReadOnlyList<GameToolDto> tools, IEnumerable<string> roots)
    {
        var rootIds = roots.ToHashSet(StringComparer.Ordinal);
        var result = new List<GameTool>();
        foreach (var t in tools.Take(20))
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(t.Id, "^[a-z0-9][a-z0-9-]{0,39}$") || t.Name.Length is 0 or > 60 || result.Any(r => r.Id == t.Id))
            {
                continue;
            }

            var package = t.Package is { } p && System.Text.RegularExpressions.Regex.IsMatch(p, "^[A-Za-z0-9_.-]{1,100}/[A-Za-z0-9_.-]{1,100}$") ? p : null;
            var asset = t.Asset is { Length: > 0 and <= 200 } a && Compiles(a) ? a : null;
            var exe = t.Exe is { } e && System.Text.RegularExpressions.Regex.IsMatch(e, @"^[A-Za-z0-9 _.()+-]{1,80}\.exe$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? e : null;
            var page = Uri.TryCreate(t.PageUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && t.PageUrl!.Length <= 300 ? u.AbsoluteUri : null;
            var args = t.Arguments.Take(10).Where(arg => arg.Length <= 300 && !arg.Any(char.IsControl) &&
                System.Text.RegularExpressions.Regex.Matches(arg, @"\$\{([^}]*)\}").All(m => m.Groups[1].Value.StartsWith("root:", StringComparison.Ordinal) && rootIds.Contains(m.Groups[1].Value[5..]))).ToList();
            // A setup program's arguments: plain switches, the only placeholder being the folder ModIt chose. All or none.
            var installer = t.InstallerArguments.Count <= 8 && t.InstallerArguments.All(arg => arg.Length is > 0 and <= 100 &&
                System.Text.RegularExpressions.Regex.IsMatch(arg.Replace("${folder}", "", StringComparison.Ordinal), @"^[A-Za-z0-9/=_.:+-]*$"))
                ? t.InstallerArguments.ToList() : [];
            result.Add(new GameTool(t.Id, Clip(t.Name, 60), Clip(t.Description, 300))
            {
                Package = package, Asset = asset, Exe = exe, PageUrl = page, Arguments = args, InstallerArguments = installer,
                ModExe = t.ModExe is { } me && Clean(me) is var path && path.IndexOf('/') is > 0 and var slash && rootIds.Contains(path[..slash]) && SafeRelative(path[(slash + 1)..])
                         && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? (path[..slash], path[(slash + 1)..]) : null,
                Mod = t is { ModSource: { Length: > 0 and <= 100 } source, ModPackage: { Length: > 0 and <= 120 } modPackage } ? (source, modPackage) : null,
                Rerun = t.Rerun is { } again && System.Text.RegularExpressions.Regex.IsMatch(again.Group, "^[a-z][a-z0-9-]{0,39}$") && again.Label.Length is > 0 and <= 40
                    ? new ToolRerun(again.Group, again.Label, again.Files.Where(f => f.Length is > 0 and <= 200).Take(20).ToList(),
                        again.RequiredAs.Where(n => n.Trim().Length is >= 3 and <= 80).Take(8).ToList(), again.WhenRemoved, again.Needed)
                    {
                        Makes = again.Makes.Select(Clean).Where(m => m.Length is > 0 and <= 200 && m.IndexOf('/') is > 0 and var at && rootIds.Contains(m[..at]) &&
                            SafeRelative(m[(at + 1)..].Replace("*", "x", StringComparison.Ordinal)) && !m[..m.LastIndexOf('/')].Contains('*')).Take(12).ToList(),
                    }
                    : null,
                WorkFolders = t.WorkFolders.Where(w => w.StartsWith("${known:", StringComparison.Ordinal) && GameDefinition.RootTemplateProblem(w) is null).Take(4).ToList(),
            });
        }

        return result;

        static bool Compiles(string pattern)
        {
            try
            {
                _ = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100));
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    /// <summary>A plugin's relative path with "/" between folders and none at either end.</summary>
    private static string Clean(string path) => path.Replace('\\', '/').Trim('/');

    /// <summary>A plugin's file patterns: simple relative ones only.</summary>
    private static List<string> SafePatterns(IReadOnlyList<string> patterns) =>
        patterns.Select(Clean).Where(p => p.Length is > 0 and <= 120 && SafeRelative(p.Replace("*", "x", StringComparison.Ordinal))).Distinct().Take(32).ToList();

    private static bool SafeRelative(string path) =>
        path.Length is > 0 and <= 200 && !Path.IsPathRooted(path) && !path.Contains(':', StringComparison.Ordinal) &&
        path.Replace('\\', '/').Split('/').All(s => s.Length > 0 && s is not ("." or ".."));

    public IReadOnlyList<DocumentRow> ReadDocument(string pluginId, string gameType, string documentId, string gameFolder, CancellationToken cancellationToken)
    {
        // A read-only view of the game folder as it is (needs fs.game.read), revoked straight after.
        var handle = manager.Handles.RegisterView(pluginId, new MergedView(gameFolder, new Dictionary<string, string>(), new HashSet<string>()));
        try
        {
            var node = manager.RequestAsync(pluginId, Methods.GameReadDocument, new GameReadDocumentParams(gameType, documentId, handle), TimeSpan.FromSeconds(30), cancellationToken)
                .GetAwaiter().GetResult();
            return ProtocolJson.Read<GameReadDocumentResult>(node).Rows.Take(5000)
                .Select(r => new DocumentRow(Clip(r.A, 500), Clip(r.B, 4000)) { Extra = r.Extra.Take(20).ToDictionary(e => Clip(e.Key, 60), e => Clip(e.Value, 200_000)) })
                .ToList();
        }
        catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException)
        {
            throw new ModItException($"The game plugin couldn't read this: {ex.Message}");
        }
        finally
        {
            manager.Handles.Revoke(handle);
        }
    }

    /// <summary>
    /// Reads another mod manager's folder the user chose: a read-only handle to it (as for archives, fs.archive.read),
    /// revoked straight after. Names and folders the plugin returns are checked: folders must stay inside the chosen one.
    /// </summary>
    public ManagerFolder ReadManagerFolder(string pluginId, string gameType, string folder, CancellationToken cancellationToken)
    {
        var handle = manager.Handles.Register(pluginId, folder, "import");
        try
        {
            var node = manager.RequestAsync(pluginId, Methods.GameReadManagerFolder, new GameReadManagerFolderParams(gameType, handle), TimeSpan.FromMinutes(2), cancellationToken)
                .GetAwaiter().GetResult();
            var r = ProtocolJson.Read<GameReadManagerFolderResult>(node);
            return new ManagerFolder(Clip(r.Format, 80), r.Profiles.Take(100).Select(p => new ManagerProfile(Clip(p.Name, 100),
                    p.Mods.Where(m => m.Name.Length > 0 && SafeRelative(m.Folder)).Take(20_000)
                        .Select(m => new ManagerMod(Clip(m.Name, 200), m.Folder.Replace('\\', '/').Trim('/'), m.Enabled, m.Version is null ? null : Clip(m.Version, 60))).ToList())
                {
                    Notes = p.Notes.Take(20).Select(n => Clip(n, 300)).ToList(),
                }).ToList())
            {
                Notes = r.Notes.Take(20).Select(n => Clip(n, 300)).ToList(),
                IgnoreFiles = r.IgnoreFiles.Where(n => n.Length is > 0 and <= 100 && !n.Contains('/') && !n.Contains('\\')).Take(20).ToList(),
            };
        }
        catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException)
        {
            throw new ModItException($"The game plugin couldn't read this folder: {ex.Message}");
        }
        finally
        {
            manager.Handles.Revoke(handle);
        }
    }

    public IReadOnlyDictionary<string, byte[]> WriteDocument(string pluginId, string gameType, string documentId, string gameFolder, IReadOnlyList<DocumentRow> rows, CancellationToken cancellationToken)
    {
        var handle = manager.Handles.RegisterView(pluginId, new MergedView(gameFolder, new Dictionary<string, string>(), new HashSet<string>()));
        try
        {
            var request = new GameWriteDocumentParams(gameType, documentId, handle, rows.Select(r => new DocumentRowDto(r.A, r.B) { Extra = r.Extra }).ToList());
            var node = manager.RequestAsync(pluginId, Methods.GameWriteDocument, request, TimeSpan.FromSeconds(30), cancellationToken).GetAwaiter().GetResult();
            var result = ProtocolJson.Read<GameWriteDocumentResult>(node);
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var f in result.Files.Take(4))
            {
                if (!SafeRelative(f.Path))
                {
                    throw new ModItException("The game plugin sent an unsafe file path; nothing was saved.");
                }

                var bytes = Convert.FromBase64String(f.ContentBase64);
                files[f.Path.Replace('\\', '/')] = bytes.Length <= 8 * 1024 * 1024 ? bytes : throw new ModItException("The file is too large; nothing was saved.");
            }

            return files;
        }
        catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException or FormatException)
        {
            throw new ModItException($"The game plugin couldn't save this: {ex.Message}");
        }
        finally
        {
            manager.Handles.Revoke(handle);
        }
    }

    public IReadOnlyList<(string Value, string Label)> SettingOptions(string pluginId, string gameType, string key, IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken)
    {
        try
        {
            var node = manager.RequestAsync(pluginId, Methods.GameSettingOptions, new GameSettingOptionsParams(gameType, key, settings), TimeSpan.FromSeconds(30), cancellationToken)
                .GetAwaiter().GetResult();
            var result = ProtocolJson.Read<GameSettingOptionsResult>(node);
            return result.Options.Take(300).Select((v, i) => (Clip(v, 100), Clip(i < result.Labels.Count ? result.Labels[i] : v, 100)))
                .Where(o => o.Item1.Length > 0).ToList();
        }
        catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException or TimeoutException)
        {
            return [];
        }
    }

    public VersionPick? PickVersion(string pluginId, string gameType, string? range, string? modId, IReadOnlyList<string> candidates,
        IReadOnlyList<IReadOnlyDictionary<string, string>?> metadata, IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        try
        {
            var request = new GamePickVersionParams(gameType, range, candidates.Take(100).ToList()) { Settings = settings, Metadata = metadata.Take(100).ToList(), ModId = modId };
            var node = manager.RequestAsync(pluginId, Methods.GamePickVersion, request, TimeSpan.FromSeconds(10), cancellationToken).GetAwaiter().GetResult();
            var result = ProtocolJson.Read<GamePickVersionResult>(node);
            return result.Recommended is { } pick && candidates.Contains(pick, StringComparer.Ordinal) ? new VersionPick(pick, result.Exact) : null; // only an offered version
        }
        catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException or TimeoutException)
        {
            return range is null ? new VersionPick(candidates[0], true) : null;
        }
    }

    public GameArtworkFiles? GameArtwork(string pluginId, string gameType, string installRoot, CancellationToken cancellationToken)
    {
        var key = $"{pluginId}:{gameType}|{Path.GetFullPath(installRoot)}";
        lock (_artworkCache)
        {
            if (_artworkCache.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.At < TimeSpan.FromMinutes(2))
            {
                return cached.Files;
            }
        }

        GameArtworkFiles? files = null;
        var granted = manager.Get(pluginId)?.Permissions.Where(p => p.Granted).Select(p => p.Name).ToHashSet() ?? [];
        if (granted.Contains(Permissions.GameSetup) && _artworkFolders.TryGetValue($"{pluginId}:{gameType}", out var folders) && folders.Count > 0)
        {
            var mirror = Path.Combine(Path.GetTempPath(), "modit-artwork-" + Guid.NewGuid().ToString("N"));
            try
            {
                MirrorFolders(Path.GetFullPath(installRoot), mirror, folders);
                var handle = manager.Handles.Register(pluginId, mirror, "artwork");
                try
                {
                    var node = manager.RequestAsync(pluginId, Methods.GameArtwork, new GameArtworkParams(gameType, handle), TimeSpan.FromSeconds(20), cancellationToken)
                        .GetAwaiter().GetResult();
                    var result = ProtocolJson.Read<GameArtworkResult>(node);
                    var root = Path.GetFullPath(installRoot);
                    files = new GameArtworkFiles(FirstPicture(root, result.Header), FirstPicture(root, result.Logo), FirstPicture(root, result.Subtitle));
                    if (files is { Header: null, Logo: null, Subtitle: null })
                    {
                        files = null;
                    }
                }
                finally
                {
                    manager.Handles.Revoke(handle);
                }
            }
            catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                files = null; // no official pictures this time; the plugin's own picture is used
            }
            finally
            {
                try
                {
                    Directory.Delete(mirror, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        lock (_artworkCache)
        {
            _artworkCache[key] = (DateTime.UtcNow, files);
        }

        return files;
    }

    /// <summary>Copies the declared subfolders: files up to 1 MiB as they are, bigger ones as empty files (names only).</summary>
    private static void MirrorFolders(string root, string mirror, IReadOnlyList<string> folders)
    {
        var copied = 0;
        foreach (var folder in folders)
        {
            var source = Path.GetFullPath(Path.Combine(root, folder));
            if (!source.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(source))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(source, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                if (++copied > 5000)
                {
                    return;
                }

                var target = Path.Combine(mirror, Path.GetRelativePath(root, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (new FileInfo(file).Length <= 1024 * 1024)
                {
                    File.Copy(file, target);
                }
                else
                {
                    File.Create(target).Dispose();
                }
            }
        }
    }

    /// <summary>The first candidate that really is a picture inside the install folder, copied to the image cache.</summary>
    private string? FirstPicture(string root, IReadOnlyList<ArtFileDto> candidates)
    {
        foreach (var candidate in candidates.Take(20))
        {
            var rel = candidate.Path.Replace('\\', '/');
            if (rel.Length is 0 or > 300 || rel.StartsWith('/') || rel.Contains(':') || rel.Split('/').Any(s => s is "" or "." or ".."))
            {
                continue;
            }

            var path = Path.GetFullPath(Path.Combine(root, rel));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                continue;
            }

            var info = new FileInfo(path);
            var cache = Path.Combine(manager.Options.DataRoot, ".image-cache");
            var name = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{candidate.Entry}")));
            if (Directory.Exists(cache) && Directory.GetFiles(cache, name + ".*").FirstOrDefault(f => Path.GetExtension(f) is ".png" or ".jpg") is { } hit)
            {
                return hit;
            }

            Directory.CreateDirectory(cache);
            var temp = Path.Combine(cache, name + ".download");
            try
            {
                if (candidate.Entry is { } entryName)
                {
                    using var zip = System.IO.Compression.ZipFile.OpenRead(path);
                    var entry = zip.GetEntry(entryName.Replace('\\', '/'));
                    if (entry is null || entry.Length is 0 or > 8 * 1024 * 1024)
                    {
                        continue;
                    }

                    System.IO.Compression.ZipFileExtensions.ExtractToFile(entry, temp, overwrite: true);
                }
                else
                {
                    if (info.Length is 0 or > 16 * 1024 * 1024)
                    {
                        continue;
                    }

                    File.Copy(path, temp, overwrite: true);
                }

                var extension = PluginModSources.ImageExtension(temp);
                if (extension is not (".png" or ".jpg"))
                {
                    continue;
                }

                var target = Path.Combine(cache, name + extension);
                File.Move(temp, target, overwrite: true);
                return target;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                continue;
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }

        return null;
    }

    public GameSetupOutcome Setup(string pluginId, string gameType, IReadOnlyDictionary<string, string> settings, string instanceName, string instanceId,
        string installRoot, string instanceRoot, IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new JobProgress("setup", 0, 0, "Asking the game's plugin what to set up…"));
        GameSetupResult plan;
        try
        {
            var node = manager.RequestAsync(pluginId, Methods.GameSetup, new GameSetupParams
            {
                GameType = gameType,
                Settings = settings,
                InstanceName = instanceName,
                InstanceId = instanceId,
            }, TimeSpan.FromMinutes(3), cancellationToken).GetAwaiter().GetResult();
            plan = ProtocolJson.Read<GameSetupResult>(node);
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
            throw new ModItException($"The game's plugin sent an invalid setup: {ex.Message}");
        }

        return new GameSetupRunner(manager, pluginId, installRoot, instanceRoot, progress).Run(plan, cancellationToken);
    }

    /// <summary>
    /// Has the plugin read its game's logs: a read-only handle to the folder it declared (LogsFolder, a checked template),
    /// for this call only, with fs.game.read. Anything it returns is checked; a failure just means nothing to show.
    /// </summary>
    public GameLogs ReadLogs(string pluginId, string gameType, string folder, string? gameFolder, IReadOnlyList<ModLibrary> libraries, CancellationToken cancellationToken)
    {
        if (manager.Get(pluginId)?.Permissions.Any(p => p.Granted && p.Name == Permissions.GameRead) != true)
        {
            return GameLogs.None;
        }

        var files = new DirectoryInfo(folder).EnumerateFiles().OrderByDescending(f => f.LastWriteTimeUtc).Take(500).ToList();
        var handle = manager.Handles.RegisterView(pluginId, new MergedView(folder, new Dictionary<string, string>(), new HashSet<string>()));
        try
        {
            var request = new GameReadLogsParams(gameType, handle)
            {
                GameFolder = gameFolder,
                Logs = files.Select(f => new LogFileDto(f.Name, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero), f.Length)).ToList(),
                Libraries = libraries.Select(l => new ModLibraryDto(l.RootId, l.RelPath, l.ModName, l.Installed)).ToList(),
            };
            var result = ProtocolJson.Read<GameReadLogsResult>(manager.RequestAsync(pluginId, Methods.GameReadLogs, request, TimeSpan.FromSeconds(30), cancellationToken).GetAwaiter().GetResult());
            var names = files.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new GameLogs(result.CrashLogger is { Length: > 0 } logger ? Clip(logger, 60) : null,
                result.Reports.Where(r => names.Contains(r.File) && r.Title.Length > 0).Take(50)
                    .Select(r => new CrashReport(r.File, r.Time, Clip(r.Title, 200), r.Summary is { Length: > 0 } s ? Clip(s, 2000) : null)).ToList(),
                result.Diagnostics.Take(20).Select(MapDiagnostic).ToList());
        }
        catch (Exception ex) when (ex is PluginUnavailableException or RemoteRpcException or JsonException or TimeoutException)
        {
            return GameLogs.None;
        }
        finally
        {
            manager.Handles.Revoke(handle);
        }
    }

    public GeneratedFiles? GenerateFiles(string pluginId, string gameType, GenerationContext context, CancellationToken cancellationToken)
    {
        var granted = manager.Get(pluginId)?.Permissions.Where(p => p.Granted).Select(p => p.Name).ToHashSet() ?? [];
        // Reading the game folder (to check the mods) needs fs.game.read; writing generated files also needs fs.game.deploy.
        if (!granted.Contains(Permissions.GameRead))
        {
            return new GeneratedFiles([], [new GameDiagnostic("warning", "MIT-PERMISSION",
                "The game plugin isn't allowed to read the game folder, so its checks (and any files it would create, such as a load order) were skipped.")], []);
        }

        var mayWrite = granted.Contains(Permissions.GameDeploy);

        var handles = new List<string>();
        try
        {
            var roots = new List<RootViewDto>();
            foreach (var (rootId, path) in context.Roots)
            {
                var overlay = context.Files.Where(f => f.RootId == rootId)
                    .GroupBy(f => f.RelPath.Replace('\\', '/').ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.Last().StagedPath);
                var hidden = context.Removed.Where(r => r.RootId == rootId).Select(r => r.PathKey).ToHashSet();
                foreach (var original in context.Originals.Where(o => o.RootId == rootId && hidden.Contains(o.PathKey) && !overlay.ContainsKey(o.PathKey)))
                {
                    // The file there before ModIt deployed comes back, so that's what the plugin sees.
                    overlay[original.PathKey] = original.BlobPath;
                    hidden.Remove(original.PathKey);
                }
                var handle = manager.Handles.RegisterView(pluginId, new MergedView(path, overlay, hidden));
                handles.Add(handle);
                roots.Add(new RootViewDto(rootId, handle) { Path = Path.GetFullPath(path) });
            }

            var request = new GenerateFilesParams
            {
                GameType = gameType,
                ProfileName = context.ProfileName,
                Settings = context.Settings,
                Roots = roots,
                Mods = context.Mods.Select(m => new DeployedModDto(m.Name, m.Priority)).ToList(),
                Files = context.Files.Select(f => new DeployedFileDto(f.RootId, f.RelPath, f.ModName)).ToList(),
                Kept = context.Kept.Select(k => new GeneratedFileDto(k.RootId, k.RelPath, k.Content)).ToList(),
                GameFileVersion = context.GameFileVersion,
                LoadOrderStates = context.LoadOrderStates,
                LoadOrder = context.LoadOrder,
                KeptChanged = context.KeptChanged,
            };
            var node = manager.RequestAsync(pluginId, Methods.GameGenerateFiles, request, TimeSpan.FromSeconds(60), cancellationToken).GetAwaiter().GetResult();
            var result = ProtocolJson.Read<GenerateFilesResult>(node);
            var extra = !mayWrite && result.Files.Count > 0
                ? [new GameDiagnostic("warning", "MIT-PERMISSION", "The game plugin isn't allowed to write generated files, so files it would create (such as a load order) were skipped.")]
                : Array.Empty<GameDiagnostic>();
            return new GeneratedFiles(
                mayWrite ? result.Files.Select(f => new GeneratedFile(f.RootId, f.RelPath, f.Content)).ToList() : [],
                extra.Concat(result.Diagnostics.Take(200).Select(MapDiagnostic)).ToList(),
                result.Order.Take(10_000).ToList())
            {
                Plugins = result.LoadOrder.Where(e => e.Name.Length is > 0 and <= 260 && !e.Name.Any(char.IsControl) && e.State is LoadOrderPlugin.Active or LoadOrderPlugin.Inactive or LoadOrderPlugin.Failed)
                    .DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Take(10_000).Select(MapEntry).ToList(),
                Requires = result.Requires.Where(r => r.Mod.Length is > 0 and <= 200 && r.Requires.Length is > 0 and <= 200 && r.Mod != r.Requires)
                    .Take(20_000).Select(r => (r.Mod, r.Requires)).Distinct().ToList(),
                FoundSettings = result.FoundSettings.Where(p => System.Text.RegularExpressions.Regex.IsMatch(p.Key, "^[A-Za-z][A-Za-z0-9_]{0,31}$") && p.Value.Length is > 0 and <= 60 && !p.Value.Any(char.IsControl))
                    .Take(8).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            };
        }
        catch (PluginUnavailableException ex)
        {
            throw new ModItException(ex.Message);
        }
        catch (RemoteRpcException ex)
        {
            throw new ModItException($"The game plugin '{pluginId}' couldn't prepare the deployment: {ex.Message}");
        }
        catch (JsonException ex)
        {
            throw new ModItException($"The game plugin '{pluginId}' sent an invalid response: {ex.Message}");
        }
        finally
        {
            foreach (var h in handles)
            {
                manager.Handles.Revoke(h);
            }
        }
    }

    private static LoadOrderPlugin MapEntry(LoadOrderEntryDto e) => new(e.Name, e.State)
    {
        Index = e.Index is { Length: > 0 } index ? Clip(index, 12) : null,
        Kind = e.Kind is { Length: > 0 } kind ? Clip(kind, 24) : null,
        Mod = e.Mod is { Length: > 0 } mod ? Clip(mod, 200) : null,
        Required = e.Required,
        Movable = e.Movable && !e.Required && e.State != LoadOrderPlugin.Failed,
        Masters = e.Masters.Take(300).Select(m => Clip(m, 260)).ToList(),
        Notes = e.Notes.Where(n => n.Severity is "error" or "warning" or "info" && n.Text.Length > 0).Take(50).Select(n => (n.Severity, Clip(n.Text, 500))).ToList(),
    };

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    private static readonly HashSet<string> ActionKinds = new(StringComparer.Ordinal) { "remove", "install", "change-version", "settings", "open-page" };

    /// <summary>A plugin's diagnostic with its text clipped and only well-formed actions of known kinds kept.</summary>
    private static GameDiagnostic MapDiagnostic(DiagnosticDto d) =>
        new(d.Severity, d.Code, Clip(d.Message, 500), d.ModId is { Length: > 0 and <= 100 } id ? id : null)
        {
            Details = d.Details is { Length: > 0 } details ? Clip(details, 4000) : null,
            Actions = d.Actions.Where(a => ActionKinds.Contains(a.Kind) && a.Label.Length is > 0 and <= 60)
                .Where(a => a.Kind switch
                {
                    "install" => a.ModId is { Length: > 0 and <= 100 },
                    "settings" => true,
                    "open-page" => a.Url is { Length: <= 300 } url && Uri.TryCreate(url, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps,
                    _ => a.Mods.Count is > 0 and <= 20 && a.Mods.All(m => m.Length is > 0 and <= 200),
                })
                .Take(6)
                .Select(a => new GameDiagnosticAction(a.Kind, a.Label, a.Mods.ToList(), a.ModId, a.Range is { Length: <= 100 } r ? r : null) { AnyFittingVersion = a.Kind == "change-version" && a.AnyFittingVersion, Url = a.Kind == "open-page" ? a.Url : null })
                .ToList(),
        };

    /// <summary>
    /// Keeps only views ModIt knows how to draw, with short labels and plain relative folder filters. A plugin describes its
    /// workspace; it never supplies UI code.
    /// </summary>
    private static List<GameView> SafeViews(IReadOnlyList<GameViewDto> views)
    {
        var result = new List<GameView>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in views.Take(10))
        {
            if (!GameView.Kinds.Contains(v.Kind) || !System.Text.RegularExpressions.Regex.IsMatch(v.Id, "^[a-z][a-z0-9-]{0,31}$") || !ids.Add(v.Id) || v.Label.Trim().Length == 0)
            {
                continue;
            }

            string? prefix = null;
            if (v.Kind == "mods" && v.PathPrefix is { Length: > 0 } p)
            {
                var rel = p.Replace('\\', '/').Trim('/');
                if (rel.Length == 0 || rel.Length > 100 || rel.Split('/').Any(s => s is "" or "." or "..") || rel.Contains(':', StringComparison.Ordinal))
                {
                    continue;
                }

                prefix = rel + "/";
            }

            result.Add(new GameView(v.Id, Clip(v.Label.Trim(), 32), v.Kind, prefix, v.Description is null ? null : Clip(v.Description, 200),
                v.Kind == "browse" && v.Content is { } content && System.Text.RegularExpressions.Regex.IsMatch(content, "^[a-z][a-z0-9-]{0,23}$") ? content : null));
        }

        return result;
    }

    /// <summary>The plugin's FOMOD folder, only when its ModuleConfig.xml really is in the archive; never a path it made up.</summary>
    private static FomodInstall? FomodOf(FomodDto? fomod, IReadOnlySet<string> listed)
    {
        if (fomod is null || fomod.Root.Length is 0 or > 64)
        {
            return null;
        }

        var folder = fomod.Folder.Replace('\\', '/').TrimStart('/');
        if (folder.Length > 0 && !folder.EndsWith('/'))
        {
            folder += "/";
        }

        return listed.Contains(folder + "fomod/ModuleConfig.xml") && ModIt.Installation.Fomod.FomodSession.Clean(folder) is not null
            ? new FomodInstall(folder, fomod.Root)
            : null;
    }

    public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
        IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) =>
        PlanInstall(pluginId, gameType, extractedRoot, files, archiveFileName, packageHint, settings, null, cancellationToken);

    public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
        IReadOnlyDictionary<string, string> settings, string? fileType, CancellationToken cancellationToken)
    {
        var handle = manager.Handles.Register(pluginId, extractedRoot);
        try
        {
            var request = new PlanInstallParams { GameType = gameType, Files = files, ArchiveHandle = handle, ArchiveFileName = archiveFileName, PackageHint = packageHint, Settings = settings, FileType = fileType };
            var node = manager.RequestAsync(pluginId, Methods.GamePlanInstall, request, TimeSpan.FromSeconds(60), cancellationToken)
                .GetAwaiter().GetResult(); // called on a background job thread, never the UI thread
            var result = ProtocolJson.Read<PlanInstallResult>(node)
                         ?? throw new ModItException($"The game plugin '{pluginId}' returned no install plan.");
            var plan = new InstallPlan
            {
                Rules = result.Rules.Select(r => new MappingRule(r.From, r.Root, r.To)).ToList(),
                StripSingleTopFolder = result.StripSingleTopFolder,
                KeepArchive = result.KeepArchive is { } keep ? new WholeArchiveTarget(keep.Root, keep.Path) : null,
            };
            var listed = files.Select(f => f.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new InstallPlanProposal(plan, result.ModName, result.Version, result.Notes)
            {
                // Only files that really are in the archive; never paths the plugin made up.
                Split = result.Split.Select(s => s.Replace('\\', '/')).Where(listed.Contains).Distinct(StringComparer.OrdinalIgnoreCase).Take(2000).ToList(),
                Fomod = FomodOf(result.Fomod, listed),
            };
        }
        catch (PluginUnavailableException ex)
        {
            throw new ModItException(ex.Message);
        }
        catch (RemoteRpcException ex)
        {
            throw new ModItException($"The game plugin '{pluginId}' could not plan this install: {ex.Message}");
        }
        catch (JsonException ex)
        {
            throw new ModItException($"The game plugin '{pluginId}' sent an invalid install plan: {ex.Message}");
        }
        finally
        {
            manager.Handles.Revoke(handle);
        }
    }
}
