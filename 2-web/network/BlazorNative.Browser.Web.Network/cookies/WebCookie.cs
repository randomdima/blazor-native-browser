namespace BlazorNative.Browser.Web.Network;

/// <summary>A cookie's <c>SameSite</c> attribute (RFC 6265bis §4.1.2.7); a cookie that names none is <see cref="Default"/>, treated as <see cref="Lax"/>.</summary>
public enum SameSite
{
    Default,
    None,
    Lax,
    Strict,
}

/// <summary>A stored cookie (RFC 6265bis §5.7): its name and value, where it is sent and how long it lives.</summary>
public sealed record WebCookie(string Name, string Value, string Domain, string Path)
{
    /// <summary>Sent to <see cref="Domain"/> alone, not its subdomains: the cookie named no <c>Domain</c> attribute.</summary>
    public bool HostOnly { get; init; }

    /// <summary>When it expires; null for a session cookie, kept until the browser closes.</summary>
    public DateTimeOffset? Expires { get; init; }

    public bool Secure { get; init; }

    /// <summary>Not for script (<c>document.cookie</c>, WP5).</summary>
    public bool HttpOnly { get; init; }

    public SameSite SameSite { get; init; }

    public DateTimeOffset Created { get; init; }

    public DateTimeOffset LastAccess { get; set; }
}
