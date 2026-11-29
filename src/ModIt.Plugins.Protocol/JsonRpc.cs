using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModIt.Plugins.Protocol;

/// <summary>LSP-style framing: "Content-Length: N\r\n\r\n" followed by N bytes of UTF-8 JSON.</summary>
public static class MessageFraming
{
    public const int MaxMessageBytes = 16 * 1024 * 1024;

    public static async Task WriteAsync(Stream stream, byte[] body, CancellationToken cancellationToken)
    {
        if (body.Length > MaxMessageBytes)
        {
            throw new ProtocolException($"Message of {body.Length:N0} bytes exceeds the {MaxMessageBytes:N0}-byte limit.");
        }

        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns null at clean end of stream.</summary>
    public static async Task<byte[]?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        int? length = null;
        while (true)
        {
            var line = await ReadHeaderLineAsync(stream, cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                return null;
            }

            if (line.Length == 0)
            {
                break;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(line[(colon + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 0)
                {
                    throw new ProtocolException("Invalid Content-Length header.");
                }

                length = n;
            }
        }

        if (length is not int size)
        {
            throw new ProtocolException("Message without Content-Length header.");
        }

        if (size > MaxMessageBytes)
        {
            throw new ProtocolException($"Message of {size:N0} bytes exceeds the {MaxMessageBytes:N0}-byte limit.");
        }

        var buffer = new byte[size];
        await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer;
    }

    private static async Task<string?> ReadHeaderLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>(32);
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return bytes.Count == 0 ? null : throw new ProtocolException("Stream ended inside a message header.");
            }

            if (one[0] == '\n')
            {
                if (bytes.Count > 0 && bytes[^1] == '\r')
                {
                    bytes.RemoveAt(bytes.Count - 1);
                }

                return Encoding.ASCII.GetString(bytes.ToArray());
            }

            bytes.Add(one[0]);
            if (bytes.Count > 1024)
            {
                throw new ProtocolException("Message header line too long.");
            }
        }
    }
}

public class ProtocolException(string message) : Exception(message);

/// <summary>A JSON-RPC error returned by the other side.</summary>
public sealed class RemoteRpcException(int code, string message, string? moditCode) : Exception(message)
{
    public int Code { get; } = code;

    /// <summary>ModIt error code from error.data.code (e.g. MIT-PLUGIN-PERMISSION-DENIED).</summary>
    public string? ModItCode { get; } = moditCode;
}

/// <summary>Thrown by request handlers to return a structured error to the caller.</summary>
public sealed class RpcErrorException(int code, string message, string? moditCode = null) : Exception(message)
{
    public int Code { get; } = code;

    public string? ModItCode { get; } = moditCode;
}

public sealed class ConnectionLostException(string message) : Exception(message);

public static class RpcErrorCodes
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;
    public const int RequestCancelled = -32800;
    public const int ApplicationError = -32000;
}

public delegate Task<JsonNode?> RpcRequestHandler(string method, JsonNode? parameters, CancellationToken cancellationToken);

