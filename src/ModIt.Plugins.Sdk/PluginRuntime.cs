using System.Text.Json;
using System.Text.Json.Nodes;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Sdk;

/// <summary>What a plugin can ask ModIt to do. Every call is permission-checked by the host.</summary>
public interface IHostApi
{
    Task LogAsync(string level, string message, CancellationToken cancellationToken = default);

    /// <summary>Reads a text file through a host-issued handle (e.g. the archive handle of a planInstall request).</summary>
    Task<FsReadTextResult> ReadTextAsync(string handle, string path, int maxBytes = 1024 * 1024, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ListAsync(string handle, string path = "", CancellationToken cancellationToken = default);

    /// <summary>Reads part of a binary file (≤ 1 MiB per call) through a host-issued handle.</summary>
    Task<FsReadBytesResult> ReadBytesAsync(string handle, string path, long offset, int length, CancellationToken cancellationToken = default);

    /// <summary>Reads the same range from up to 500 files in one call; null entries are files that don't exist.</summary>
    Task<IReadOnlyList<FsReadBytesResult?>> ReadBytesManyAsync(string handle, IReadOnlyList<string> paths, long offset, int length, CancellationToken cancellationToken = default);

    /// <summary>Small text entries inside many archives under a handle (e.g. each mod jar's metadata); null for archives that can't be read.</summary>
    Task<IReadOnlyList<ArchiveTextDto?>> ReadArchiveTextAsync(FsReadArchiveTextParams request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Reading inside archives isn't available from this host.");

    Task<string?> KvGetAsync(string key, CancellationToken cancellationToken = default);

    Task KvSetAsync(string key, string value, CancellationToken cancellationToken = default);

    Task KvDeleteAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>HTTPS GET through the host, limited to the hosts in the plugin's net.http scope.</summary>
    Task<NetFetchResult> NetFetchAsync(string url, string? saveTo = null, long maxBytes = 64L * 1024 * 1024, CancellationToken cancellationToken = default);

    /// <summary>
    /// A brokered HTTPS request with a method, headers, a text or file body, and optionally the user's saved credential
    /// (by setting name; the host adds it and the plugin never sees it).
    /// </summary>
    Task<NetFetchResult> SendAsync(NetFetchParams request, CancellationToken cancellationToken = default);
}

public abstract class PluginBase
{
    private IHostApi? _host;

    /// <summary>The ModIt host. Available once the plugin has been initialized.</summary>
    protected IHostApi Host => _host ?? throw new InvalidOperationException("The host is not connected yet.");

    /// <summary>Permissions the user granted (may be fewer than the manifest requests).</summary>
    public IReadOnlyList<string> GrantedPermissions { get; private set; } = [];

    /// <summary>The user's values for the plugin's non-secret settings (declared in plugin.json).</summary>
    public IReadOnlyDictionary<string, string> Settings { get; private set; } = new Dictionary<string, string>();

    protected virtual IEnumerable<string> Capabilities => [];

    /// <summary>
    /// The plugin's private writable folder (the only folder it can write to). Files saved by host/net.fetch with
    /// SaveTo land here. Set by the host as MODIT_PLUGIN_DATA (TEMP is rewritten by Windows for sandboxed processes).
    /// </summary>
    protected static string DataDirectory =>
        Environment.GetEnvironmentVariable("MODIT_PLUGIN_DATA") ?? Environment.GetEnvironmentVariable("TEMP") ?? Path.GetTempPath();

    internal IEnumerable<string> GetCapabilities() => Capabilities;

    internal void Attach(IHostApi host, IReadOnlyList<string> granted, IReadOnlyDictionary<string, string>? settings = null)
    {
        _host = host;
        GrantedPermissions = granted;
        Settings = settings ?? new Dictionary<string, string>();
    }

    /// <summary>Handles methods the SDK doesn't know. Default: method not found.</summary>
    protected internal virtual Task<JsonNode?> OnRequestAsync(string method, JsonNode? parameters, CancellationToken cancellationToken) =>
        throw new RpcErrorException(RpcErrorCodes.MethodNotFound, $"Method '{method}' is not implemented by this plugin.");
}

/// <summary>Base class for game integration plugins (GAME_INTEGRATION_SPEC.md §2).</summary>
public abstract class GamePlugin : PluginBase
{
    protected override IEnumerable<string> Capabilities => ["game.describe", "game.planInstall"];

    public abstract Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken);

    public abstract Task<PlanInstallResult> PlanInstallAsync(PlanInstallParams request, CancellationToken cancellationToken);

    /// <summary>Optional: files to write at deploy time (set GameTypeInfo.GeneratesFiles). Default: none.</summary>
    public virtual Task<GenerateFilesResult> GenerateFilesAsync(GenerateFilesParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new GenerateFilesResult());

    /// <summary>Optional: how to set up an installation ModIt manages (set GameTypeInfo.Managed). Default: not supported.</summary>
    public virtual Task<GameSetupResult> SetupAsync(GameSetupParams request, CancellationToken cancellationToken) =>
        throw new RpcErrorException(RpcErrorCodes.MethodNotFound, "This game plugin can't set up installations.");

    /// <summary>Optional: the game's own pictures in its install folder (set GameArtworkDto.FromGameFiles). Default: none.</summary>
    public virtual Task<GameArtworkResult> ArtworkAsync(GameArtworkParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new GameArtworkResult());

    /// <summary>Optional: reads an editable document (GameTypeInfo.Documents). Default: none.</summary>
    public virtual Task<GameReadDocumentResult> ReadDocumentAsync(GameReadDocumentParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new GameReadDocumentResult([]));

    /// <summary>Optional: turns a document's edited rows into file contents.</summary>
    public virtual Task<GameWriteDocumentResult> WriteDocumentAsync(GameWriteDocumentParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new GameWriteDocumentResult([]));

    /// <summary>Optional: choices for a setting that depends on others (GameSettingDto.OptionsFrom). Default: none.</summary>
    public virtual Task<GameSettingOptionsResult> SettingOptionsAsync(GameSettingOptionsParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new GameSettingOptionsResult([]));

    /// <summary>Optional: reads another mod manager's folder for this game (set GameTypeInfo.ManagerImport). Default: not supported.</summary>
    public virtual Task<GameReadManagerFolderResult> ReadManagerFolderAsync(GameReadManagerFolderParams request, CancellationToken cancellationToken) =>
        throw new RpcErrorException(RpcErrorCodes.MethodNotFound, "This game plugin can't read other mod managers' folders.");

    /// <summary>Optional: reads the game's logs and crash logs (set GameTypeInfo.LogsFolder). Default: nothing found.</summary>
    public virtual Task<GameReadLogsResult> ReadLogsAsync(GameReadLogsParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new GameReadLogsResult());

    /// <summary>Optional: which mod-site version to recommend for a version fix. Default: the newest when no range is given.</summary>
    public virtual Task<GamePickVersionResult> PickVersionAsync(GamePickVersionParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new GamePickVersionResult(request.Range is null ? request.Candidates.FirstOrDefault() : null));
}

/// <summary>Base class for mod source plugins (MOD_SOURCE_INTEGRATION_SPEC.md §3).</summary>
public abstract class SourcePlugin : PluginBase
{
    protected override IEnumerable<string> Capabilities => ["source.describe", "source.search", "source.resolve", "source.download"];

