using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>An external script to fetch: its URL resolved against the document's base, and its element's <c>charset</c>.</summary>
public sealed record ScriptRequest(Uri Url, Uri Document, string Charset);

/// <summary>What a page's scripts need from the browser around them.</summary>
public sealed class ScriptEnvironment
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
}

/// <summary>One script run: its name (URL or <c>inline</c>), what compiling and running it took.</summary>
/// <param name="CompileMs">ScriptCompiler's parse, analysis and the top level's IL; the functions it calls compile as they run.</param>
/// <param name="RunMs">The top level's run, the JIT of its methods and its callees' compiles included.</param>
public sealed record ScriptRun(string Name, double CompileMs, double RunMs, bool Failed);
