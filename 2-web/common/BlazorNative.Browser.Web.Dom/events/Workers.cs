using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Url;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>An error a worker's script did not handle (HTML §10.2.5), as the <c>Worker</c> object's <c>error</c> event carries it.</summary>
public sealed record WorkerError(string Message, string Filename, int Line, int Column);

/// <summary>
/// What a page gives the scripting that runs a new dedicated worker: the script's URL, the worker's name and type, the
/// worker's end of the port pair, and where the worker's unhandled errors and failure to load go (tasks of the page).
/// </summary>
public sealed record WorkerStart(Uri Url, string Name, string Type, PortEnd Inside, Action<WorkerError> ReportError, Action LoadFailed);

/// <summary>A running worker, as its <c>Worker</c> object holds it.</summary>
public interface IWorkerAgent
{
    /// <summary>"Terminate a worker" (§10.2.4): its loop stops, its tasks are dropped, nothing more runs in it.</summary>
    void Terminate();
}

/// <summary>A worker realm's own state: its name, its end of the port pair, and its close.</summary>
public sealed class WorkerScope(string name, PortEnd inside, Action close)
{
    public readonly string Name = name;
    public readonly PortEnd Inside = inside;
    public readonly Action Close = close;
}

/// <summary>A <c>Worker</c> (HTML §10.2.6): the page's side of a dedicated worker, its end of the implicit port pair.</summary>
public sealed class WorkerNative : DomNative
{
    public PortEnd Outside;
    public IWorkerAgent Agent;
}

public static class WorkerImpl
{
    /// <summary>
    /// new Worker(url, options) (§10.2.6.3): the URL parsed against the document's base (failure a <c>SyntaxError</c>), the
    /// port pair made, the worker started, and its messages delivered to this object from the start.
    /// </summary>
    public static WorkerNative Construct(DomRealm dom, string scriptUrl, Dict_WorkerOptions options)
    {
        WebUrl baseUrl = dom.Host?.Document is { } document ? dom.BaseWebUrl(document) : WebUrl.Parse((dom.Host?.Url ?? dom.WindowUrl)?.AbsoluteUri ?? "about:blank");
        Uri url = WebUrl.Parse(scriptUrl, baseUrl)?.ToUri() ?? throw DomError.Syntax(dom, $"Failed to construct 'Worker': The URL '{scriptUrl}' is invalid.");
        (PortEnd outside, PortEnd inside) = PortEnd.Pair();
        var worker = new WorkerNative { Outside = outside };
        outside.Bind(dom, () => worker.Wrapper, enabled: true);
        var start = new WorkerStart(url, options.Name, options.Type, inside,
            error => dom.Host?.QueueTask(() => ReportError(dom, worker, error)),
            () => dom.Host?.QueueTask(() => EventTargetImpl.Dispatch(dom, worker.Wrapper, EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, "error"))));
        worker.Agent = dom.Host?.StartWorker(start) ?? throw DomError.NotSupported(dom, "Failed to construct 'Worker': this page cannot run workers.");
        return worker;
    }

    /// <summary>The worker's unhandled error at its <c>Worker</c> object (§10.2.5): an <c>ErrorEvent</c>, reported here unless canceled.</summary>
    private static void ReportError(DomRealm dom, WorkerNative worker, WorkerError error)
    {
        ErrorEventNative e = EventImpl.Make(dom, new ErrorEventNative(), InterfaceIds.ErrorEvent, "error", cancelable: true);
        (e.Message, e.Filename, e.Lineno, e.Colno) = (error.Message, error.Filename, (uint)error.Line, (uint)error.Column);
        if (EventTargetImpl.Dispatch(dom, worker.Wrapper, e))
            dom.Host?.Warn("Uncaught (in worker) " + error.Message);
    }

    public static void terminate(DomRealm dom, WorkerNative self)
    {
        self.Outside.Close();
        self.Agent?.Terminate();
    }

    public static void postMessage(DomRealm dom, WorkerNative self, JsValue message, JsObject[] transfer)
        => postMessage(dom, self, message, new Dict_StructuredSerializeOptions { Transfer = transfer });

    public static void postMessage(DomRealm dom, WorkerNative self, JsValue message, Dict_StructuredSerializeOptions options)
        => self.Outside.Post(MessagePortImpl.Serialize(dom, message, options.Transfer));
}

public static class DedicatedWorkerGlobalScopeImpl
{
    public static string get_name(DomRealm dom, JsObject self) => dom.Worker?.Name ?? "";

    public static void postMessage(DomRealm dom, JsObject self, JsValue message, JsObject[] transfer)
        => postMessage(dom, self, message, new Dict_StructuredSerializeOptions { Transfer = transfer });

    public static void postMessage(DomRealm dom, JsObject self, JsValue message, Dict_StructuredSerializeOptions options)
        => dom.Worker?.Inside.Post(MessagePortImpl.Serialize(dom, message, options.Transfer));

    /// <summary>close (§10.2.1.2): the worker's closing flag set; the tasks queued are dropped, and no more come.</summary>
    public static void close(DomRealm dom, JsObject self) => dom.Worker?.Close();
}

public static class WorkerGlobalScopeImpl
{
    public static JsObject get_self(DomRealm dom, JsObject self) => dom.Global;

    public static WorkerLocationNative get_location(DomRealm dom, JsObject self)
        => dom.WorkerLocation ??= Host.Make(dom, new WorkerLocationNative { Url = WebUrl.Parse((dom.Host?.Url ?? dom.WindowUrl).AbsoluteUri) }, InterfaceIds.WorkerLocation);
}

/// <summary>A <c>WorkerLocation</c> (HTML §10.3.3): the worker's URL, read only.</summary>
public sealed class WorkerLocationNative : DomNative
{
    public WebUrl Url;
}

public static class WorkerLocationImpl
{
    public static string get_href(DomRealm dom, WorkerLocationNative self) => self.Url.Href;
    public static string get_origin(DomRealm dom, WorkerLocationNative self) => self.Url.Origin;
    public static string get_protocol(DomRealm dom, WorkerLocationNative self) => self.Url.Scheme + ":";
    public static string get_host(DomRealm dom, WorkerLocationNative self) => self.Url.HostAndPort;
    public static string get_hostname(DomRealm dom, WorkerLocationNative self) => self.Url.Hostname;
    public static string get_port(DomRealm dom, WorkerLocationNative self) => self.Url.PortString;
    public static string get_pathname(DomRealm dom, WorkerLocationNative self) => self.Url.Pathname;
    public static string get_search(DomRealm dom, WorkerLocationNative self) => self.Url.Search;
    public static string get_hash(DomRealm dom, WorkerLocationNative self) => self.Url.Hash;
    public static string toString(DomRealm dom, WorkerLocationNative self) => self.Url.Href;
}