    public abstract Task<SourceDescribeResult> DescribeAsync(CancellationToken cancellationToken);

    public abstract Task<SourceSearchResult> SearchAsync(SourceSearchParams request, CancellationToken cancellationToken);

    public abstract Task<SourceReleaseDto> ResolveAsync(SourceResolveParams request, CancellationToken cancellationToken);

    /// <summary>Versions of a package that suit the game, newest first (optional; none by default).</summary>
    public virtual Task<SourceVersionsResult> VersionsAsync(SourceVersionsParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new SourceVersionsResult([]));

    /// <summary>Every file on a package's page (optional: set SourceDescribeResult.ListsFiles; none by default).</summary>
    public virtual Task<SourceFilesResult> FilesAsync(SourceFilesParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new SourceFilesResult([]));

    /// <summary>Details of packages by id (optional; none by default).</summary>
    public virtual Task<SourcePackagesResult> PackagesAsync(SourcePackagesParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new SourcePackagesResult([]));

    /// <summary>Returns where the host may download the release from (the host downloads; plugins never write mod files).</summary>
    public abstract Task<DownloadTicket> DownloadAsync(SourceDownloadParams request, CancellationToken cancellationToken);

    /// <summary>Optional: reads another mod manager's profile (files under a host-issued handle).</summary>
    public virtual Task<SourceReadProfileResult> ReadProfileAsync(SourceReadProfileParams request, CancellationToken cancellationToken) =>
        throw new RpcErrorException(RpcErrorCodes.MethodNotFound, "This source can't import other managers' profiles.", ErrorCodes.NotSupported);

