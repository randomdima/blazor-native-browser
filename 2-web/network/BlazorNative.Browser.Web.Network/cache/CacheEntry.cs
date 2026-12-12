using System.Globalization;

namespace BlazorNative.Browser.Web.Network;

/// <summary>A stored response (RFC 9111 §3): its status, headers and body, when it was asked for and received, and the request headers its <c>Vary</c> names.</summary>
internal sealed class CacheEntry
{
    public CacheEntry(Uri url, int status, string reason, IReadOnlyList<KeyValuePair<string, string>> headers, byte[] body,
        DateTimeOffset requested, DateTimeOffset received, IReadOnlyList<KeyValuePair<string, string>> requestHeaders)
    {
        (Url, Status, Reason, Body) = (url, status, reason, body);
        Refresh(headers, requested, received);
        var vary = new List<KeyValuePair<string, string>>();
        foreach (string name in (HeaderOf(headers, "Vary") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            vary.Add(new KeyValuePair<string, string>(name, HeaderOf(requestHeaders, name)));
        Vary = vary;
    }

    public Uri Url { get; }

    public int Status { get; }

    public string Reason { get; }

    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; private set; }

    public byte[] Body { get; }

    /// <summary>The request headers the response varies on, with the values they had.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Vary { get; }

    public DateTimeOffset Requested { get; private set; }

    public DateTimeOffset Received { get; private set; }

    /// <summary>For least-recently-used eviction.</summary>
    public long Used { get; set; }

    public long Size => Body.Length + 512;

    public CacheControl Control { get; private set; }

    public string ETag => HeaderOf(Headers, "ETag");

    public string LastModified => HeaderOf(Headers, "Last-Modified");

    public void Refresh(IReadOnlyList<KeyValuePair<string, string>> headers, DateTimeOffset requested, DateTimeOffset received)
    {
        if (Headers == null)
            Headers = headers;
        else
        {
            // §3.2: the new header fields replace the stored ones of the same name; the body's own describe the stored body.
            var merged = new List<KeyValuePair<string, string>>();
            var replaced = new HashSet<string>(headers.Select(h => h.Key).Where(n => !IsBodyHeader(n)), StringComparer.OrdinalIgnoreCase);
            merged.AddRange(Headers.Where(h => !replaced.Contains(h.Key)));
            merged.AddRange(headers.Where(h => !IsBodyHeader(h.Key)));
            Headers = merged;
        }
        (Requested, Received) = (requested, received);
        Control = CacheControl.Parse(HeaderOf(Headers, "Cache-Control"));
    }

    private static bool IsBodyHeader(string name)
        => name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Range", StringComparison.OrdinalIgnoreCase);

    /// <summary>§4.2.1: <c>max-age</c>, else <c>Expires</c> less <c>Date</c>, else for the statuses cacheable by default 10% of the time since <c>Last-Modified</c>.</summary>
    public TimeSpan FreshnessLifetime
    {
        get
        {
            if (Control.MaxAge is { } maxAge)
                return maxAge;
            DateTimeOffset date = HttpCache.ParseDate(HeaderOf(Headers, "Date")) ?? Received;
            if (HeaderOf(Headers, "Expires") is { } expiresHeader)
                return HttpCache.ParseDate(expiresHeader) is { } expires && expires > date ? expires - date : TimeSpan.Zero;
            if (HeuristicallyCacheable(Status) && HttpCache.ParseDate(LastModified) is { } modified && modified < date)
                return TimeSpan.FromTicks(Math.Min((date - modified).Ticks / 10, TimeSpan.FromDays(7).Ticks));
            return TimeSpan.Zero;
        }
    }

    /// <summary>§4.2.3: its age now: the age it arrived with, corrected for the request's delay, plus the time it has been stored.</summary>
    public TimeSpan Age(DateTimeOffset now)
    {
        DateTimeOffset date = HttpCache.ParseDate(HeaderOf(Headers, "Date")) ?? Received;
        TimeSpan apparent = Received - date > TimeSpan.Zero ? Received - date : TimeSpan.Zero;
        TimeSpan ageValue = long.TryParse(HeaderOf(Headers, "Age"), NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
        TimeSpan corrected = ageValue + (Received - Requested);
        TimeSpan initial = apparent > corrected ? apparent : corrected;
        return initial + (now - Received);
    }

    /// <summary>Whether it may be used without asking the server: fresh, not <c>no-cache</c>; an <c>immutable</c> one while fresh too.</summary>
    public bool IsFresh(DateTimeOffset now) => !Control.NoCache && Age(now) < FreshnessLifetime;

    public bool HasValidator => ETag != null || LastModified != null;

    /// <summary>§4.1: the request's values of the headers <c>Vary</c> names are those stored.</summary>
    public bool MatchesVary(IReadOnlyList<KeyValuePair<string, string>> requestHeaders)
    {
        foreach ((string name, string value) in Vary)
        {
            if (!string.Equals(HeaderOf(requestHeaders, name)?.Trim(), value?.Trim(), StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public bool SameVary(CacheEntry other) => Vary.Count == other.Vary.Count && MatchesVary(other.Vary);

    /// <summary>§4.2.2: the statuses a cache may store and serve without explicit freshness.</summary>
    public static bool HeuristicallyCacheable(int status) => status is 200 or 203 or 204 or 206 or 300 or 301 or 308 or 404 or 405 or 410 or 414 or 501;

    public static string HeaderOf(IReadOnlyList<KeyValuePair<string, string>> headers, string name)
    {
        foreach ((string key, string value) in headers)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                return value;
        }
        return null;
    }
}
