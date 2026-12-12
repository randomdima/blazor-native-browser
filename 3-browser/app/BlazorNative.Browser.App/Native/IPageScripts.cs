using BlazorNative.Dom;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// Where the JavaScript engine plugs in (Browser-Plan BR0, the seam WP1 fills): told of each document the content area
/// shows and of each it lets go. BR0 registers <see cref="NoPageScripts"/>; WP1 registers the engine's, a realm per document.
/// </summary>
/// <remarks>
/// <see cref="DocumentLoaded"/> is called on the UI thread, before the document is first styled and laid out, so script
/// that changes the DOM there changes what is first drawn. The engine does not run script (Blazor Native's
/// Browser-Requirements §3): it parses with Blazor Native's HTML parser, which stops at each script's end tag (WR3) when
/// <see cref="RunsScripts"/> says scripting is on, and <see cref="ScriptReachedAsync"/> runs it there, in document order,
/// with the document parsed up to it; off the UI thread, before the document is shown. Events (the document's load, the
/// page's input) come later through the same interface.
/// </remarks>
public interface IPageScripts
{
    /// <summary>
    /// Whether scripting is on: the parser then stops at each script and <c>noscript</c>'s content is raw text, as in a
    /// browser running script. Off (the default), <c>noscript</c>'s content shows, as with script disabled.
    /// </summary>
    bool RunsScripts => false;

    /// <summary>
    /// A script the parser reached (its end tag), the document parsed up to it: run it now, an external one once fetched;
    /// <see cref="PageScript.Write"/> is its <c>document.write</c>. Parsing goes on when the task completes.
    /// </summary>
    Task ScriptReachedAsync(PageScript script, CancellationToken cancellation) => Task.CompletedTask;

    /// <summary>A document about to be shown, with its scripts in document order.</summary>
    void DocumentLoaded(PageDocument page);

    /// <summary>A document no longer shown: navigated away from, or the browser closing. Its realm can go.</summary>
    void DocumentUnloaded(PageDocument page);
}

/// <summary>A document the content area shows, as script sees it.</summary>
/// <param name="Url">Its URL after redirects: its origin and what its relative URLs resolve against.</param>
/// <param name="Document">The engine's DOM, which the bindings call directly.</param>
/// <param name="Scripts">Its <c>script</c> elements in document order; an element's <c>src</c> or text says what it runs.</param>
/// <param name="View">
/// The document's view: its style, layout and frames. Null when the browser runs as a view of another app's page, where
/// that page styles and lays the document out (Blazor Native's Mirror-Plan N10).
/// </param>
public sealed record PageDocument(Uri Url, Document Document, IReadOnlyList<Element> Scripts, DocumentView View);

/// <summary>A script the parser stopped at.</summary>
/// <param name="Url">The document's URL after redirects.</param>
/// <param name="Document">The document, parsed up to the script.</param>
/// <param name="Script">The <c>script</c> element; its <c>src</c> or text says what it runs.</param>
/// <param name="Write">
/// <c>document.write</c>: the text inserted after the script and parsed there and then; false once the script's turn is
/// over (a write from elsewhere opens a new document, which is the browser's to do).
/// </param>
public sealed record PageScript(Uri Url, Document Document, Element Script, Func<string, bool> Write);

/// <summary>BR0's script engine: none. Scripts are left as text.</summary>
public sealed class NoPageScripts : IPageScripts
{
    public void DocumentLoaded(PageDocument page)
    {
    }

    public void DocumentUnloaded(PageDocument page)
    {
    }
}