    /// <summary>Optional: reads a download link the site opened in ModIt (one of SourceDescribeResult.LinkSchemes).</summary>
    public virtual Task<SourceLinkDto> OpenLinkAsync(SourceOpenLinkParams request, CancellationToken cancellationToken) =>
        throw new RpcErrorException(RpcErrorCodes.MethodNotFound, "This source doesn't open links.", ErrorCodes.NotSupported);

    /// <summary>Optional: posts a mod (set SourceDescribeResult.CanPublish). The file is readable through request.FileHandle.</summary>
    public virtual Task<SourcePublishResult> PublishAsync(SourcePublishParams request, CancellationToken cancellationToken) =>
        throw new RpcErrorException(RpcErrorCodes.MethodNotFound, "This source doesn't accept posted mods.", ErrorCodes.NotSupported);
}

/// <summary>Runs a plugin: JSON-RPC over stdin/stdout, handshake, dispatch, and orderly shutdown.</summary>
public static class PluginRuntime
{
    public static Task<int> RunAsync(PluginBase plugin) =>
        RunAsync(plugin, Console.OpenStandardInput(), Console.OpenStandardOutput(), redirectConsole: true);

    /// <summary>Runs over arbitrary streams (used by tests to host a plugin in-process).</summary>
    public static async Task<int> RunAsync(PluginBase plugin, Stream input, Stream output, bool redirectConsole = false)
    {
        if (redirectConsole)
        {
            // stdout carries the protocol; anything a plugin prints must not corrupt it.
            Console.SetOut(Console.Error);
        }

        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonRpcConnection? connection = null;
        connection = new JsonRpcConnection(input, output, (method, parameters, ct) => Handle(plugin, connection!, method, parameters, ct));
        connection.Closed += _ => exit.TrySetResult(0);
        connection.Notification += (method, _) =>
        {
            if (method == Methods.Exit)
            {
                exit.TrySetResult(0);
            }
        };
        connection.Start();
        var code = await exit.Task.ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
        return code;
    }

