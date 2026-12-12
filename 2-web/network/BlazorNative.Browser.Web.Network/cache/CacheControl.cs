using System.Globalization;

namespace BlazorNative.Browser.Web.Network;

/// <summary>The <c>Cache-Control</c> directives a private cache reads (RFC 9111 §5.2), from a request's or a response's header.</summary>
internal readonly record struct CacheControl(bool NoStore, bool NoCache, bool MustRevalidate, bool Immutable, TimeSpan? MaxAge, TimeSpan? MaxStale, bool OnlyIfCached)
{
    public static CacheControl Parse(string header)
    {
        if (string.IsNullOrEmpty(header))
            return default;
        var control = new CacheControl();
        foreach (string part in header.Split(','))
        {
            string directive = part.Trim();
            int equals = directive.IndexOf('=');
            string name = (equals < 0 ? directive : directive[..equals]).Trim().ToLowerInvariant();
            string value = equals < 0 ? null : directive[(equals + 1)..].Trim().Trim('"');
            switch (name)
            {
                case "no-store":
                    control = control with { NoStore = true };
                    break;
                // no-cache with field names (§5.2.2.4) is taken as no-cache whole: stricter, and correct.
                case "no-cache":
                    control = control with { NoCache = true };
                    break;
                case "must-revalidate" or "proxy-revalidate":
                    control = control with { MustRevalidate = true };
                    break;
                case "immutable":
                    control = control with { Immutable = true };
                    break;
                case "max-age" when Seconds(value) is { } maxAge:
                    control = control with { MaxAge = maxAge };
                    break;
                case "max-stale":
                    control = control with { MaxStale = Seconds(value) ?? TimeSpan.MaxValue };
                    break;
                case "only-if-cached":
                    control = control with { OnlyIfCached = true };
                    break;
            }
        }
        return control;
    }

    private static TimeSpan? Seconds(string value)
        => value != null && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) ? TimeSpan.FromSeconds(Math.Min(seconds, int.MaxValue)) : null;
}
