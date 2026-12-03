using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace ModIt.Desktop.Services;

/// <summary>
/// Hands a download link to a ModIt that's already running, so clicking a link on a site doesn't start a second copy.
/// One pipe per data folder, open to the current Windows user only. A link received is never acted on by itself: the
/// receiving ModIt shows the user what it asks for and installs only when they confirm.
/// </summary>
public sealed class LinkPipe : IAsyncDisposable
{
    private const int MaxLinkLength = 2048;
    private readonly string _name;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    public LinkPipe(string home) => _name = NameFor(home);

    /// <summary>"ModIt-links-" plus a hash of the data folder (so separate --home copies each get their own).</summary>
    public static string NameFor(string home) =>
        "ModIt-links-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(home).TrimEnd('\\', '/').ToUpperInvariant())))[..24];

    /// <summary>Sends a link to the ModIt running with this data folder; false when none is running.</summary>
    public static bool TrySend(string home, string link, int timeoutMs = 1500)
    {
        if (link.Length is 0 or > MaxLinkLength)
        {
            return false;
        }

        try
        {
            using var client = new NamedPipeClientStream(".", NameFor(home), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            var bytes = Encoding.UTF8.GetBytes(link + "\n");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Starts listening; each link received is passed to <paramref name="received"/> (on a background thread).</summary>
    public void Start(Action<string> received)
    {
        _loop = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    if (await ReadLinkAsync(server, _stop.Token).ConfigureAwait(false) is { } link)
                    {
                        received(link);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    // Another ModIt already listens on this pipe, or a sender went away: try again shortly.
                    await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
                }
            }
        });
    }

    /// <summary>One line, at most 2,048 characters; anything longer or with control characters is dropped.</summary>
    internal static async Task<string?> ReadLinkAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxLinkLength + 2];
        var length = 0;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            int read;
            while (length < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(length), timeout.Token).ConfigureAwait(false)) > 0)
            {
                length += read;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null; // a sender that never finished
        }

        var text = Encoding.UTF8.GetString(buffer, 0, length).TrimEnd('\n', '\r');
        return text.Length is > 0 and <= MaxLinkLength && !text.Any(char.IsControl) ? text : null;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _stop.Dispose();
    }
}
