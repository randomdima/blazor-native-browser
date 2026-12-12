using System.Net;

namespace BlazorNative.Browser.App.Model;

/// <summary>What the address bar's text names.</summary>
public static class Address
{
    private static readonly string[] Schemes = ["http", "https", "file", "about"];

    /// <summary>
    /// The URL <paramref name="text"/> names, or null for text that names none (empty, or words: there is no search yet):
    /// a URL with a scheme the browser loads as is; an absolute path (<c>/</c>, <c>~/</c>) as a file; a host, with a
    /// port or path or not, over <c>http:</c> for <c>localhost</c> and IP addresses, else <c>https:</c>.
    /// </summary>
    public static Uri Parse(string text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Any(char.IsWhiteSpace))
            return null;
        if (Uri.TryCreate(text, UriKind.Absolute, out Uri url) && Schemes.Contains(url.Scheme) && (url.Scheme != "file" || text.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
            return url;
        if (text.StartsWith("~/", StringComparison.Ordinal))
            text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), text[2..]);
        if (text.StartsWith('/'))
            return new Uri(Path.GetFullPath(text));
        string host = text.Split('/', '?', '#')[0];
        string name = host.Contains(':') && !host.StartsWith('[') ? host[..host.LastIndexOf(':')] : host;
        bool local = name == "localhost" || IPAddress.TryParse(name.Trim('[', ']'), out _);
        if (!local && !name.Contains('.'))
            return null;
        return Uri.TryCreate((local ? "http://" : "https://") + text, UriKind.Absolute, out url) ? url : null;
    }

    /// <summary>The URL as the address bar shows it: unescaped where that is unambiguous, as browsers show it.</summary>
    public static string Display(Uri url) => url == null ? "" : url.Scheme == "file" ? Uri.UnescapeDataString(url.AbsoluteUri) : url.ToString();
}
