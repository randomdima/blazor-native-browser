using BlazorNative.Browser.Web.Dom;
using BlazorNative.Browser.Web.Scripting;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// Where the JavaScript engine plugs in (Browser-Plan BR0, the seam WP1 fills): given each document the parser begins, and
/// told of each the content area shows and lets go. <see cref="NoPageScripts"/> runs none; <see cref="PageScripts"/>
/// (WP1) a realm and an event loop per document.
/// </summary>
/// <remarks>
/// The engine does not run script (Blazor Native's Browser-Requirements §3): it parses with Blazor Native's HTML parser,
/// which stops at each script's end tag (WR3) when <see cref="RunsScripts"/> says scripting is on. The
/// <see cref="PageScripting"/> <see cref="Begin"/> gives then runs the scripts as the parser reaches them, off the UI
/// thread and before the document is shown, driven by <see cref="PageParser"/>. <see cref="DocumentLoaded"/> is called on
/// the UI thread before the document is first styled and laid out, and its event loop runs there from then on.
/// </remarks>
public interface IPageScripts
{
    /// <summary>
    /// Whether scripting is on: the parser then stops at each script and <c>noscript</c>'s content is raw text, as in a
    /// browser running script. Off (the default), <c>noscript</c>'s content shows, as with script disabled.
    /// </summary>
    bool RunsScripts => false;

    /// <summary>
    /// The parser begins a document with scripting on: what runs its scripts, driven by the parser's flow; null for none.
    /// The caller disposes it when the parse fails or is given up; else it lives until <see cref="DocumentUnloaded"/>.
    /// </summary>
    PageScripting Begin(Uri url, HtmlDocumentParser parser) => null;

    /// <summary>The navigable the pages' scripts navigate and keep history entries through (the browser's session history).</summary>
    INavigable Navigable { get => null; set { } }

    /// <summary>The scripts of one tab: its own <see cref="Navigable"/> (its session history), the rest shared.</summary>
    IPageScripts ForTab() => this;

    /// <summary>A document about to be shown, with its scripts in document order. On the UI thread.</summary>
    void DocumentLoaded(PageDocument page);

    /// <summary>A document no longer shown: navigated away from, or the browser closing. Its realm can go. On the UI thread.</summary>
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
public sealed record PageDocument(Uri Url, Document Document, IReadOnlyList<Element> Scripts, DocumentView View)
{
    /// <summary>The interaction of the frame showing the document, which moves its focus; null before it shows and as a view.</summary>
    public Func<Interaction> Interaction { get; init; }
}

/// <summary>No script engine: scripts are left as text, and <c>noscript</c> shows (<c>--Browser:Scripts=false</c>).</summary>
public sealed class NoPageScripts : IPageScripts
{
    public void DocumentLoaded(PageDocument page)
    {
    }

    public void DocumentUnloaded(PageDocument page)
    {
    }
}
