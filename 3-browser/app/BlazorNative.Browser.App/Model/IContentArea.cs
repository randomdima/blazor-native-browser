using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.App.Model;

/// <summary>
/// What shows a page's document (Hosting-Model-Plan §2's contract: the page's own needs behind its own interface): a frame
/// in the browser's document, implemented at native startup on Blazor Native's engine.
/// </summary>
public interface IContentArea
{
    /// <summary>
    /// Off the UI thread: <paramref name="markup"/> parsed as the document at <paramref name="url"/>, and the resources it
    /// names fetched through the loader, so that <see cref="Show"/> waits on none of them.
    /// </summary>
    Task<PreparedPage> PrepareAsync(Uri url, string markup, CancellationToken cancellation);

    /// <summary>
    /// Off the UI thread: an HTML response's body parsed as it arrives (its bytes, their encoding sniffed), and its
    /// resources fetched, as <see cref="PrepareAsync(Uri, string, CancellationToken)"/> does for markup. By default the
    /// body is read whole and decoded first.
    /// </summary>
    async Task<PreparedPage> PrepareAsync(PageResponse response, CancellationToken cancellation)
    {
        PageResponse whole = await response.WholeAsync(cancellation);
        return await PrepareAsync(whole.Url, MediaTypes.Decode(whole), cancellation);
    }

    /// <summary>Completes once <see cref="Show"/> can be called: the browser's page exists.</summary>
    Task Ready { get; }

    /// <summary>On the UI thread: the prepared document made the frame's next one; the frame's <c>src</c> that shows it.</summary>
    /// <exception cref="PageLoadException">The content area cannot show documents here (its message says why).</exception>
    string Show(PreparedPage page);

    /// <summary>
    /// A link followed in the shown document by the engine itself (scripting off), to the absolute URL given: the browser
    /// navigates there or not. With scripting on, the page's links and forms go through <see cref="Navigable"/>.
    /// </summary>
    event Action<Uri> LinkFollowed;

    /// <summary>The navigable the shown documents' scripts use (the browser's session history); set by the browser.</summary>
    INavigable Navigable { get => null; set { } }

    /// <summary>
    /// A traversal to another entry of the document the content area showed last: its URL and state restored, with
    /// <c>popstate</c> when <paramref name="fire"/> (HTML §7.4.6.2). Nothing without scripting.
    /// </summary>
    void Restore(Uri url, object state, bool fire)
    {
    }

    /// <summary>A same-document navigation of the document shown last (a fragment), done by its scripting; false when it has none.</summary>
    bool NavigateInDocument(Uri url) => false;

    /// <summary><c>beforeunload</c> at the document shown last: whether it asked to stay.</summary>
    bool BeforeUnload() => false;

    /// <summary>Where the document shown last is scrolled, in CSS px.</summary>
    (double X, double Y) ScrollPosition { get => default; set { } }
}

/// <summary>The tabs' content areas (Browser-Plan BR2): one opened per tab, closed with it, its documents then let go.</summary>
public interface IContentAreas
{
    IContentArea Open();

    void Close(IContentArea area);
}

/// <summary>A document ready to show, or the parser's reasons for refusing it (<see cref="Refused"/>).</summary>
/// <param name="Title">The document's <c>title</c>, trimmed; null for none.</param>
/// <param name="Diagnostics">The parser's errors, located; the error page lists them.</param>
/// <param name="Content">The content area's own state for <see cref="IContentArea.Show"/>.</param>
public sealed record PreparedPage(Uri Url, string Title, bool Refused, IReadOnlyList<string> Diagnostics, object Content);