    private static async Task<JsonNode?> Handle(PluginBase plugin, JsonRpcConnection connection, string method, JsonNode? parameters, CancellationToken ct)
    {
        switch (method)
        {
            case Methods.Initialize:
            {
                var p = Deserialize<InitializeParams>(parameters);
                plugin.Attach(new HostApi(connection), p.GrantedPermissions, p.Settings);
                return Serialize(new InitializeResult(ApiVersion.Current, plugin.GetCapabilities().ToList()));
            }

            case Methods.Ping:
                return JsonValue.Create("pong");
            case Methods.Shutdown:
                return null;
            case Methods.GameDescribe when plugin is GamePlugin game:
                return Serialize(await game.DescribeAsync(ct).ConfigureAwait(false));
            case Methods.GamePlanInstall when plugin is GamePlugin game:
                return Serialize(await game.PlanInstallAsync(Deserialize<PlanInstallParams>(parameters), ct).ConfigureAwait(false));
            case Methods.GameGenerateFiles when plugin is GamePlugin game:
                return Serialize(await game.GenerateFilesAsync(Deserialize<GenerateFilesParams>(parameters), ct).ConfigureAwait(false));
            case Methods.GameSetup when plugin is GamePlugin game:
                return Serialize(await game.SetupAsync(Deserialize<GameSetupParams>(parameters), ct).ConfigureAwait(false));
            case Methods.GameArtwork when plugin is GamePlugin game:
                return Serialize(await game.ArtworkAsync(Deserialize<GameArtworkParams>(parameters), ct).ConfigureAwait(false));
            case Methods.GameReadLogs when plugin is GamePlugin game:
                return Serialize(await game.ReadLogsAsync(Deserialize<GameReadLogsParams>(parameters), ct).ConfigureAwait(false));
            case Methods.GameReadDocument when plugin is GamePlugin game:
                return Serialize(await game.ReadDocumentAsync(Deserialize<GameReadDocumentParams>(parameters), ct).ConfigureAwait(false));
            case Methods.GameWriteDocument when plugin is GamePlugin game:
                return Serialize(await game.WriteDocumentAsync(Deserialize<GameWriteDocumentParams>(parameters), ct).ConfigureAwait(false));
            case Methods.GameSettingOptions when plugin is GamePlugin game:
                return Serialize(await game.SettingOptionsAsync(Deserialize<GameSettingOptionsParams>(parameters), ct).ConfigureAwait(false));
            case Methods.GameReadManagerFolder when plugin is GamePlugin game:
                return Serialize(await game.ReadManagerFolderAsync(Deserialize<GameReadManagerFolderParams>(parameters), ct).ConfigureAwait(false));
            case Methods.GamePickVersion when plugin is GamePlugin game:
                return Serialize(await game.PickVersionAsync(Deserialize<GamePickVersionParams>(parameters), ct).ConfigureAwait(false));
            case Methods.SourceDescribe when plugin is SourcePlugin source:
                return Serialize(await source.DescribeAsync(ct).ConfigureAwait(false));
            case Methods.SourceSearch when plugin is SourcePlugin source:
                return Serialize(await source.SearchAsync(Deserialize<SourceSearchParams>(parameters), ct).ConfigureAwait(false));
            case Methods.SourceResolve when plugin is SourcePlugin source:
                return Serialize(await source.ResolveAsync(Deserialize<SourceResolveParams>(parameters), ct).ConfigureAwait(false));
            case Methods.SourcePackages when plugin is SourcePlugin source:
                return Serialize(await source.PackagesAsync(Deserialize<SourcePackagesParams>(parameters), ct).ConfigureAwait(false));
            case Methods.SourceVersions when plugin is SourcePlugin source:
                return Serialize(await source.VersionsAsync(Deserialize<SourceVersionsParams>(parameters), ct).ConfigureAwait(false));
            case Methods.SourceFiles when plugin is SourcePlugin source:
                return Serialize(await source.FilesAsync(Deserialize<SourceFilesParams>(parameters), ct).ConfigureAwait(false));
            case Methods.SourceDownload when plugin is SourcePlugin source:
                return Serialize(await source.DownloadAsync(Deserialize<SourceDownloadParams>(parameters), ct).ConfigureAwait(false));
            case Methods.SourceOpenLink when plugin is SourcePlugin source:
                return Serialize(await source.OpenLinkAsync(Deserialize<SourceOpenLinkParams>(parameters), ct).ConfigureAwait(false));
            case Methods.SourceReadProfile when plugin is SourcePlugin source:
                return Serialize(await source.ReadProfileAsync(Deserialize<SourceReadProfileParams>(parameters), ct).ConfigureAwait(false));
            case Methods.SourcePublish when plugin is SourcePlugin source:
                return Serialize(await source.PublishAsync(Deserialize<SourcePublishParams>(parameters), ct).ConfigureAwait(false));
            default:
                return await plugin.OnRequestAsync(method, parameters, ct).ConfigureAwait(false);
        }
    }

