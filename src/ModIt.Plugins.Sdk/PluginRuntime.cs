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

    Task<string?> KvGetAsync(string key, CancellationToken cancellationToken = default);

    Task KvSetAsync(string key, string value, CancellationToken cancellationToken = default);

    Task KvDeleteAsync(string key, CancellationToken cancellationToken = default);
}

public abstract class PluginBase
{
    private IHostApi? _host;

    /// <summary>The ModIt host. Available once the plugin has been initialized.</summary>
    protected IHostApi Host => _host ?? throw new InvalidOperationException("The host is not connected yet.");

    /// <summary>Permissions the user granted (may be fewer than the manifest requests).</summary>
    public IReadOnlyList<string> GrantedPermissions { get; private set; } = [];

    protected virtual IEnumerable<string> Capabilities => [];

    internal IEnumerable<string> GetCapabilities() => Capabilities;

    internal void Attach(IHostApi host, IReadOnlyList<string> granted)
    {
        _host = host;
        GrantedPermissions = granted;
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
                plugin.Attach(new HostApi(connection), p.GrantedPermissions);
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
            default:
                return await plugin.OnRequestAsync(method, parameters, ct).ConfigureAwait(false);
        }
    }

    public static T Deserialize<T>(JsonNode? node) =>
        node.Deserialize<T>(JsonRpcConnection.JsonOptions) ?? throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Missing parameters for {typeof(T).Name}.");

    public static JsonNode? Serialize<T>(T value) => JsonSerializer.SerializeToNode(value, JsonRpcConnection.JsonOptions);

    private sealed class HostApi(JsonRpcConnection connection) : IHostApi
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        public Task LogAsync(string level, string message, CancellationToken cancellationToken = default) =>
            connection.NotifyAsync(Methods.HostLog, new LogParams(level, message), cancellationToken);

        public async Task<FsReadTextResult> ReadTextAsync(string handle, string path, int maxBytes = 1024 * 1024, CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync<FsReadTextResult>(Methods.HostFsReadText, new FsReadTextParams(handle, path, maxBytes), Timeout, cancellationToken).ConfigureAwait(false))!;

        public async Task<IReadOnlyList<string>> ListAsync(string handle, string path = "", CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync<FsListResult>(Methods.HostFsList, new FsListParams(handle, path), Timeout, cancellationToken).ConfigureAwait(false))!.Entries;

        public async Task<string?> KvGetAsync(string key, CancellationToken cancellationToken = default) =>
            (await connection.RequestAsync(Methods.HostKvGet, new KvGetParams(key), Timeout, cancellationToken).ConfigureAwait(false))?.GetValue<string>();

        public Task KvSetAsync(string key, string value, CancellationToken cancellationToken = default) =>
            connection.RequestAsync(Methods.HostKvSet, new KvSetParams(key, value), Timeout, cancellationToken);

        public Task KvDeleteAsync(string key, CancellationToken cancellationToken = default) =>
            connection.RequestAsync(Methods.HostKvDelete, new KvGetParams(key), Timeout, cancellationToken);
    }
}
