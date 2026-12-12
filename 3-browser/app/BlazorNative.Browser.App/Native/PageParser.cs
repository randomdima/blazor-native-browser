using BlazorNative.Browser.App.Model;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// A page parsed by Blazor Native's HTML parser (its Browser-Requirements WR1–WR3): a response's bytes as they arrive,
/// their encoding sniffed; each script run where the parser stops at it, when <see cref="IPageScripts.RunsScripts"/>.
/// </summary>
internal static class PageParser
{
    private const int PieceSize = 16 * 1024;

    /// <summary>Markup the browser made or holds whole (a text file's page, a built-in page).</summary>
    public static async Task<Document> ParseAsync(Uri url, string markup, string source, IPageScripts scripts, CancellationToken cancellation)
    {
        HtmlDocumentParser parser = Create(source, charset: null, scripts);
        parser.Append(markup.AsSpan());
        parser.Close();
        await RunAsync(parser, url, scripts, cancellation);
        return parser.Document;
    }

    /// <summary>
    /// An HTML response's body, parsed piece by piece as the network gives it (Tech-Debt N4 closed); parsed again in the
    /// encoding a <c>meta</c> declares when the parser could not change to it on the fly (Blazor Native's Tech-Debt S132),
    /// as a browser loads the page again.
    /// </summary>
    public static async Task<Document> ParseAsync(PageResponse response, string source, IPageScripts scripts, CancellationToken cancellation)
    {
        HtmlDocumentParser parser = Create(source, response.Charset, scripts);
        using var bytes = new MemoryStream();
        var buffer = new byte[PieceSize];
        await using (Stream content = response.Content)
        {
            try
            {
                int read;
                while ((read = await content.ReadAsync(buffer, cancellation)) > 0)
                {
                    bytes.Write(buffer, 0, read);
                    parser.Append(buffer.AsSpan(0, read));
                    await RunAsync(parser, response.Url, scripts, cancellation);
                }
            }
            catch (IOException e) when (!cancellation.IsCancellationRequested)
            {
                throw new PageLoadException($"{response.Url.Host}: the connection broke while the page arrived ({e.Message}).", e);
            }
        }
        parser.Close();
        await RunAsync(parser, response.Url, scripts, cancellation);
        if (parser.EncodingChangeIgnored is not { } declared)
            return parser.Document;
        HtmlDocumentParser again = Create(source, declared, scripts);
        again.Append(bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
        again.Close();
        await RunAsync(again, response.Url, scripts, cancellation);
        return again.Document;
    }

    private static HtmlDocumentParser Create(string source, string charset, IPageScripts scripts)
        => new HtmlDocumentParser(source) { TransportCharset = charset, Scripting = scripts?.RunsScripts == true };

    /// <summary>Parses what has arrived, each script the parser stops at run before it goes on.</summary>
    private static async Task RunAsync(HtmlDocumentParser parser, Uri url, IPageScripts scripts, CancellationToken cancellation)
    {
        while (parser.Run() == HtmlParseStatus.Script)
        {
            Element script = parser.BeginScript();
            try
            {
                if (scripts != null)
                    await scripts.ScriptReachedAsync(new PageScript(url, parser.Document, script, parser.Write), cancellation);
            }
            finally
            {
                parser.EndScript();
            }
        }
    }
}