/// <summary>
/// Minimal, dependency-free JSON-RPC 2.0 peer over a pair of streams. Both sides may send requests and
/// notifications. Supports cancellation ($/cancelRequest), per-request timeouts, and a bound on concurrently
/// executing incoming requests.
/// </summary>
public sealed class JsonRpcConnection : IAsyncDisposable
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly RpcRequestHandler _handler;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _concurrency;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _incoming = new();
    private readonly CancellationTokenSource _shutdown = new();
    private long _nextId;
    private Task? _readLoop;
    private string? _closeReason;

    public JsonRpcConnection(Stream input, Stream output, RpcRequestHandler handler, int maxConcurrentIncoming = 64)
    {
        _input = input;
        _output = output;
        _handler = handler;
        _concurrency = new SemaphoreSlim(maxConcurrentIncoming, maxConcurrentIncoming);
    }

    /// <summary>Raised once when the connection ends (stream closed or protocol violation), with the reason.</summary>
    public event Action<string>? Closed;

    /// <summary>Raised for incoming notifications (no response expected).</summary>
    public event Action<string, JsonNode?>? Notification;

    public bool IsClosed => _closeReason is not null;

    public void Start() => _readLoop ??= Task.Run(ReadLoopAsync);

    public async Task<T?> RequestAsync<T>(string method, object? parameters, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var node = await RequestAsync(method, parameters, timeout, cancellationToken).ConfigureAwait(false);
        return node is null ? default : node.Deserialize<T>(JsonOptions);
    }

    public async Task<JsonNode?> RequestAsync(string method, object? parameters, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (_closeReason is not null)
        {
            throw new ConnectionLostException($"Connection closed: {_closeReason}");
        }

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = ToNode(parameters),
        };

        try
        {
            await SendAsync(message, cancellationToken).ConfigureAwait(false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            try
            {
                return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _ = NotifyAsync("$/cancelRequest", new { id });
                throw new TimeoutException($"'{method}' did not answer within {timeout.TotalSeconds:0.#} s.");
            }
            catch (OperationCanceledException)
            {
                _ = NotifyAsync("$/cancelRequest", new { id });
                throw;
            }
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public Task NotifyAsync(string method, object? parameters, CancellationToken cancellationToken = default) =>
        SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = ToNode(parameters) }, cancellationToken);

    private static JsonNode? ToNode(object? value) =>
        value switch
        {
            null => null,
            JsonNode n => n,
            _ => JsonSerializer.SerializeToNode(value, value.GetType(), JsonOptions),
        };

    private async Task SendAsync(JsonObject message, CancellationToken cancellationToken)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString(JsonOptions));
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MessageFraming.WriteAsync(_output, body, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Close("write failed: " + ex.Message);
            throw new ConnectionLostException($"Connection closed: {_closeReason}");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                var body = await MessageFraming.ReadAsync(_input, _shutdown.Token).ConfigureAwait(false);
                if (body is null)
                {
                    Close("the other side closed the connection");
                    return;
                }

                JsonObject message;
                try
                {
                    message = JsonNode.Parse(body)?.AsObject() ?? throw new ProtocolException("Empty message.");
                }
                catch (JsonException ex)
                {
                    Close("invalid JSON: " + ex.Message);
                    return;
                }

                Dispatch(message);
            }
        }
        catch (OperationCanceledException)
        {
            Close("connection disposed");
        }
        catch (Exception ex) when (ex is ProtocolException or IOException or EndOfStreamException or ObjectDisposedException or InvalidOperationException)
        {
            Close(ex.Message);
        }
    }

    private void Dispatch(JsonObject message)
    {
        var hasMethod = message.TryGetPropertyValue("method", out var methodNode) && methodNode is JsonValue;
        var hasId = message.TryGetPropertyValue("id", out var idNode) && idNode is not null;

        if (!hasMethod && hasId)
        {
            // Response to one of our requests.
            if (idNode is JsonValue v && v.TryGetValue<long>(out var id) && _pending.TryGetValue(id, out var tcs))
            {
                if (message.TryGetPropertyValue("error", out var error) && error is JsonObject err)
                {
                    var code = err["code"]?.GetValue<int>() ?? RpcErrorCodes.InternalError;
                    var text = err["message"]?.GetValue<string>() ?? "error";
                    var moditCode = err["data"]?["code"]?.GetValue<string>();
                    tcs.TrySetException(new RemoteRpcException(code, text, moditCode));
                }
                else
                {
                    tcs.TrySetResult(message["result"]?.DeepClone());
                }
            }

            return;
        }

        if (!hasMethod)
        {
            return; // ignore malformed
        }

        var method = methodNode!.GetValue<string>();
        var parameters = message["params"]?.DeepClone();
        if (!hasId)
        {
            if (method == "$/cancelRequest")
            {
                var key = parameters?["id"]?.ToJsonString();
                if (key is not null && _incoming.TryGetValue(key, out var cts))
                {
                    cts.Cancel();
                }
            }
            else
            {
                Notification?.Invoke(method, parameters);
            }

            return;
        }

        _ = HandleRequestAsync(idNode!.DeepClone(), method, parameters);
    }

    private async Task HandleRequestAsync(JsonNode id, string method, JsonNode? parameters)
    {
        var key = id.ToJsonString();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _incoming[key] = cts;
        JsonObject response;
        if (!await _concurrency.WaitAsync(0).ConfigureAwait(false))
        {
            response = Error(id, RpcErrorCodes.ApplicationError, "Too many concurrent requests.", "MIT-RPC-BUSY");
        }
        else
        {
            try
            {
                var result = await _handler(method, parameters, cts.Token).ConfigureAwait(false);
                response = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
            }
            catch (RpcErrorException ex)
            {
                response = Error(id, ex.Code, ex.Message, ex.ModItCode);
            }
            catch (OperationCanceledException)
            {
                response = Error(id, RpcErrorCodes.RequestCancelled, "Request cancelled.", null);
            }
            catch (JsonException ex)
            {
                response = Error(id, RpcErrorCodes.InvalidParams, "Invalid parameters: " + ex.Message, null);
            }
            catch (Exception ex)
            {
                response = Error(id, RpcErrorCodes.InternalError, ex.Message, null);
            }
            finally
            {
                _concurrency.Release();
            }
        }

        _incoming.TryRemove(key, out _);
        try
        {
            await SendAsync(response, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ConnectionLostException)
        {
        }
    }

    private static JsonObject Error(JsonNode id, int code, string message, string? moditCode)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (moditCode is not null)
        {
            error["data"] = new JsonObject { ["code"] = moditCode };
        }

        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = error };
    }

    private void Close(string reason)
    {
        if (Interlocked.CompareExchange(ref _closeReason, reason, null) is not null)
        {
            return;
        }

        foreach (var (_, tcs) in _pending)
        {
            tcs.TrySetException(new ConnectionLostException($"Connection closed: {reason}"));
        }

        Closed?.Invoke(reason);
    }

    public async ValueTask DisposeAsync()
    {
        Close("connection disposed");
        await _shutdown.CancelAsync().ConfigureAwait(false);
        if (_readLoop is not null)
        {
            try
            {
                await _readLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // A blocking pipe read can't be cancelled; the stream owner disposes the pipe.
            }
        }

        _shutdown.Dispose();
    }
}
