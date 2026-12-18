// Ported from whatwg-url (lib/url-state-machine.js, lib/URL-impl.js), MIT, Copyright (c) Sebastian Mayr; the notice is in
// THIRD-PARTY-NOTICES.md. The state machine follows the standard's basic URL parser step by step, as whatwg-url does;
// validation errors are not reported, and the query is always encoded as UTF-8.
using System.Text;

namespace BlazorNative.Browser.Web.Url;

/// <summary>The parser's states (URL Standard §4.4); a state override names where a setter starts.</summary>
public enum UrlState
{
    None,
    SchemeStart,
    Scheme,
    NoScheme,
    SpecialRelativeOrAuthority,
    PathOrAuthority,
    Relative,
    RelativeSlash,
    SpecialAuthoritySlashes,
    SpecialAuthorityIgnoreSlashes,
    Authority,
    Host,
    Hostname,
    Port,
    File,
    FileSlash,
    FileHost,
    PathStart,
    Path,
    OpaquePath,
    Query,
    Fragment,
}

/// <summary>
/// A URL record (URL Standard §4.1): scheme, credentials, host (<see cref="Hosts"/>), port, path (segments, or an opaque
/// path), query and fragment; parsed by the basic URL parser and serialized by the URL serializer, with the URL API's
/// setters (§6.1).
/// </summary>
public sealed class WebUrl
{
    public string Scheme = "";
    public string Username = "";
    public string Password = "";

    /// <summary>Null for none; a <see cref="string"/> (a domain, an opaque host, or empty), a <see cref="uint"/> or a <see cref="ushort"/>[].</summary>
    public object Host;

    public int? Port;

    /// <summary>The path's segments; empty when the path is opaque (<see cref="OpaquePath"/>).</summary>
    public List<string> Path = [];

    /// <summary>An opaque path (a URL like <c>mailto:x</c>), else null.</summary>
    public string OpaquePath;

    public string Query;
    public string Fragment;

    public bool HasOpaquePath => OpaquePath != null;

    public WebUrl Clone() => new WebUrl
    {
        Scheme = Scheme, Username = Username, Password = Password, Host = Host, Port = Port, Path = [.. Path], OpaquePath = OpaquePath, Query = Query, Fragment = Fragment,
    };

    private static readonly Dictionary<string, int?> SpecialSchemes = new Dictionary<string, int?>(StringComparer.Ordinal)
    {
        ["ftp"] = 21, ["file"] = null, ["http"] = 80, ["https"] = 443, ["ws"] = 80, ["wss"] = 443,
    };

    public static bool IsSpecialScheme(string scheme) => SpecialSchemes.ContainsKey(scheme);

    public static int? DefaultPort(string scheme) => SpecialSchemes.GetValueOrDefault(scheme);

    public bool IsSpecial => IsSpecialScheme(Scheme);

    public bool IncludesCredentials => Username.Length > 0 || Password.Length > 0;

    public bool CannotHaveUsernamePasswordPort => Host == null || Host is "" || Scheme == "file";

    // ---- parsing

    /// <summary>The URL parser (§4.4) with no blob URL entry: <paramref name="input"/> against <paramref name="baseUrl"/>; null for failure.</summary>
    public static WebUrl Parse(string input, WebUrl baseUrl = null) => BasicParse(input, baseUrl, null, UrlState.None);

    /// <summary>Parses <paramref name="input"/> against the base <paramref name="baseUrl"/>, itself parsed first; null when either fails.</summary>
    public static WebUrl Parse(string input, string baseUrl)
    {
        if (baseUrl == null)
            return Parse(input);
        WebUrl parsedBase = Parse(baseUrl);
        return parsedBase == null ? null : Parse(input, parsedBase);
    }

    private static bool IsC0OrSpace(char c) => c <= 0x20;

    private static string TrimControl(string s)
    {
        int start = 0, end = s.Length;
        while (start < end && IsC0OrSpace(s[start]))
            start++;
        while (end > start && IsC0OrSpace(s[end - 1]))
            end--;
        return s[start..end];
    }

    private static bool IsSingleDot(string b) => b == "." || b.Equals("%2e", StringComparison.OrdinalIgnoreCase);

    private static bool IsDoubleDot(string b) => b.ToLowerInvariant() is ".." or "%2e." or ".%2e" or "%2e%2e";

