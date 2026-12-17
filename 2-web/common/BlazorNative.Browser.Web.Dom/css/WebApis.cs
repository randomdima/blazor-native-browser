using BlazorNative.Browser.JavaScript;
using BlazorNative.Css;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A <c>MediaQueryList</c> (CSSOM View §4.2): its query, matched against the viewport each time <c>matches</c> is read; no <c>change</c> events (Tech-Debt W26).</summary>
public sealed class MediaQueryListNative : DomNative
{
    public string Media = "";
    public CssMedia Query;
}

public static class MediaQueryListImpl
{
    public static string get_media(DomRealm dom, MediaQueryListNative self) => self.Media;

    public static bool get_matches(DomRealm dom, MediaQueryListNative self)
    {
        if (self.Query == null)
            return self.Media.Trim().Length == 0;
        BlazorNative.DocumentView view = dom.Host?.View;
        float width = view != null ? (float)WindowImpl.get_innerWidth(dom, dom.Global) : 1280, height = view != null ? (float)WindowImpl.get_innerHeight(dom, dom.Global) : 800;
        return self.Query.Matches(width, height);
    }

    public static void addListener(DomRealm dom, MediaQueryListNative self, JsObject callback)
    {
    }

    public static void removeListener(DomRealm dom, MediaQueryListNative self, JsObject callback)
    {
    }
}

public static partial class WindowImpl
{
    /// <summary>matchMedia (CSSOM View §4.2): the query parsed by Blazor Native's media query parser; one it cannot read matches nothing.</summary>
    public static MediaQueryListNative matchMedia(DomRealm dom, JsObject self, string query)
    {
        CssStyleSheet sheet = CssStyleSheet.Parse("@media " + query + " { a { } }", "matchMedia", CssOrigin.Author, dom.Atoms, new Diagnostics());
        CssMedia media = sheet.Rules.FirstOrDefault()?.Media;
        return Host.Make(dom, new MediaQueryListNative { Media = query, Query = media ?? (query.Trim().Length == 0 ? null : CssMediaNever) }, InterfaceIds.MediaQueryList);
    }

    private static readonly CssMedia CssMediaNever = CssStyleSheet.Parse("@media not all { a { } }", "matchMedia", CssOrigin.Author, new AtomTable(), new Diagnostics()).Rules.First().Media;
}

/// <summary>
/// The <c>CSS</c> namespace (CSSOM §6.6, CSS Conditional 3 §8.2): <c>escape</c>, and <c>supports</c> answered by whether
/// Blazor Native's CSS parser keeps the declaration.
/// </summary>
public static class CssNamespace
{
    internal static void Install(DomRealm dom)
    {
        Realm realm = dom.Realm;
        JsObject css = realm.NewObject();
        realm.Method(css, "escape", 1, (_, a) => Escape(Conversions.ToString(Realm.Arg(a, 0))));
        realm.Method(css, "supports", 1, (_, a) => a.Length >= 2
            ? Supports(dom, Conversions.ToString(a[0]), Conversions.ToString(a[1]))
            : Condition(dom, Conversions.ToString(Realm.Arg(a, 0))));
        dom.Global.FastSet("CSS", css, PropertyFlags.Hidden);
    }