    public static T Deserialize<T>(JsonNode? node) =>
        node is null ? throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Missing parameters for {typeof(T).Name}.") : StrictRead<T>(node);

    private static T StrictRead<T>(JsonNode node)
    {
        try
        {
            var value = node.Deserialize<T>(JsonRpcConnection.JsonOptions) ?? throw new JsonException("empty");
            ProtocolJson.EnsureNoNulls(value);
            return value;
        }
        catch (JsonException ex)
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Invalid parameters for {typeof(T).Name}: {ex.Message}");
        }
    }

    public static JsonNode? Serialize<T>(T value) => JsonSerializer.SerializeToNode(value, JsonRpcConnection.JsonOptions);

    private sealed class HostApi(JsonRpcConnection connection) : IHostApi
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        public Task LogAsync(string level, string message, CancellationToken cancellationToken = default) =>
            connection.NotifyAsync(Methods.HostLog, new LogParams(level, message), cancellationToken);

        public async Task<FsReadTextResult> ReadTextAsync(string handle, string path, int maxBytes = 1024 * 1024, CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync<FsReadTextResult>(Methods.HostFsReadText, new FsReadTextParams(handle, path, maxBytes), Timeout, cancellationToken).ConfigureAwait(false))!;

        public async Task<FsReadBytesResult> ReadBytesAsync(string handle, string path, long offset, int length, CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync<FsReadBytesResult>(Methods.HostFsReadBytes, new FsReadBytesParams(handle, path, offset, length), Timeout, cancellationToken).ConfigureAwait(false))!;

        public async Task<IReadOnlyList<FsReadBytesResult?>> ReadBytesManyAsync(string handle, IReadOnlyList<string> paths, long offset, int length, CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync<FsReadBytesManyResult>(Methods.HostFsReadBytesMany, new FsReadBytesManyParams(handle, paths, offset, length), Timeout, cancellationToken).ConfigureAwait(false))!.Results;

        public async Task<IReadOnlyList<ArchiveTextDto?>> ReadArchiveTextAsync(FsReadArchiveTextParams request, CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync<FsReadArchiveTextResult>(Methods.HostFsReadArchiveText, request, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false))!.Results;

        public async Task<IReadOnlyList<string>> ListAsync(string handle, string path = "", CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync<FsListResult>(Methods.HostFsList, new FsListParams(handle, path), Timeout, cancellationToken).ConfigureAwait(false))!.Entries;

        public async Task<string?> KvGetAsync(string key, CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync(Methods.HostKvGet, new KvGetParams(key), Timeout, cancellationToken).ConfigureAwait(false))?.GetValue<string>();

        public Task KvSetAsync(string key, string value, CancellationToken cancellationToken = default) =>
            connection.RequestAsync(Methods.HostKvSet, new KvSetParams(key, value), Timeout, cancellationToken);

        public Task KvDeleteAsync(string key, CancellationToken cancellationToken = default) =>
            connection.RequestAsync(Methods.HostKvDelete, new KvGetParams(key), Timeout, cancellationToken);

        public async Task<NetFetchResult> NetFetchAsync(string url, string? saveTo = null, long maxBytes = 64L * 1024 * 1024, CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync<NetFetchResult>(Methods.HostNetFetch, new NetFetchParams(url, saveTo, maxBytes), TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false))!;

        public async Task<NetFetchResult> SendAsync(NetFetchParams request, CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync<NetFetchResult>(Methods.HostNetFetch, request, request.BodyHandle is null ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(65), cancellationToken).ConfigureAwait(false))!;
    }
}
