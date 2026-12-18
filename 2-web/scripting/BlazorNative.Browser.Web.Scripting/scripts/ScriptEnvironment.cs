using BlazorNative.Browser.Web.Dom;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>An external script to fetch: its URL resolved against the document's base, and its element's <c>charset</c>.</summary>
public sealed record ScriptRequest(Uri Url, Uri Document, string Charset);

/// <summary>What a page's scripts need from the browser around them.</summary>
/// <remarks>A record: a frame's document runs in its parent's, its navigable and referrer replaced (<c>with</c>).</remarks>
public sealed record ScriptEnvironment
{
    /// <summary>Fetches an external script's text, decoded (a BOM, the response's charset, the element's, else UTF-8); throws for a failure.</summary>
    public required Func<ScriptRequest, CancellationToken, Task<string>> FetchScript { get; init; }

    /// <summary>Where <c>console</c> and reported errors go.</summary>
    public Action<ConsoleLevel, string> Console { get; init; } = static (_, _) => { };

    /// <summary>The clock timers run on.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    public string UserAgent { get; init; } = "Mozilla/5.0 (X11; Linux x86_64) BlazorNativeBrowser/0.1";

    /// <summary>
    /// The navigable the page is shown in (the browser's session history and navigations); null for a page of its own,
    /// whose same-document entries (fragments, <c>pushState</c>) a <see cref="LocalNavigable"/> keeps.
    /// </summary>
    public INavigable Navigable { get; init; }

    /// <summary>What fetches for the page's <c>fetch</c> and <c>XMLHttpRequest</c> (the network layer); null for none.</summary>
    public IFetcher Fetcher { get; init; }

    /// <summary>The page the navigation came from (<c>document.referrer</c>); null for none.</summary>
    public Uri Referrer { get; init; }

    /// <summary>Whose <c>localStorage</c> the page uses beside its origin (a profile); null for the browser's one.</summary>
    public object StoragePartition { get; init; }

    /// <summary>What begins and shows the page's frames' documents (the browser's views of them); null: they are scripted with this environment and never drawn.</summary>
    public IFrameHost Frames { get; init; }

    /// <summary>The navigable the page is a frame's document in; null for a top-level page.</summary>
    internal FrameContext Frame { get; init; }

    /// <summary>
    /// An external script's text: a <c>blob:</c> URL's from the blob URL store (File API §8, UTF-8), any other through
    /// <see cref="FetchScript"/>, begun as <see cref="Start"/> begins it.
    /// </summary>
    internal Task<string> LoadScript(ScriptRequest request, CancellationToken cancellation)
    {
        if (request.Url.Scheme != "blob")
            return Start(FetchScript, request, cancellation);
        return BlobUrls.Fetch(request.Url) is { Body: { } body }
            ? Task.FromResult(new System.Text.UTF8Encoding(false).GetString(body).TrimStart('\uFEFF'))
            : Task.FromException<string>(new IOException("no blob at this blob: URL"));
    }

    /// <summary><paramref name="fetch"/> begun: a failure it throws at once is its task's, so it reaches the script's <c>error</c>, not the inserting script.</summary>
    internal static Task<string> Start(Func<ScriptRequest, CancellationToken, Task<string>> fetch, ScriptRequest request, CancellationToken cancellation)
    {
        try
        {
            return fetch(request, cancellation);
        }
        catch (Exception e)
        {
            return Task.FromException<string>(e);
        }
    }
}

/// <summary>
/// The browser's part in a page's frames (Jsfiddle-Plan JF4): it makes each frame document's scripting, as it does a
/// page's, and shows the document in its <c>iframe</c>. Called on the page's host thread.
/// </summary>
public interface IFrameHost
{
    /// <summary>A frame's document the parser begins: its scripting, made over <paramref name="environment"/> with the host's own per-document parts (its fetcher) added by <c>with</c>.</summary>
    PageScripting Begin(Uri url, HtmlDocumentParser parser, ScriptEnvironment environment);

    /// <summary>
    /// A frame's document, parsed, becomes its navigable's active one: its view made and shown in <paramref name="frame"/>
    /// of <paramref name="parent"/>'s view, then <paramref name="shown"/> called on the host thread with the view and what
    /// drives it (null for none), which <see cref="PageScripting.Shown"/> takes.
    /// </summary>
    void Show(PageScripting parent, Element frame, PageScripting child, Action<BlazorNative.DocumentView, Func<BlazorNative.Interaction>> shown);

    /// <summary>A frame's document is no longer its navigable's (navigated away, removed, its page gone): unloaded and let go.</summary>
    void Unloaded(PageScripting child);
}

/// <summary>One script run: its name (URL or <c>inline</c>), what compiling and running it took.</summary>
/// <param name="CompileMs">ScriptCompiler's parse, analysis and the top level's IL; the functions it calls compile as they run.</param>
/// <param name="RunMs">The top level's run, the JIT of its methods and its callees' compiles included.</param>
public sealed record ScriptRun(string Name, double CompileMs, double RunMs, bool Failed);
