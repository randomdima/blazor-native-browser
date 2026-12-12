using System.Net;
using System.Text;

namespace BlazorNative.Browser.App.Model;

/// <summary>What a response is, and the markup the content area shows for it.</summary>
public static class MediaTypes
{
    /// <summary>A file's media type by its extension, as a server would send it; null for one the browser does not know.</summary>
    public static string OfFile(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html",
        ".xhtml" => "application/xhtml+xml",
        ".txt" or ".md" or ".log" => "text/plain",
        ".css" => "text/css",
        ".js" or ".mjs" => "text/javascript",
        ".png" => "image/png",
        ".svg" => "image/svg+xml",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => null,
    };

    /// <summary>
    /// The markup the content area shows for <paramref name="response"/>: an HTML body decoded by its charset (UTF-8 when it
    /// names none, a BOM winning), plain text in a <c>pre</c>, an image the engine decodes (PNG, SVG) in an <c>img</c>; null
    /// for anything else, which the browser reports.
    /// </summary>
    /// <remarks>A body with no media type is taken as HTML, as a file with an unknown extension is sniffed by browsers (roughly).</remarks>
    public static string MarkupOf(PageResponse response)
    {
        string type = response.MediaType?.ToLowerInvariant();
        switch (type)
        {
            case null or "text/html" or "application/xhtml+xml":
                return Decode(response);
            case "text/plain":
                return $"<html><head><title>{WebUtility.HtmlEncode(NameOf(response.Url))}</title></head><body><pre>{WebUtility.HtmlEncode(Decode(response))}</pre></body></html>";
            case "image/png" or "image/svg+xml":
                string url = WebUtility.HtmlEncode(response.Url.AbsoluteUri);
                return $"<html><head><title>{WebUtility.HtmlEncode(NameOf(response.Url))}</title></head><body style=\"margin: 0; background: #0e0e0e\"><img src=\"{url}\" alt=\"\" style=\"display: block; margin: auto; max-width: 100%\" /></body></html>";
            default:
                return null;
        }
    }

    /// <summary>The body as text: by its BOM, else its charset, else UTF-8.</summary>
    public static string Decode(PageResponse response)
    {
        Encoding encoding = Encoding.UTF8;
        if (response.Charset is { Length: > 0 } charset)
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim('"'));
            }
            catch (ArgumentException)
            {
            }
        }
        using var reader = new StreamReader(new MemoryStream(response.Body), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string NameOf(Uri url) => url.Segments is [.., var last] && last != "/" ? Uri.UnescapeDataString(last) : url.Host;
}