    private static bool IsWindowsDriveLetter(string s) => s.Length == 2 && PercentEncoding.IsAsciiAlpha(s[0]) && s[1] is ':' or '|';

    private static bool IsNormalizedWindowsDriveLetter(string s) => s.Length == 2 && PercentEncoding.IsAsciiAlpha(s[0]) && s[1] == ':';

    private static bool StartsWithWindowsDriveLetter(int[] input, int pointer)
    {
        int length = input.Length - pointer;
        return length >= 2 && PercentEncoding.IsAsciiAlpha(input[pointer]) && input[pointer + 1] is ':' or '|'
            && (length == 2 || input[pointer + 2] is '/' or '\\' or '?' or '#');
    }

    private void ShortenPath()
    {
        if (Path.Count == 0 || Scheme == "file" && Path.Count == 1 && IsNormalizedWindowsDriveLetter(Path[0]))
            return;
        Path.RemoveAt(Path.Count - 1);
    }

    /// <summary>
    /// The basic URL parser (§4.4). With <paramref name="url"/> and a <paramref name="stateOverride"/> it changes that URL
    /// in place (the setters) and returns it, or null where the standard returns failure or nothing.
    /// </summary>
    public static WebUrl BasicParse(string input, WebUrl baseUrl, WebUrl url, UrlState stateOverride)
    {
        if (url == null)
        {
            url = new WebUrl();
            input = TrimControl(input);
        }
        if (input.AsSpan().IndexOfAny('\t', '\n', '\r') >= 0)
            input = input.Replace("\t", "").Replace("\n", "").Replace("\r", "");
        int[] codePoints = PercentEncoding.CodePoints(input);
        bool overridden = stateOverride != UrlState.None;
        UrlState state = overridden ? stateOverride : UrlState.SchemeStart;
        var buffer = new StringBuilder();
        // The opaque path and the fragment are built here and stored when their state ends: appending to the
        // URL's strings a code point at a time is quadratic, and data: URLs run to megabytes.
        StringBuilder opaquePath = null, fragment = null;
        bool atSignSeen = false, insideBrackets = false, passwordTokenSeen = false;
        int At(int i) => i >= 0 && i < codePoints.Length ? codePoints[i] : -1;

        for (int pointer = 0; pointer <= codePoints.Length; pointer++)
        {
            int c = At(pointer);
            switch (state)
            {
                case UrlState.SchemeStart:
                    if (PercentEncoding.IsAsciiAlpha(c))
                    {
                        buffer.Append(char.ToLowerInvariant((char)c));
                        state = UrlState.Scheme;
                    }
                    else if (!overridden)
                    {
                        state = UrlState.NoScheme;
                        pointer--;
                    }
                    else
                        return null;
                    break;

                case UrlState.Scheme:
                    if (PercentEncoding.IsAsciiAlphanumeric(c) || c is '+' or '-' or '.')
                        buffer.Append(char.ToLowerInvariant((char)c));
                    else if (c == ':')
                    {
                        string scheme = buffer.ToString();
                        if (overridden)
                        {
                            if (url.IsSpecial != IsSpecialScheme(scheme))
                                return url;
                            if ((url.IncludesCredentials || url.Port != null) && scheme == "file")
                                return url;
                            if (url.Scheme == "file" && url.Host is "")
                                return url;
                        }
                        url.Scheme = scheme;
                        if (overridden)
                        {
                            if (url.Port == DefaultPort(url.Scheme))
                                url.Port = null;
                            return url;
                        }
                        buffer.Clear();
                        if (url.Scheme == "file")
                            state = UrlState.File;
                        else if (url.IsSpecial && baseUrl != null && baseUrl.Scheme == url.Scheme)
                            state = UrlState.SpecialRelativeOrAuthority;
                        else if (url.IsSpecial)
                            state = UrlState.SpecialAuthoritySlashes;
                        else if (At(pointer + 1) == '/')
                        {
                            state = UrlState.PathOrAuthority;
                            pointer++;
                        }
                        else
                        {
                            url.OpaquePath = "";
                            state = UrlState.OpaquePath;
                        }
                    }
                    else if (!overridden)
                    {
                        buffer.Clear();
                        state = UrlState.NoScheme;
                        pointer = -1;
                    }
                    else
                        return null;
                    break;

                case UrlState.NoScheme:
                    if (baseUrl == null || baseUrl.HasOpaquePath && c != '#')
                        return null;
                    if (baseUrl.HasOpaquePath && c == '#')
                    {
                        url.Scheme = baseUrl.Scheme;
                        url.OpaquePath = baseUrl.OpaquePath;
                        url.Query = baseUrl.Query;
                        url.Fragment = "";
                        state = UrlState.Fragment;
                    }
                    else if (baseUrl.Scheme == "file")
                    {
                        state = UrlState.File;
                        pointer--;
                    }
                    else
                    {
                        state = UrlState.Relative;
                        pointer--;
                    }
                    break;

                case UrlState.SpecialRelativeOrAuthority:
                    if (c == '/' && At(pointer + 1) == '/')
                    {
                        state = UrlState.SpecialAuthorityIgnoreSlashes;
                        pointer++;
                    }
                    else
                    {
                        state = UrlState.Relative;
                        pointer--;
                    }
                    break;

                case UrlState.PathOrAuthority:
                    if (c == '/')
                        state = UrlState.Authority;
                    else
                    {
                        state = UrlState.Path;
                        pointer--;
                    }
                    break;

                case UrlState.Relative:
                    url.Scheme = baseUrl.Scheme;
                    if (c == '/' || url.IsSpecial && c == '\\')
                        state = UrlState.RelativeSlash;
                    else
                    {
                        (url.Username, url.Password, url.Host, url.Port, url.Path, url.Query) = (baseUrl.Username, baseUrl.Password, baseUrl.Host, baseUrl.Port, [.. baseUrl.Path], baseUrl.Query);
                        if (c == '?')
                        {
                            url.Query = "";
                            state = UrlState.Query;
                        }
                        else if (c == '#')
                        {
                            url.Fragment = "";
                            state = UrlState.Fragment;
                        }
                        else if (c != -1)
                        {
                            url.Query = null;
                            url.ShortenPathForRelative();
                            state = UrlState.Path;
                            pointer--;
                        }
                    }
                    break;

                case UrlState.RelativeSlash:
                    if (url.IsSpecial && c is '/' or '\\')
                        state = UrlState.SpecialAuthorityIgnoreSlashes;
                    else if (c == '/')
                        state = UrlState.Authority;
                    else
                    {
                        (url.Username, url.Password, url.Host, url.Port) = (baseUrl.Username, baseUrl.Password, baseUrl.Host, baseUrl.Port);
                        state = UrlState.Path;
                        pointer--;
                    }
                    break;

                case UrlState.SpecialAuthoritySlashes:
                    if (c == '/' && At(pointer + 1) == '/')
                    {
                        state = UrlState.SpecialAuthorityIgnoreSlashes;
                        pointer++;
                    }
                    else
                    {
                        state = UrlState.SpecialAuthorityIgnoreSlashes;
                        pointer--;
                    }
                    break;

                case UrlState.SpecialAuthorityIgnoreSlashes:
                    if (c is not ('/' or '\\'))
                    {
                        state = UrlState.Authority;
                        pointer--;
                    }
                    break;

                case UrlState.Authority:
                    if (c == '@')
                    {
                        if (atSignSeen)
                            buffer.Insert(0, "%40");
                        atSignSeen = true;
                        var user = new StringBuilder(url.Username);
                        var password = new StringBuilder(url.Password);
                        foreach (int cp in PercentEncoding.CodePoints(buffer.ToString()))
                        {
                            if (cp == ':' && !passwordTokenSeen)
                            {
                                passwordTokenSeen = true;
                                continue;
                            }
                            PercentEncoding.Append(passwordTokenSeen ? password : user, cp, PercentEncodeSet.Userinfo);
                        }
                        (url.Username, url.Password) = (user.ToString(), password.ToString());
                        buffer.Clear();
                    }
                    else if (c is -1 or '/' or '?' or '#' || url.IsSpecial && c == '\\')
                    {
                        if (atSignSeen && buffer.Length == 0)
                            return null;
                        pointer -= PercentEncoding.CodePoints(buffer.ToString()).Length + 1;
                        buffer.Clear();
                        state = UrlState.Host;
                    }
                    else
                        buffer.Append(PercentEncoding.FromCodePoint(c));
                    break;

                case UrlState.Host or UrlState.Hostname:
                    if (overridden && url.Scheme == "file")
                    {
                        pointer--;
                        state = UrlState.FileHost;
                    }
                    else if (c == ':' && !insideBrackets)
                    {
                        if (buffer.Length == 0)
                            return null;
                        if (stateOverride == UrlState.Hostname)
                            return null;
                        object host = Hosts.Parse(buffer.ToString(), !url.IsSpecial);
                        if (host == null)
                            return null;
                        url.Host = host;
                        buffer.Clear();
                        state = UrlState.Port;
                    }
                    else if (c is -1 or '/' or '?' or '#' || url.IsSpecial && c == '\\')
                    {
                        pointer--;
                        if (url.IsSpecial && buffer.Length == 0)
                            return null;
                        if (overridden && buffer.Length == 0 && (url.IncludesCredentials || url.Port != null))
                            return null;
                        object host = Hosts.Parse(buffer.ToString(), !url.IsSpecial);
                        if (host == null)
                            return null;
                        url.Host = host;
                        buffer.Clear();
                        state = UrlState.PathStart;
                        if (overridden)
                            return url;
                    }
                    else
                    {
                        if (c == '[')
                            insideBrackets = true;
                        else if (c == ']')
                            insideBrackets = false;
                        buffer.Append(PercentEncoding.FromCodePoint(c));
                    }
                    break;

                case UrlState.Port:
                    if (PercentEncoding.IsAsciiDigit(c))
                        buffer.Append((char)c);
                    else if (c is -1 or '/' or '?' or '#' || url.IsSpecial && c == '\\' || overridden)
                    {
                        if (buffer.Length > 0)
                        {
                            string digits = buffer.ToString().TrimStart('0');
                            if (digits.Length > 5 || (digits.Length > 0 ? int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture) : 0) > 65535)
                                return null;
                            int port = digits.Length > 0 ? int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture) : 0;
                            url.Port = port == DefaultPort(url.Scheme) ? null : port;
                            buffer.Clear();
                            if (overridden)
                                return url;
                        }
                        if (overridden)
                            return null;
                        state = UrlState.PathStart;
                        pointer--;
                    }
                    else
                        return null;
                    break;

                case UrlState.File:
                    url.Scheme = "file";
                    url.Host = "";
                    if (c is '/' or '\\')
                        state = UrlState.FileSlash;
                    else if (baseUrl != null && baseUrl.Scheme == "file")
                    {
                        (url.Host, url.Path, url.Query) = (baseUrl.Host, [.. baseUrl.Path], baseUrl.Query);
                        if (c == '?')
                        {
                            url.Query = "";
                            state = UrlState.Query;
                        }
                        else if (c == '#')
                        {
                            url.Fragment = "";
                            state = UrlState.Fragment;
                        }
                        else if (c != -1)
                        {
                            url.Query = null;
                            if (!StartsWithWindowsDriveLetter(codePoints, pointer))
                                url.ShortenPath();
                            else
                                url.Path = [];
                            state = UrlState.Path;
                            pointer--;
                        }
                    }
                    else
                    {
                        state = UrlState.Path;
                        pointer--;
                    }
                    break;

                case UrlState.FileSlash:
                    if (c is '/' or '\\')
                        state = UrlState.FileHost;
                    else
                    {
                        if (baseUrl != null && baseUrl.Scheme == "file")
                        {
                            if (!StartsWithWindowsDriveLetter(codePoints, pointer) && baseUrl.Path.Count > 0 && IsNormalizedWindowsDriveLetter(baseUrl.Path[0]))
                                url.Path.Add(baseUrl.Path[0]);
                            url.Host = baseUrl.Host;
                        }
                        state = UrlState.Path;
                        pointer--;
                    }
                    break;

                case UrlState.FileHost:
                    if (c is -1 or '/' or '\\' or '?' or '#')
                    {
                        pointer--;
                        string b = buffer.ToString();
                        if (!overridden && IsWindowsDriveLetter(b))
                            state = UrlState.Path;
                        else if (b.Length == 0)
                        {
                            url.Host = "";
                            if (overridden)
                                return url;
                            state = UrlState.PathStart;
                        }
                        else
                        {
                            object host = Hosts.Parse(b, !url.IsSpecial);
                            if (host == null)
                                return null;
                            url.Host = host is "localhost" ? "" : host;
                            if (overridden)
                                return url;
                            buffer.Clear();
                            state = UrlState.PathStart;
                        }
                    }
                    else
                        buffer.Append(PercentEncoding.FromCodePoint(c));
                    break;

                case UrlState.PathStart:
                    if (url.IsSpecial)
                    {
                        state = UrlState.Path;
                        if (c is not ('/' or '\\'))
                            pointer--;
                    }
                    else if (!overridden && c == '?')
                    {
                        url.Query = "";
                        state = UrlState.Query;
                    }
                    else if (!overridden && c == '#')
                    {
                        url.Fragment = "";
                        state = UrlState.Fragment;
                    }
                    else if (c != -1)
                    {
                        state = UrlState.Path;
                        if (c != '/')
                            pointer--;
                    }
                    else if (overridden && url.Host == null)
                        url.Path.Add("");
                    break;

                case UrlState.Path:
                    if (c is -1 or '/' || url.IsSpecial && c == '\\' || !overridden && c is '?' or '#')
                    {
                        string b = buffer.ToString();
                        bool slash = c == '/' || url.IsSpecial && c == '\\';
                        if (IsDoubleDot(b))
                        {
                            url.ShortenPath();
                            if (!slash)
                                url.Path.Add("");
                        }
                        else if (IsSingleDot(b) && !slash)
                            url.Path.Add("");
                        else if (!IsSingleDot(b))
                        {
                            if (url.Scheme == "file" && url.Path.Count == 0 && IsWindowsDriveLetter(b))
                                b = b[0] + ":";
                            url.Path.Add(b);
                        }
                        buffer.Clear();
                        if (c == '?')
                        {
                            url.Query = "";
                            state = UrlState.Query;
                        }
                        if (c == '#')
                        {
                            url.Fragment = "";
                            state = UrlState.Fragment;
                        }
                    }
                    else
                        PercentEncoding.Append(buffer, c, PercentEncodeSet.Path);
                    break;

                case UrlState.OpaquePath:
                    opaquePath ??= new StringBuilder(url.OpaquePath);
                    if (c is '?' or '#' or -1)
                    {
                        url.OpaquePath = opaquePath.ToString();
                        opaquePath = null;
                    }
                    if (c == '?')
                    {
                        url.Query = "";
                        state = UrlState.Query;
                    }
                    else if (c == '#')
                    {
                        url.Fragment = "";
                        state = UrlState.Fragment;
                    }
                    else if (c == ' ')
                        opaquePath.Append(At(pointer + 1) is '?' or '#' ? "%20" : " ");
                    else if (c != -1)
                        PercentEncoding.Append(opaquePath, c, PercentEncodeSet.C0Control);
                    break;

                case UrlState.Query:
                    if (!overridden && c == '#' || c == -1)
                    {
                        PercentEncodeSet set = url.IsSpecial ? PercentEncodeSet.SpecialQuery : PercentEncodeSet.Query;
                        url.Query += PercentEncoding.Encode(buffer.ToString(), set);
                        buffer.Clear();
                        if (c == '#')
                        {
                            url.Fragment = "";
                            state = UrlState.Fragment;
                        }
                    }
                    else if (c != -1)
                        buffer.Append(PercentEncoding.FromCodePoint(c));
                    break;

                case UrlState.Fragment:
                    fragment ??= new StringBuilder(url.Fragment);
                    if (c != -1)
                        PercentEncoding.Append(fragment, c, PercentEncodeSet.Fragment);
                    else
                        url.Fragment = fragment.ToString();
                    break;
            }
        }
        return url;
    }

    /// <summary>The relative state's "remove path's last item" (a plain pop, unlike shorten).</summary>
    private void ShortenPathForRelative()
    {
        if (Path.Count > 0)
            Path.RemoveAt(Path.Count - 1);
    }

    // ---- serializing

    /// <summary>The URL serializer (§4.5).</summary>
    public string Serialize(bool excludeFragment = false)
    {
        var output = new StringBuilder(Scheme).Append(':');
        if (Host != null)
        {
            output.Append("//");
            if (IncludesCredentials)
            {
                output.Append(Username);
                if (Password.Length > 0)
                    output.Append(':').Append(Password);
                output.Append('@');
            }
            output.Append(Hosts.Serialize(Host));
            if (Port != null)
                output.Append(':').Append(Port.Value);
        }
        if (Host == null && !HasOpaquePath && Path.Count > 1 && Path[0].Length == 0)
            output.Append("/.");
        output.Append(PathString);
        if (Query != null)
            output.Append('?').Append(Query);
        if (!excludeFragment && Fragment != null)
            output.Append('#').Append(Fragment);
        return output.ToString();
    }

    public string Href => Serialize();

    public override string ToString() => Serialize();

    /// <summary>The URL path serializer (§4.5).</summary>
    public string PathString => HasOpaquePath ? OpaquePath : string.Concat(Path.Select(s => "/" + s));

    /// <summary>The serialization of the URL's origin (§4.7, HTML §7.1.1): a tuple origin for HTTP(S), WS(S) and FTP; <c>null</c> otherwise.</summary>
    public string Origin
    {
        get
        {
            switch (Scheme)
            {
                case "blob":
                    WebUrl inner = Parse(PathString);
                    return inner != null && inner.Scheme is "http" or "https" ? inner.Origin : "null";
                case "ftp" or "http" or "https" or "ws" or "wss":
                    return Scheme + "://" + Hosts.Serialize(Host) + (Port != null ? ":" + Port.Value : "");
                default:
                    return "null";
            }
        }
    }

    /// <summary>The URL as .NET's <see cref="Uri"/>, for <c>HttpClient</c>; null when .NET cannot represent it.</summary>
    public Uri ToUri() => Uri.TryCreate(Serialize(), UriKind.Absolute, out Uri uri) ? uri : null;

    // ---- the URL API's getters and setters (§6.1)

    public string Protocol
    {
        get => Scheme + ":";
        set => BasicParse(value + ":", null, this, UrlState.SchemeStart);
    }

    public void SetUsername(string value)
    {
        if (!CannotHaveUsernamePasswordPort)
            Username = PercentEncoding.Encode(value, PercentEncodeSet.Userinfo);
    }

    public void SetPassword(string value)
    {
        if (!CannotHaveUsernamePasswordPort)
            Password = PercentEncoding.Encode(value, PercentEncodeSet.Userinfo);
    }

    public string HostAndPort
    {
        get => Host == null ? "" : Port == null ? Hosts.Serialize(Host) : Hosts.Serialize(Host) + ":" + Port.Value;
        set
        {
            if (!HasOpaquePath)
                BasicParse(value, null, this, UrlState.Host);
        }
    }

    public string Hostname
    {
        get => Host == null ? "" : Hosts.Serialize(Host);
        set
        {
            if (!HasOpaquePath)
                BasicParse(value, null, this, UrlState.Hostname);
        }
    }

    public string PortString
    {
        get => Port?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (CannotHaveUsernamePasswordPort)
                return;
            if (value.Length == 0)
                Port = null;
            else
                BasicParse(value, null, this, UrlState.Port);
        }
    }

    public string Pathname
    {
        get => PathString;
        set
        {
            if (HasOpaquePath)
                return;
            Path = [];
            BasicParse(value, null, this, UrlState.PathStart);
        }
    }

    public string Search
    {
        get => string.IsNullOrEmpty(Query) ? "" : "?" + Query;
        set
        {
            if (value.Length == 0)
            {
                Query = null;
                return;
            }
            Query = "";
            BasicParse(value.StartsWith('?') ? value[1..] : value, null, this, UrlState.Query);
        }
    }

    public string Hash
    {
        get => string.IsNullOrEmpty(Fragment) ? "" : "#" + Fragment;
        set
        {
            if (value.Length == 0)
            {
                Fragment = null;
                return;
            }
            Fragment = "";
            BasicParse(value.StartsWith('#') ? value[1..] : value, null, this, UrlState.Fragment);
        }
    }

    /// <summary>Equal with or without fragments (§4.6 "equals").</summary>
    public bool EqualsUrl(WebUrl other, bool excludeFragments) => other != null && Serialize(excludeFragments) == other.Serialize(excludeFragments);
}
