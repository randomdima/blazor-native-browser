using System.Text.Json;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// A page's module scripts (HTML §8.1.4, on JS4's module records): the realm's <see cref="IModuleLoader"/> over the
/// environment's script fetcher, and a module script's graph loaded, linked and evaluated as its script element asks.
/// </summary>
/// <remarks>
/// Import maps (§8.1.5) take their <c>imports</c> and <c>scopes</c>, merged in order; not yet <c>integrity</c> (theirs or
/// a script's), CORS (security deferred), module workers (Tech-Debt W21, W24). A module's fetch started when its element was prepared is the one its graph's load uses.
/// </remarks>
internal sealed class ModuleScripts(Realm realm, EventLoop loop, ScriptEnvironment environment, Func<Uri> documentUrl, CancellationToken cancellation) : IModuleLoader
{
    private readonly Dictionary<string, Task<string>> _fetches = new Dictionary<string, Task<string>>(StringComparer.Ordinal);
    private int _inline;
    private readonly List<(string Prefix, Dictionary<string, string> Map)> _scopes = new List<(string, Dictionary<string, string>)>();
    private readonly Dictionary<string, string> _imports = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The errors a failed fetch rejected a graph's load with: such a graph has no result, so its element gets <c>error</c>, not a report.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> _fetchFailures = new System.Runtime.CompilerServices.ConditionalWeakTable<object, object>();

