using System.Text;

namespace BlazorNative.Browser.Web.Network;

/// <summary>Responses that need no server: a file from disk (<c>file:</c>), a <c>data:</c> URL's own bytes (Fetch §4.2's scheme fetch).</summary>
public static class LocalResources
{
    /// <summary>A file's media type by its extension, as a server would send it; null for one the browser does not know.</summary>
    public static string MediaTypeOfFile(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html",
        ".xhtml" => "application/xhtml+xml",
        ".txt" or ".md" or ".log" => "text/plain",
        ".css" => "text/css",
        ".js" or ".mjs" => "text/javascript",
        ".json" => "application/json",
        ".png" => "image/png",
        ".svg" => "image/svg+xml",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        _ => null,
    };

    /// <summary>The file a <c>file:</c> URL names, streamed from disk; <see cref="NetworkException"/> when it cannot be read.</summary>
    public static WebResponse File(Uri url)
    {
        string path = url.LocalPath;
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 << 10, useAsync: true);
            List<KeyValuePair<string, string>> headers = MediaTypeOfFile(path) is { } type ? [new("Content-Type", type)] : [];
            return new WebResponse(url, 200, "OK", headers, stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new NetworkException(e is FileNotFoundException or DirectoryNotFoundException ? $"No file at {path}." : $"{path}: {e.Message}", e);
        }
    }

    /// <summary>A <c>data:</c> URL (RFC 2397 as the Fetch standard reads it): its media type (<c>text/plain;charset=US-ASCII</c> when none), its body percent-decoded or base64.</summary>
    public static WebResponse Data(Uri url)
    {
        string text = url.OriginalString;
        int comma = text.IndexOf(',');
        if (!text.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || comma < 0)
            throw new NetworkException("A data: URL with no comma.");
        string meta = text[5..comma].Trim();
        bool base64 = meta.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
        if (base64)
            meta = meta[..^7];
        byte[] body = PercentDecode(text[(comma + 1)..]);
        if (base64)
        {
            try
            {
                string encoded = new string(Encoding.ASCII.GetString(body).Where(c => !char.IsWhiteSpace(c)).ToArray());
                body = Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '='));
            }
            catch (FormatException e)
            {
                throw new NetworkException("A data: URL whose base64 does not decode.", e);
            }
        }
        string type = meta.Length == 0 ? "text/plain;charset=US-ASCII" : meta.StartsWith(';') ? "text/plain" + meta : meta;
        return new WebResponse(url, 200, "OK", [new("Content-Type", type)], new MemoryStream(body, writable: false));
    }

    private static byte[] PercentDecode(string text)
    {
        var bytes = new List<byte>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && i + 2 < text.Length && Uri.IsHexDigit(text[i + 1]) && Uri.IsHexDigit(text[i + 2]))
            {
                bytes.Add((byte)Convert.ToInt32(text.Substring(i + 1, 2), 16));
                i += 2;
            }
            else
                bytes.AddRange(Encoding.UTF8.GetBytes(text[i].ToString()));
        }
        return [.. bytes];
    }
}
