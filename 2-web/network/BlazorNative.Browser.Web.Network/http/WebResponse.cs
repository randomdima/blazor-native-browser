namespace BlazorNative.Browser.Web.Network;

/// <summary>Where a response came from.</summary>
public enum CacheOutcome
{
    /// <summary>The network, not stored or not storable.</summary>
    Network,

    /// <summary>The network, and stored for later.</summary>
    Stored,

    /// <summary>The cache, fresh (or a <see cref="CacheMode.ForceCache"/> request), with no request sent.</summary>
    Hit,

    /// <summary>The cache, after the server answered a conditional request with 304.</summary>
    Revalidated,
}

/// <summary>
/// A response: where it came from after redirects (and through which), its status and headers, its media type and
/// charset, and its body as a stream that is read as it arrives (dispose it, or the response, when done).
/// </summary>
public sealed class WebResponse : IDisposable
{
    internal WebResponse(Uri url, int status, string reason, IReadOnlyList<KeyValuePair<string, string>> headers, Stream body)
        => (Url, Status, Reason, Headers, Body) = (url, status, reason, headers, body);

    /// <summary>The URL after redirects.</summary>
    public Uri Url { get; }

    /// <summary>The URLs redirected from, in order: the request's first; empty when there was no redirect.</summary>
    public IReadOnlyList<Uri> Redirects { get; internal init; } = [];

    /// <summary>The HTTP status; 200 for a file or a <c>data:</c> URL.</summary>
    public int Status { get; }

    public string Reason { get; }

    public bool IsSuccess => Status is >= 200 and < 300;

    /// <summary>The response's headers and its content's, in order, names as sent (a <c>file:</c> one has <c>Content-Type</c> only).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }

    public CacheOutcome Cache { get; internal init; }

    /// <summary>The body, decoded of its content coding, as it arrives.</summary>
    public Stream Body { get; }

    /// <summary>The media type, lower-case, without parameters; null when the response named none.</summary>
    public string MediaType => ContentType.MediaType;

    /// <summary>The <c>charset</c> parameter as sent; null when none.</summary>
    public string Charset => ContentType.Charset;

    private (string MediaType, string Charset) ContentType => ParseContentType(Header("Content-Type"));

    public Origin Origin => Origin.Of(Url);

    /// <summary>The first header named <paramref name="name"/> (case ignored); null when none.</summary>
    public string Header(string name)
    {
        foreach ((string key, string value) in Headers)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                return value;
        }
        return null;
    }

    /// <summary>The whole body; the stream is read to its end.</summary>
    public async Task<byte[]> ReadAllAsync(CancellationToken cancellation = default)
    {
        using var memory = new MemoryStream();
        await Body.CopyToAsync(memory, cancellation).ConfigureAwait(false);
        return memory.ToArray();
    }

    internal static (string MediaType, string Charset) ParseContentType(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return (null, null);
        string[] parts = value.Split(';');
        string type = parts[0].Trim().ToLowerInvariant();
        string charset = null;
        for (int i = 1; i < parts.Length; i++)
        {
            int equals = parts[i].IndexOf('=');
            if (equals > 0 && parts[i][..equals].Trim().Equals("charset", StringComparison.OrdinalIgnoreCase))
                charset = parts[i][(equals + 1)..].Trim().Trim('"');
        }
        return (type.Length > 0 ? type : null, charset);
    }

    public void Dispose() => Body.Dispose();
}

/// <summary>A request that gave no response at all: no connection, a TLS failure, a timeout, a file that is not there, too many redirects.</summary>
public sealed class NetworkException(string message, Exception inner = null) : IOException(message, inner);