    /// <summary>
    /// An import map's JSON (§8.1.5.3), its addresses resolved against <paramref name="baseUrl"/>; a map that does not
    /// parse is reported and ignored. A later map's entries do not replace an earlier one's (§8.1.5.4's merge).
    /// </summary>
    public void AddImportMap(string json, Uri baseUrl, Action<string> warn)
    {
        try
        {
            using JsonDocument map = JsonDocument.Parse(json);
            if (map.RootElement.TryGetProperty("imports", out JsonElement imports) && imports.ValueKind == JsonValueKind.Object)
                Merge(_imports, imports, baseUrl);
            if (map.RootElement.TryGetProperty("scopes", out JsonElement scopes) && scopes.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty scope in scopes.EnumerateObject())
                {
                    if (scope.Value.ValueKind != JsonValueKind.Object || !Uri.TryCreate(baseUrl, scope.Name, out Uri prefix))
                        continue;
                    var entries = new Dictionary<string, string>(StringComparer.Ordinal);
                    Merge(entries, scope.Value, baseUrl);
                    _scopes.Add((prefix.AbsoluteUri, entries));
                }
                _scopes.Sort((a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));
            }
        }
        catch (JsonException e)
        {
            warn($"an import map was ignored: {e.Message}");
        }
    }

    private void Merge(Dictionary<string, string> into, JsonElement entries, Uri baseUrl)
    {
        foreach (JsonProperty entry in entries.EnumerateObject())
        {
            string key = AsUrl(entry.Name, baseUrl)?.AbsoluteUri ?? entry.Name;
            if (entry.Value.ValueKind == JsonValueKind.String && Uri.TryCreate(baseUrl, entry.Value.GetString(), out Uri address))
                into.TryAdd(key, address.AbsoluteUri);
        }
    }

    /// <summary>"Resolve a URL-like module specifier" (§8.1.5.2): an absolute URL, or one starting with <c>/</c>, <c>./</c> or <c>../</c>; else null.</summary>
    private static Uri AsUrl(string specifier, Uri baseUrl)
    {
        bool relative = specifier.StartsWith('/') || specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal);
        return relative ? Uri.TryCreate(baseUrl, specifier, out Uri r) ? r : null
            : Uri.TryCreate(specifier, UriKind.Absolute, out Uri a) && a.Scheme.Length > 1 ? a : null;
    }

    /// <summary>"Resolve an imports match" (§8.1.5.2): the exact key, else the longest key ending in <c>/</c> that prefixes it.</summary>
    private static string Match(string specifier, Dictionary<string, string> map)
    {
        if (map.TryGetValue(specifier, out string exact))
            return exact;
        string best = null;
        foreach (string key in map.Keys)
        {
            if (key.EndsWith('/') && specifier.StartsWith(key, StringComparison.Ordinal) && (best == null || key.Length > best.Length))
                best = key;
        }
        return best == null ? null : map[best] + specifier[best.Length..];
    }

    /// <summary>Starts fetching <paramref name="url"/> now, for the graph that loads it later; the fetch.</summary>
    public Task<string> Prefetch(Uri url) => Fetching(url.AbsoluteUri);

    private Task<string> Fetching(string url)
    {
        if (!_fetches.TryGetValue(url, out Task<string> task))
            _fetches[url] = task = environment.LoadScript(new ScriptRequest(new Uri(url), documentUrl(), null), cancellation);
        return task;
    }

    /// <summary>"Resolve a module specifier" (HTML §8.1.5.1): the import maps' scopes for the referrer, then their imports, then the specifier as a URL.</summary>
    public string Resolve(string specifier, string referrerUrl)
    {
        var baseUrl = referrerUrl != null && Uri.TryCreate(referrerUrl, UriKind.Absolute, out Uri referrer) ? referrer : documentUrl();
        Uri asUrl = AsUrl(specifier, baseUrl);
        string normalized = asUrl?.AbsoluteUri ?? specifier;
        foreach ((string prefix, Dictionary<string, string> map) in _scopes)
        {
            if ((baseUrl.AbsoluteUri == prefix || prefix.EndsWith('/') && baseUrl.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal)) && Match(normalized, map) is { } scoped)
                return scoped;
        }
        if (Match(normalized, _imports) is { } mapped)
            return mapped;
        return asUrl?.AbsoluteUri ?? throw JsException.TypeError($"Failed to resolve module specifier \"{specifier}\": no import map names it.");
    }

    public void Fetch(string url, ModuleType type, Action<string> loaded, Action<JsValue> failed)
    {
        Fetching(url).ContinueWith(task => loop.Queue(() =>
        {
            if (task.IsCompletedSuccessfully)
            {
                // The module map holds the record from here on; a failure stays for its error (Memory-Plan ME2).
                if (_fetches.TryGetValue(url, out Task<string> kept) && kept == task)
                    _fetches.Remove(url);
                loaded(task.Result);
            }
            else
            {
                JsValue error = JsException.TypeError($"Failed to fetch the module {url}: {task.Exception?.InnerException?.Message ?? "cancelled"}").GetValue(realm);
                if (error.O != null)
                    _fetchFailures.AddOrUpdate(error.O, null);
                failed(error);
            }
        }), TaskScheduler.Default);
    }

    /// <summary>
    /// "Run a module script" (HTML §8.1.4.6): the graph at <paramref name="url"/>, or the inline module
    /// <paramref name="inlineSource"/> at the document's URL, loaded, linked and evaluated; settles when its evaluation
    /// does: false when a module of the graph could not be fetched (the script has no result, HTML's <c>error</c> at its
    /// element). Any other failure to load or evaluate is given to <paramref name="report"/>.
    /// </summary>
    public Task<bool> RunAsync(Uri url, string inlineSource, Action<Exception> report)
    {
        string specifier;
        if (inlineSource != null)
        {
            // An inline module has no URL of its own: a unique key in the module map at its document's URL.
            specifier = documentUrl().AbsoluteUri.Split('#')[0] + "#inline-module-" + ++_inline;
            realm.Modules[(specifier, ModuleType.JavaScript)] = ScriptCompiler.CompileModule(realm, specifier, inlineSource, new CompileOptions { SourceName = documentUrl().AbsoluteUri });
        }
        else
            specifier = url.AbsoluteUri;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (ScriptCompiler.ImportModule(realm, specifier).O is not PromiseObject promise)
        {
            done.SetResult(true);
            return done.Task;
        }
        Promises.PerformPromiseThen(promise, _ => done.TrySetResult(true), reason =>
        {
            if (reason.O != null && _fetchFailures.TryGetValue(reason.O, out _))
            {
                done.TrySetResult(false);
                return;
            }
            report(new JsException(reason));
            done.TrySetResult(true);
        });
        return done.Task;
    }
}
