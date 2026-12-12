using System.Globalization;
using System.Security.Cryptography.X509Certificates;

namespace BlazorNative.Browser.Web.Network;

/// <summary>How the network layer connects and what it says of itself; one set per browser profile.</summary>
public sealed class NetworkOptions
{
    public string UserAgent { get; init; } = "Mozilla/5.0 (compatible; BlazorNativeBrowser/0.1)";

    /// <summary>Sent as <c>Accept-Language</c>: the user's UI culture, then its language, then English.</summary>
    public string AcceptLanguage { get; init; } = DefaultLanguages(CultureInfo.CurrentUICulture);

    /// <summary>Connections kept open to one origin at most, as browsers keep six (HTTP/1.1; NET2's HTTP/2 multiplexes over one).</summary>
    public int MaxConnectionsPerOrigin { get; init; } = 6;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a request waits for its response's headers; the body then streams with no limit.</summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The Fetch standard's limit: past it a request fails.</summary>
    public int MaxRedirects { get; init; } = 20;

    /// <summary>
    /// The roots a server's certificate chain must end at; null for the system's store. Tests set a test-made CA here
    /// (no verification is ever turned off).
    /// </summary>
    public X509Certificate2Collection TrustedRoots { get; init; }

    public HttpCache Cache { get; init; } = new HttpCache();

    public CookieJar Cookies { get; init; } = new CookieJar();

    private static string DefaultLanguages(CultureInfo culture)
    {
        var tags = new List<string>();
        if (!string.IsNullOrEmpty(culture.Name))
            tags.Add(culture.Name);
        if (!string.IsNullOrEmpty(culture.TwoLetterISOLanguageName) && culture.TwoLetterISOLanguageName != "iv" && !tags.Contains(culture.TwoLetterISOLanguageName))
            tags.Add(culture.TwoLetterISOLanguageName);
        if (!tags.Contains("en"))
            tags.Add("en");
        return string.Join(',', tags.Select((tag, i) => i == 0 ? tag : $"{tag};q=0.{Math.Max(1, 10 - i)}"));
    }
}
