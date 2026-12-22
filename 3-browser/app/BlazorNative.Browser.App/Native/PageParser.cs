using BlazorNative.Browser.App.Model;
using BlazorNative.Browser.Web.Scripting;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// A page parsed by Blazor Native's HTML parser (its Browser-Requirements WR1–WR3): a response's bytes as they arrive,
/// their encoding sniffed; with <see cref="IPageScripts.RunsScripts"/>, its scripts run as the parser reaches them and the
/// event loop spun while it waits for a script or for the network (<see cref="PageScripting"/>), then the deferred scripts.
/// </summary>
internal static class PageParser
{
    private const int PieceSize = 16 * 1024;

    /// <summary>Markup the browser made or holds whole (a text file's page, a built-in page).</summary>
    public static async Task<Document> ParseAsync(Uri url, string markup, string source, IPageScripts scripts, CancellationToken cancellation, Action<Document> begun = null)
    {
        HtmlDocumentParser parser = Create(source, charset: null, scripts, begun);
        PageScripting scripting = Begin(url, parser, scripts);
        try
        {
            parser.Append(markup.AsSpan());
            parser.Close();
            await FinishAsync(parser, scripting, cancellation);
            return parser.Document;
        }
        catch
        {
            scripting?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// An HTML response's body, parsed piece by piece as the network gives it (Tech-Debt N4 closed); parsed again in the
    /// encoding a <c>meta</c> declares when the parser could not change to it on the fly (Blazor Native's Tech-Debt S132),
    /// as a browser loads the page again, its scripts with it.
    /// </summary>
    public static async Task<Document> ParseAsync(PageResponse response, string source, IPageScripts scripts, CancellationToken cancellation, Action<Document> begun = null)
    {
        HtmlDocumentParser parser = Create(source, response.Charset, scripts, begun);
        PageScripting scripting = Begin(response.Url, parser, scripts);
        try
        {
            using var bytes = new MemoryStream();
            var buffer = new byte[PieceSize];
            await using (Stream content = response.Content)
            {
                try
                {
                    while (true)
                    {
                        Task<int> reading = content.ReadAsync(buffer, cancellation).AsTask();
                        int read = scripting != null ? await scripting.WhileWaitingAsync(reading, cancellation) : await reading;
                        if (read == 0)
                            break;
                        bytes.Write(buffer, 0, read);
                        parser.Append(buffer.AsSpan(0, read));
                        await RunAsync(parser, scripting, cancellation);
                    }
                }
                catch (IOException e) when (!cancellation.IsCancellationRequested)
                {
                    throw new PageLoadException($"{response.Url.Host}: the connection broke while the page arrived ({e.Message}).", e);
                }
            }
            parser.Close();
            if (parser.EncodingChangeIgnored is not { } declared)
            {
                await FinishAsync(parser, scripting, cancellation);
                return parser.Document;
            }
            await RunAsync(parser, scripting, cancellation);
            scripting?.Dispose();
            scripting = null;
            HtmlDocumentParser again = Create(source, declared, scripts, begun);
            scripting = Begin(response.Url, again, scripts);
            again.Append(bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
            again.Close();
            await FinishAsync(again, scripting, cancellation);
            return again.Document;
        }
        catch
        {
            scripting?.Dispose();
            throw;
        }
    }

    /// <summary>A parser for the page; <paramref name="begun"/> is given its document before anything is parsed into it.</summary>
    private static HtmlDocumentParser Create(string source, string charset, IPageScripts scripts, Action<Document> begun)
    {
        var parser = new HtmlDocumentParser(source) { TransportCharset = charset, Scripting = scripts?.RunsScripts == true };
        begun?.Invoke(parser.Document);
        return parser;
    }

    private static PageScripting Begin(Uri url, HtmlDocumentParser parser, IPageScripts scripts)
        => scripts?.RunsScripts == true ? scripts.Begin(url, parser) : null;

    /// <summary>Parses what has arrived: with scripting, each script run as the parser reaches it; else none stops it.</summary>
    private static async Task RunAsync(HtmlDocumentParser parser, PageScripting scripting, CancellationToken cancellation)
    {
        if (scripting != null)
        {
            await scripting.ParseAsync(cancellation);
            return;
        }
        while (parser.Run() == HtmlParseStatus.Script)
        {
            parser.BeginScript();
            parser.EndScript();
        }
    }

    /// <summary>The input closed: parsed to its end, then the end's deferred scripts and <c>DOMContentLoaded</c>.</summary>
    private static async Task FinishAsync(HtmlDocumentParser parser, PageScripting scripting, CancellationToken cancellation)
    {
        await RunAsync(parser, scripting, cancellation);
        if (scripting != null)
            await scripting.FinishParsingAsync(cancellation);
    }
}
