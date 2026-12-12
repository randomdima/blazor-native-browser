namespace BlazorNative.Browser.Web.Network;

/// <summary>
/// A URL's origin (HTML §7.5): its scheme, host and port, as ASCII; an opaque origin (<c>file:</c>, <c>data:</c>,
/// <c>about:</c>) is unique and equal to no other.
/// </summary>
public sealed class Origin : IEquatable<Origin>
{
    private Origin(string scheme, string host, int port) => (Scheme, Host, Port) = (scheme, host, port);

    public string Scheme { get; }

    /// <summary>Null for an opaque origin.</summary>
    public string Host { get; }

    public int Port { get; }

    public bool IsOpaque => Host == null;

    public static Origin Of(Uri url) => url.Scheme is "http" or "https" or "ws" or "wss"
        ? new Origin(url.Scheme, url.IdnHost.ToLowerInvariant(), url.Port)
        : new Origin(url.Scheme, null, -1);

    /// <summary>
    /// The site (HTML §7.5.2, "schemelessly same site" with the scheme): the scheme and the registrable domain. Without the
    /// Public Suffix List (Tech-Debt N2) the registrable domain is taken as the host's last two labels, an IP address or a
    /// one-label host whole; <c>a.example.co.uk</c> and <c>b.example.co.uk</c> are then wrongly one site.
    /// </summary>
    public string Site => IsOpaque ? null : $"{Scheme}://{RegistrableDomain(Host)}";

    /// <summary>The host's registrable domain, approximately (<see cref="Site"/>).</summary>
    public static string RegistrableDomain(string host)
    {
        if (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out _))
            return host;
        int last = host.LastIndexOf('.');
        if (last <= 0)
            return host;
        int before = host.LastIndexOf('.', last - 1);
        return before < 0 ? host : host[(before + 1)..];
    }

    /// <summary>Whether two URLs are the same site (<see cref="Site"/>); opaque origins are no site's.</summary>
    public static bool SameSite(Uri a, Uri b) => Of(a).Site is { } site && site == Of(b).Site;

    public bool Equals(Origin other) => other != null && !IsOpaque && Scheme == other.Scheme && Host == other.Host && Port == other.Port;

    public override bool Equals(object obj) => obj is Origin other && Equals(other);

    public override int GetHashCode() => IsOpaque ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this) : HashCode.Combine(Scheme, Host, Port);

    public override string ToString() => IsOpaque ? "null" : $"{Scheme}://{Host}{(Port == DefaultPort(Scheme) ? "" : ":" + Port)}";

    private static int DefaultPort(string scheme) => scheme switch { "http" or "ws" => 80, "https" or "wss" => 443, _ => -1 };
}
