using System.Net;
using System.Security.Cryptography;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

public sealed class NetworkDeniedException(string message) : Exception(message);

/// <summary>
/// The only way plugins reach the network: HTTPS GETs to hosts in the plugin's declared net.http scope.
/// Redirects are followed manually so every hop is checked against the scope; bodies are size-limited.
/// </summary>
public sealed class ScopedHttp
{
    private const int MaxRedirects = 5;
    private readonly HttpClient _client;

    public ScopedHttp(HttpMessageHandler? handler, string userAgent)
    {
        _client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = TimeSpan.FromMinutes(5),
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }

    /// <summary>Sends a GET, following in-scope redirects. Caller disposes the response.</summary>
    public async Task<HttpResponseMessage> GetAsync(string url, IReadOnlyList<string> scope, CancellationToken cancellationToken)
    {
        var uri = new Uri(url, UriKind.Absolute);
        for (var hop = 0; ; hop++)
        {
            if (!ManifestValidator.HostInScope(uri, scope))
            {
                throw new NetworkDeniedException($"'{uri.Scheme}://{uri.Host}' is not in the plugin's allowed hosts ({string.Join(", ", scope)}).");
            }

            var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect && response.Headers.Location is not null)
            {
                if (hop >= MaxRedirects)
                {
                    response.Dispose();
                    throw new NetworkDeniedException("Too many redirects.");
                }

                var next = response.Headers.Location!;
                uri = next.IsAbsoluteUri ? next : new Uri(uri, next);
                response.Dispose();
                continue;
            }

            return response;
        }
    }

    /// <summary>Downloads to a file with a size cap; returns (bytes, sha256 hex).</summary>
    public async Task<(long Bytes, string Sha256)> DownloadAsync(string url, IReadOnlyList<string> scope, string path, long maxBytes,
        IProgress<(long Done, long? Total)>? progress, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(url, scope, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Download failed: HTTP {(int)response.StatusCode} from {response.RequestMessage?.RequestUri?.Host}.");
        }

        var total = response.Content.Headers.ContentLength;
        if (total > maxBytes)
        {
            throw new NetworkDeniedException($"Download is {total:N0} bytes; the limit is {maxBytes:N0}.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".part";
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long done = 0;
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    done += read;
                    if (done > maxBytes)
                    {
                        throw new NetworkDeniedException($"Download exceeded the {maxBytes:N0}-byte limit.");
                    }

                    sha.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    progress?.Report((done, total));
                }
            }

            File.Move(temp, path, overwrite: true);
            return (done, Convert.ToHexStringLower(sha.GetHashAndReset()));
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>Reads a text body (≤ maxBytes).</summary>
    public async Task<(int Status, string Text)> GetTextAsync(string url, IReadOnlyList<string> scope, int maxBytes, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(url, scope, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[1 << 15];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new NetworkDeniedException($"Response exceeded the {maxBytes:N0}-byte limit; use SaveTo for large data.");
            }

            buffer.Write(chunk, 0, read);
        }

        return ((int)response.StatusCode, System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
    }
}
