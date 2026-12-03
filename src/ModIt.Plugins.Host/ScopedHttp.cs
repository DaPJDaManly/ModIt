using System.Net;
using System.Security.Cryptography;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

public sealed class NetworkDeniedException(string message) : Exception(message);

/// <summary>
/// A saved credential: sent as a bearer Authorization header, or in the header its manifest setting names (e.g. "apikey").
/// Only ever sent to the request's own host.
/// </summary>
public sealed record HttpCredential(string Value, string? Header = null)
{
    public static implicit operator HttpCredential?(string? value) => value is null ? null : new HttpCredential(value);

    public override string ToString() => "HttpCredential { (hidden) }";
}

/// <summary>A text response, with the rate-limit headers a site sent (see <see cref="ScopedHttp.LimitHeaders"/>).</summary>
public sealed record TextResponse(int Status, string Text, IReadOnlyDictionary<string, string> Limits);

/// <summary>
/// The only way plugins reach the network: HTTPS GETs to hosts in the plugin's declared net.http scope.
/// Redirects are followed manually so every hop is checked against the scope; bodies are size-limited.
/// </summary>
public sealed class ScopedHttp
{
    private const int MaxRedirects = 5;
    private readonly HttpClient _client;

    /// <param name="applicationName">Sent as Application-Name (with Application-Version) on every request, as some sites ask
    /// apps to identify themselves; plugins can't set or change these headers.</param>
    public ScopedHttp(HttpMessageHandler? handler, string userAgent, string? applicationName = null, string? applicationVersion = null)
    {
        _client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = TimeSpan.FromHours(1), // uploads of large mods; ordinary requests are bounded by their callers
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        if (applicationName is not null && applicationVersion is not null)
        {
            _client.DefaultRequestHeaders.Add("Application-Name", applicationName);
            _client.DefaultRequestHeaders.Add("Application-Version", applicationVersion);
        }
    }

    /// <summary>Sends a GET, following in-scope redirects. Caller disposes the response.</summary>
    public Task<HttpResponseMessage> GetAsync(string url, IReadOnlyList<string> scope, CancellationToken cancellationToken, HttpCredential? bearerToken = null) =>
        SendAsync(HttpMethod.Get, new Uri(url, UriKind.Absolute), scope, null, null, bearerToken, cancellationToken);

    /// <summary>
    /// Sends a request. Every hop must be in scope. Only GETs follow redirects (other methods return the 3xx as is).
    /// A bearer token is sent only to the original host; it is never forwarded to another host on a redirect.
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, IReadOnlyList<string> scope, IReadOnlyDictionary<string, string>? headers,
        HttpContent? content, HttpCredential? bearerToken, CancellationToken cancellationToken)
    {
        var uri = url;
        var authHost = url.IdnHost;
        for (var hop = 0; ; hop++)
        {
            if (!ManifestValidator.HostInScope(uri, scope))
            {
                throw new NetworkDeniedException($"'{uri.Scheme}://{uri.Host}' is not in the plugin's allowed hosts ({string.Join(", ", scope)}).");
            }

            using var request = new HttpRequestMessage(hop == 0 ? method : HttpMethod.Get, uri);
            foreach (var (name, value) in headers ?? new Dictionary<string, string>())
            {
                if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    content?.Headers.Remove("Content-Type");
                    content?.Headers.TryAddWithoutValidation("Content-Type", value);
                }
                else
                {
                    request.Headers.TryAddWithoutValidation(name, value);
                }
            }

            if (bearerToken is not null && string.Equals(uri.IdnHost, authHost, StringComparison.OrdinalIgnoreCase))
            {
                if (bearerToken.Header is { } header)
                {
                    request.Headers.TryAddWithoutValidation(header, bearerToken.Value);
                }
                else
                {
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearerToken.Value);
                }
            }

            if (hop == 0)
            {
                request.Content = content;
            }

            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (method == HttpMethod.Get &&
                response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther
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

    /// <summary>Sends a request and reads a text response (≤ maxBytes).</summary>
    public async Task<(int Status, string Text)> SendTextAsync(HttpMethod method, Uri url, IReadOnlyList<string> scope, IReadOnlyDictionary<string, string>? headers,
        HttpContent? content, HttpCredential? bearerToken, int maxBytes, CancellationToken cancellationToken)
    {
        var answer = await SendForTextAsync(method, url, scope, headers, content, bearerToken, maxBytes, cancellationToken).ConfigureAwait(false);
        return (answer.Status, answer.Text);
    }

    /// <summary>Sends a request and reads a text response (≤ maxBytes), keeping the rate-limit headers.</summary>
    public async Task<TextResponse> SendForTextAsync(HttpMethod method, Uri url, IReadOnlyList<string> scope, IReadOnlyDictionary<string, string>? headers,
        HttpContent? content, HttpCredential? bearerToken, int maxBytes, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(method, url, scope, headers, content, bearerToken, cancellationToken).ConfigureAwait(false);
        return new TextResponse((int)response.StatusCode, await ReadLimitedAsync(response, maxBytes, cancellationToken).ConfigureAwait(false), LimitHeaders(response));
    }

    /// <summary>
    /// The rate-limit headers of a response (X-RL-*, X-RateLimit-*, Retry-After), at most 12, short values only. No
    /// other response header is ever passed to a plugin.
    /// </summary>
    public static IReadOnlyDictionary<string, string> LimitHeaders(HttpResponseMessage response)
    {
        var limits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in response.Headers)
        {
            if (limits.Count >= 12)
            {
                break;
            }

            var isLimit = name.StartsWith("X-RL-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("X-RateLimit-", StringComparison.OrdinalIgnoreCase) ||
                          name.Equals("Retry-After", StringComparison.OrdinalIgnoreCase);
            var value = string.Join(", ", values);
            if (isLimit && name.Length <= 40 && value.Length <= 64 && !value.Any(char.IsControl))
            {
                limits[name] = value;
            }
        }

        return limits;
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, int maxBytes, CancellationToken cancellationToken)
    {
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

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Downloads to a file with a size cap; returns (bytes, sha256 hex).</summary>
    public async Task<(long Bytes, string Sha256)> DownloadAsync(string url, IReadOnlyList<string> scope, string path, long maxBytes,
        IProgress<(long Done, long? Total)>? progress, CancellationToken cancellationToken, HttpCredential? bearerToken = null)
    {
        using var response = await GetAsync(url, scope, cancellationToken, bearerToken).ConfigureAwait(false);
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
    public async Task<(int Status, string Text)> GetTextAsync(string url, IReadOnlyList<string> scope, int maxBytes, CancellationToken cancellationToken, HttpCredential? bearerToken = null)
    {
        using var response = await GetAsync(url, scope, cancellationToken, bearerToken).ConfigureAwait(false);
        return ((int)response.StatusCode, await ReadLimitedAsync(response, maxBytes, cancellationToken).ConfigureAwait(false));
    }
}