    /// <summary>"Serialize an identifier" (CSSOM §2.1).</summary>
    public static string Escape(string ident)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < ident.Length; i++)
        {
            char c = ident[i];
            if (c == '\0')
                sb.Append('�');
            else if (c is >= '\u0001' and <= '\u001F' or '\u007F' || i == 0 && c is >= '0' and <= '9' || i == 1 && c is >= '0' and <= '9' && ident[0] == '-')
                sb.Append('\\').Append(((int)c).ToString("x")).Append(' ');
            else if (i == 0 && c == '-' && ident.Length == 1)
                sb.Append("\\-");
            else if (c >= 0x80 || c is '-' or '_' || char.IsAsciiLetterOrDigit(c))
                sb.Append(c);
            else
                sb.Append('\\').Append(c);
        }
        return sb.ToString();
    }

    private static bool Supports(DomRealm dom, string property, string value)
    {
        if (property.StartsWith("--", StringComparison.Ordinal))
            return true;
        CssStyleSheet sheet = CssStyleSheet.Parse("a { " + property + ": " + value + " }", "CSS.supports", CssOrigin.Author, dom.Atoms, new Diagnostics());
        return sheet.Rules.FirstOrDefault() is { } rule && rule.Declarations.Length > 0;
    }

    /// <summary>A condition: <c>(property: value)</c> tests joined by <c>and</c> or <c>or</c>, <c>not</c>, and <c>selector(…)</c>; anything else is false.</summary>
    private static bool Condition(DomRealm dom, string condition)
    {
        string text = condition.Trim();
        if (text.StartsWith("not ", StringComparison.OrdinalIgnoreCase))
            return !Condition(dom, text[4..]);
        foreach (string separator in (string[])[" or ", " and "])
        {
            int at = TopLevel(text, separator);
            if (at > 0)
            {
                bool left = Condition(dom, text[..at]), right = Condition(dom, text[(at + separator.Length)..]);
                return separator == " or " ? left || right : left && right;
            }
        }
        if (text.StartsWith("selector(", StringComparison.OrdinalIgnoreCase) && text.EndsWith(')'))
            return CssStyleSheet.Parse(text[9..^1] + " { }", "CSS.supports", CssOrigin.Author, dom.Atoms, new Diagnostics()).Rules.Any();
        if (text.StartsWith('(') && text.EndsWith(')'))
        {
            string inner = text[1..^1];
            int colon = inner.IndexOf(':');
            return colon > 0 ? Supports(dom, inner[..colon].Trim(), inner[(colon + 1)..].Trim()) : Condition(dom, inner);
        }
        return false;
    }

    private static int TopLevel(string text, string separator)
    {
        int depth = 0;
        for (int i = 0; i + separator.Length <= text.Length; i++)
        {
            char c = text[i];
            if (c == '(')
                depth++;
            else if (c == ')')
                depth--;
            else if (depth == 0 && string.Compare(text, i, separator, 0, separator.Length, StringComparison.OrdinalIgnoreCase) == 0)
                return i;
        }
        return -1;
    }
}

public static partial class WindowOrWorkerGlobalScopeImpl
{
    /// <summary>btoa (HTML §8.3): a string of code points up to U+00FF as base64; another a <c>InvalidCharacterError</c>.</summary>
    public static string btoa(DomRealm dom, JsObject self, string data)
    {
        var bytes = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
            bytes[i] = data[i] <= 0xFF ? (byte)data[i] : throw DomError.InvalidCharacter(dom, "Failed to execute 'btoa': The string to be encoded contains characters outside of the Latin1 range.");
        return Convert.ToBase64String(bytes);
    }

    /// <summary>atob (HTML §8.3, "forgiving-base64 decode"): ASCII white space dropped, padding optional; invalid input an <c>InvalidCharacterError</c>.</summary>
    public static string atob(DomRealm dom, JsObject self, string data)
    {
        string text = new string(data.Where(c => c is not (' ' or '\t' or '\n' or '\f' or '\r')).ToArray());
        if (text.Length % 4 == 0 && text.EndsWith("==", StringComparison.Ordinal))
            text = text[..^2];
        else if (text.Length % 4 == 0 && text.EndsWith('='))
            text = text[..^1];
        if (text.Length % 4 == 1 || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '+' or '/')))
            throw DomError.InvalidCharacter(dom, "Failed to execute 'atob': The string to be decoded is not correctly encoded.");
        byte[] bytes = Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '='));
        return string.Create(bytes.Length, bytes, static (span, b) => { for (int i = 0; i < b.Length; i++) span[i] = (char)b[i]; });
    }
}

public static partial class DocumentImpl
{
    /// <summary>document.domain (HTML §7.5.2): the host of the document's origin; setting it is ignored (origin isolation is deferred).</summary>
    public static string get_domain(DomRealm dom, Document self) => dom.StateOf(self).Url is { Scheme: "http" or "https" } url ? url.IdnHost : "";

    public static void set_domain(DomRealm dom, Document self, string value)
    {
    }
}
