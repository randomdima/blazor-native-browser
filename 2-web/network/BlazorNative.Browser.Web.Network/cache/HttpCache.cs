using System.Globalization;

namespace BlazorNative.Browser.Web.Network;

/// <summary>What the cache did, counted since it was made: what NET1's gate measures.</summary>
public sealed record CacheStatistics(long Hits, long Revalidated, long Misses, long Stored, long BytesServed, long Entries, long Bytes);

/// <summary>
/// The browser's HTTP cache (RFC 9111), private and in memory: <c>GET</c> responses stored by URL and <c>Vary</c>,
/// fresh by <c>max-age</c>, <c>Expires</c> or, for the statuses cacheable by default, 10% of their age since
/// <c>Last-Modified</c> (§4.2.2); a stale one revalidated with <c>If-None-Match</c> and <c>If-Modified-Since</c>, a 304
/// refreshing it (§4.3.4); an unsafe method's success invalidating its URL (§4.4). Least recently used out first.
/// </summary>
/// <remarks>
/// Thread-safe. Stores the body decoded of its content coding (the network layer decodes before the body reaches it).
/// Not persisted: a disk cache per profile is later (Tech-Debt N3).
/// </remarks>
public sealed class HttpCache
{
    private readonly object _lock = new object();
    private readonly Dictionary<string, List<CacheEntry>> _entries = new Dictionary<string, List<CacheEntry>>(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _now;
    private long _bytes, _hits, _revalidated, _misses, _stored, _served, _clock;

    /// <summary>What a session needs: its last few heavy pages' scripts, sheets and images (one YouTube load stores
    /// 13 MiB, a session of five sites 30; Memory-Plan ME16).</summary>
    public const long DefaultCapacityBytes = 32L << 20;

    public HttpCache(long capacityBytes = DefaultCapacityBytes, long maxEntryBytes = 8L << 20, Func<DateTimeOffset> now = null)
        => (CapacityBytes, MaxEntryBytes, _now) = (capacityBytes, maxEntryBytes, now ?? (() => DateTimeOffset.UtcNow));

    public long CapacityBytes { get; }

    /// <summary>A body larger than this is not stored.</summary>
    public long MaxEntryBytes { get; }

    public CacheStatistics Statistics
    {
        get
        {
            lock (_lock)
                return new CacheStatistics(_hits, _revalidated, _misses, _stored, _served, _entries.Values.Sum(l => l.Count), _bytes);
        }
    }

    /// <summary>Forgets everything stored (the settings' "clear browsing data"); the statistics stay.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _bytes = 0;
        }
    }

    internal DateTimeOffset Now => _now();

    /// <summary>The stored response for <paramref name="url"/> whose <c>Vary</c> headers match the request's; null when none.</summary>
    internal CacheEntry Find(Uri url, IReadOnlyList<KeyValuePair<string, string>> requestHeaders)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(Key(url), out List<CacheEntry> list))
                return null;
            foreach (CacheEntry entry in list)
            {
                if (entry.MatchesVary(requestHeaders))
                {
                    entry.Used = ++_clock;
                    return entry;
                }
            }
            return null;
        }
    }

    internal void CountHit(CacheEntry entry, bool revalidated)
    {
        lock (_lock)
        {
            if (revalidated)
                _revalidated++;
            else
                _hits++;
            _served += entry.Body.Length;
        }
    }

    internal void CountMiss()
    {
        lock (_lock)
            _misses++;
    }

    /// <summary>Whether a response with these headers may be stored at all (§3), its body not yet read.</summary>
    internal static bool Storable(string method, int status, IReadOnlyList<KeyValuePair<string, string>> headers, CacheControl request)
    {
        // 206: ranges are not asked for, so a partial body is not stored.
        if (method != "GET" || request.NoStore || status < 200 || status == 206)
            return false;
        CacheControl response = CacheControl.Parse(CacheEntry.HeaderOf(headers, "Cache-Control"));
        if (response.NoStore || CacheEntry.HeaderOf(headers, "Vary") == "*")
            return false;
        bool explicitFreshness = response.MaxAge != null || CacheEntry.HeaderOf(headers, "Expires") != null;
        bool validator = CacheEntry.HeaderOf(headers, "ETag") != null || CacheEntry.HeaderOf(headers, "Last-Modified") != null;
        return explicitFreshness || response.NoCache && validator || CacheEntry.HeuristicallyCacheable(status) && (validator || response.MaxAge != null);
    }

    /// <summary>Stores a response read whole; a body over <see cref="MaxEntryBytes"/> is not kept.</summary>
    internal void Store(Uri url, IReadOnlyList<KeyValuePair<string, string>> requestHeaders, int status, string reason,
        IReadOnlyList<KeyValuePair<string, string>> headers, byte[] body, DateTimeOffset requested, DateTimeOffset received)
    {
        if (body.Length > MaxEntryBytes)
            return;
        var entry = new CacheEntry(url, status, reason, headers, body, requested, received, requestHeaders);
        lock (_lock)
        {
            string key = Key(url);
            if (!_entries.TryGetValue(key, out List<CacheEntry> list))
                _entries[key] = list = new List<CacheEntry>();
            int same = list.FindIndex(e => e.SameVary(entry));
            if (same >= 0)
            {
                _bytes -= list[same].Size;
                list.RemoveAt(same);
            }
            list.Add(entry);
            entry.Used = ++_clock;
            _bytes += entry.Size;
            _stored++;
            Evict();
        }
    }

    /// <summary>A 304's headers merged into the stored response (§4.3.4), its age counted again from now.</summary>
    internal void Refresh(CacheEntry entry, IReadOnlyList<KeyValuePair<string, string>> headers, DateTimeOffset requested, DateTimeOffset received)
    {
        lock (_lock)
            entry.Refresh(headers, requested, received);
    }

    /// <summary>§4.4: an unsafe method's non-error response invalidates its URL, and its <c>Location</c> and <c>Content-Location</c> on the same origin.</summary>
    internal void Invalidate(Uri url, IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        lock (_lock)
        {
            Remove(url);
            foreach (string name in (string[])["Location", "Content-Location"])
            {
                if (CacheEntry.HeaderOf(headers, name) is { } value && Uri.TryCreate(url, value, out Uri other) && Origin.Of(other).Equals(Origin.Of(url)))
                    Remove(other);
            }
        }
    }

    private void Remove(Uri url)
    {
        if (_entries.Remove(Key(url), out List<CacheEntry> list))
            _bytes -= list.Sum(e => e.Size);
    }

    private void Evict()
    {
        while (_bytes > CapacityBytes)
        {
            (string key, CacheEntry oldest) = _entries.SelectMany(p => p.Value.Select(e => (p.Key, e))).MinBy(p => p.e.Used);
            List<CacheEntry> list = _entries[key];
            list.Remove(oldest);
            if (list.Count == 0)
                _entries.Remove(key);
            _bytes -= oldest.Size;
        }
    }

    /// <summary>The URL without its fragment, which never reaches the server.</summary>
    private static string Key(Uri url) => url.GetLeftPart(UriPartial.Query);

    internal static DateTimeOffset? ParseDate(string value)
        => value != null && DateTimeOffset.TryParseExact(value.Trim(), "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date) ? date : null;
}
