using BlazorNative.Dom;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// Where the JavaScript engine plugs in (Browser-Plan BR0, the seam WP1 fills): told of each document the content area
/// shows and of each it lets go. BR0 registers <see cref="NoPageScripts"/>; WP1 registers the engine's, a realm per document.
/// </summary>
/// <remarks>
/// Called on the UI thread, before the document is first styled and laid out, so script that changes the DOM there changes
/// what is first drawn. The engine does not run script (Blazor Native's Browser-Requirements §3): the document keeps
/// <c>script</c> elements as text, and pausing the parser at one (WR3) is still to come, so every script is seen after
/// the whole document is parsed. Events (the document's load, the page's input) come later through the same interface.
/// </remarks>
public interface IPageScripts
{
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
