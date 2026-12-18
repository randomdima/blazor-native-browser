using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Url;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A <c>Request</c> (Fetch §5.4): the request's URL, method, modes and signal, its headers and body.</summary>
public sealed class RequestNative : BodyNative
{
    public WebUrl Url;
    public string Method = "GET";
    public string Mode = "cors", Credentials = "same-origin", Cache = "default", Redirect = "follow";
    public string Referrer = "about:client", ReferrerPolicy = "", Integrity = "";
    public bool Keepalive;
    public AbortSignalNative Signal;
}

/// <summary>A <c>Response</c> (Fetch §5.5).</summary>
public sealed class ResponseNative : BodyNative
{
    public string Type = "default";
    public string Url = "";
    public bool Redirected;
    public ushort Status = 200;
    public string StatusText = "";
}

/// <summary>The page's base URL for what script fetches (the document's base, else the window's).</summary>
internal static class FetchUrls
{
    public static WebUrl Base(DomRealm dom) => Navigation.Page(dom) is { } page ? dom.BaseWebUrl(page) : WebUrl.Parse(dom.WindowUrl?.AbsoluteUri ?? Navigation.UrlOf(dom).AbsoluteUri);

    public static WebUrl Parse(DomRealm dom, string url, string what)
        => WebUrl.Parse(url, Base(dom)) ?? throw JsException.TypeError($"Failed to {what}: '{url}' is not a valid URL.");
}

public static class RequestImpl
{
    private static readonly HashSet<string> Normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DELETE", "GET", "HEAD", "OPTIONS", "POST", "PUT" };

    /// <summary>The Request constructor (§5.4), what WP4a can take of it: a URL or a request, and RequestInit's members.</summary>
    public static RequestNative Construct(DomRealm dom, Union_Request_or_USVString input, Dict_RequestInit init)
    {
        var request = new RequestNative();
        RequestNative from = input.Which == 0 ? input.V0 : null;
        if (from != null)
        {
            (request.Url, request.Method, request.Mode, request.Credentials, request.Cache, request.Redirect) = (from.Url.Clone(), from.Method, from.Mode, from.Credentials, from.Cache, from.Redirect);
            (request.Referrer, request.ReferrerPolicy, request.Integrity, request.Keepalive, request.Body) = (from.Referrer, from.ReferrerPolicy, from.Integrity, from.Keepalive, from.Body);
        }
        else
        {
            request.Url = FetchUrls.Parse(dom, input.V1, "construct 'Request'");
            if (request.Url.IncludesCredentials)
                throw JsException.TypeError("Failed to construct 'Request': the URL includes credentials.");
        }
        request.Url.Fragment = null;
        if (init.HasMethod)
        {
            if (!HeadersImpl.IsToken(init.Method))
                throw JsException.TypeError($"Failed to construct 'Request': '{init.Method}' is not a valid HTTP method.");
            if (init.Method.ToUpperInvariant() is "CONNECT" or "TRACE" or "TRACK")
                throw JsException.TypeError($"Failed to construct 'Request': '{init.Method}' HTTP method is unsupported.");
            request.Method = Normalized.Contains(init.Method) ? init.Method.ToUpperInvariant() : init.Method;
        }
        if (init.HasMode)
        {
            if (init.Mode == "navigate")
                throw JsException.TypeError("Failed to construct 'Request': Cannot construct a Request with a RequestInit whose mode member is set as 'navigate'.");
            request.Mode = init.Mode;
        }
        if (init.HasCredentials)
            request.Credentials = init.Credentials;
        if (init.HasCache)
        {
            if (init.Cache == "only-if-cached" && request.Mode != "same-origin")
                throw JsException.TypeError("Failed to construct 'Request': 'only-if-cached' can be set only with 'same-origin' mode.");
            request.Cache = init.Cache;
        }
        if (init.HasRedirect)
            request.Redirect = init.Redirect;
        if (init.HasReferrer)
            request.Referrer = init.Referrer.Length == 0 ? "" : FetchUrls.Parse(dom, init.Referrer, "construct 'Request'").Href;
        if (init.HasReferrerPolicy)
            request.ReferrerPolicy = init.ReferrerPolicy;
        if (init.HasIntegrity)
            request.Integrity = init.Integrity;
        if (init.Keepalive is bool keepalive)
            request.Keepalive = keepalive;
        request.Signal = Host.Make(dom, new AbortSignalNative(), InterfaceIds.AbortSignal);
        AbortSignalNative follow = init.HasSignal ? init.Signal : from?.Signal;
        if (follow != null)
        {
            if (follow.Aborted)
                (request.Signal.Aborted, request.Signal.Reason) = (true, follow.Reason);
            else
                follow.OnAbort.Add(() => request.Signal.Abort(dom, follow.Reason));
        }
        request.Headers = HeadersImpl.Make(dom, request.Mode == "no-cors" ? "request-no-cors" : "request");
        if (init.HasHeaders)
            HeadersImpl.Fill(request.Headers, init.Headers);
        else if (from != null)
            request.Headers.List.AddRange(from.Headers.List);
        if (init.HasBody && init.Body.Which >= 0 || from?.Body != null)
        {
            if (request.Method is "GET" or "HEAD")
                throw JsException.TypeError("Failed to construct 'Request': Request with GET/HEAD method cannot have body.");
        }
        if (init.HasBody && init.Body.Which >= 0)
        {
            JsValue given = Union_ReadableStream_or_Blob_or_BufferSource_or_FormData_or_URLSearchParams_or_USVString_Nullable.ToJs(dom, init.Body);
            (byte[] body, string type) = BodyImpl.Extract(dom, given);
            request.Body = body;
            if (type != null && !request.Headers.Has("content-type"))
                request.Headers.List.Add(new KeyValuePair<string, string>("Content-Type", type));
        }
        else if (from != null && from.Body != null)
        {
            if (from.Used)
                throw JsException.TypeError("Failed to construct 'Request': Cannot construct a Request with a Request object that has already been used.");
            from.Used = true;
        }
        return request;
    }

    public static string get_method(DomRealm dom, RequestNative self) => self.Method;
    public static string get_url(DomRealm dom, RequestNative self) => self.Url.Href;
    public static HeadersNative get_headers(DomRealm dom, RequestNative self) => self.Headers;
    public static string get_destination(DomRealm dom, RequestNative self) => "";
    public static string get_referrer(DomRealm dom, RequestNative self) => self.Referrer == "about:client" ? "about:client" : self.Referrer;
    public static string get_referrerPolicy(DomRealm dom, RequestNative self) => self.ReferrerPolicy;
    public static string get_mode(DomRealm dom, RequestNative self) => self.Mode;
    public static string get_credentials(DomRealm dom, RequestNative self) => self.Credentials;
    public static string get_cache(DomRealm dom, RequestNative self) => self.Cache;
    public static string get_redirect(DomRealm dom, RequestNative self) => self.Redirect;
    public static string get_integrity(DomRealm dom, RequestNative self) => self.Integrity;
    public static bool get_keepalive(DomRealm dom, RequestNative self) => self.Keepalive;
    public static bool get_isReloadNavigation(DomRealm dom, RequestNative self) => false;
    public static bool get_isHistoryNavigation(DomRealm dom, RequestNative self) => false;
    public static AbortSignalNative get_signal(DomRealm dom, RequestNative self) => self.Signal;

    public static RequestNative clone(DomRealm dom, RequestNative self)
    {
        if (self.Used)
            throw JsException.TypeError("Failed to execute 'clone' on 'Request': Request body is already used.");
        RequestNative copy = Host.Make(dom, new RequestNative
        {
            Url = self.Url.Clone(), Method = self.Method, Mode = self.Mode, Credentials = self.Credentials, Cache = self.Cache, Redirect = self.Redirect,
            Referrer = self.Referrer, ReferrerPolicy = self.ReferrerPolicy, Integrity = self.Integrity, Keepalive = self.Keepalive, Body = self.Body,
        }, InterfaceIds.Request);
        copy.Headers = HeadersImpl.Make(dom, self.Headers.Guard, self.Headers.List);
        copy.Signal = Host.Make(dom, new AbortSignalNative(), InterfaceIds.AbortSignal);
        if (self.Signal.Aborted)
            (copy.Signal.Aborted, copy.Signal.Reason) = (true, self.Signal.Reason);
        else
            self.Signal.OnAbort.Add(() => copy.Signal.Abort(dom, self.Signal.Reason));
        return copy;
    }
}

public static class ResponseImpl
{
    private static bool IsNullBodyStatus(int status) => status is 101 or 103 or 204 or 205 or 304;

    /// <summary>"Initialize a response" (§5.5).</summary>
    private static ResponseNative Initialize(DomRealm dom, ResponseNative response, Dict_ResponseInit init, (byte[] Body, string Type)? body)
    {
        if (init.Status is < 200 or > 599)
            throw JsException.RangeError($"Failed to construct 'Response': The status provided ({init.Status}) is outside the range [200, 599].");
        if (init.StatusText.Any(c => c > 0xFF || c is '\r' or '\n'))
            throw JsException.TypeError("Failed to construct 'Response': Invalid statusText.");
        (response.Status, response.StatusText) = (init.Status, init.StatusText);
        response.Headers = HeadersImpl.Make(dom, "response");
        if (init.HasHeaders)
            HeadersImpl.Fill(response.Headers, init.Headers);
        if (body is (byte[] bytes, string type))
        {
            if (IsNullBodyStatus(response.Status) && bytes != null)
                throw JsException.TypeError("Failed to construct 'Response': Response with null body status cannot have body.");
            response.Body = bytes;
            if (type != null && !response.Headers.Has("content-type"))
                response.Headers.List.Add(new KeyValuePair<string, string>("Content-Type", type));
        }
        return response;
    }

    public static ResponseNative Construct(DomRealm dom, Union_ReadableStream_or_Blob_or_BufferSource_or_FormData_or_URLSearchParams_or_USVString_Nullable body, Dict_ResponseInit init)
    {
        JsValue given = body.Which < 0 ? JsValue.Null : Union_ReadableStream_or_Blob_or_BufferSource_or_FormData_or_URLSearchParams_or_USVString_Nullable.ToJs(dom, body);
        if (BodyImpl.ExtractStream(given) is { } stream)
        {
            ResponseNative streamed = Initialize(dom, new ResponseNative(), init, (null, null));
            streamed.Stream = stream;
            return streamed;
        }
        return Initialize(dom, new ResponseNative(), init, given.IsNullish ? null : BodyImpl.Extract(dom, given));
    }

    public static ResponseNative static_error(DomRealm dom)
    {
        ResponseNative response = Host.Make(dom, new ResponseNative { Type = "error", Status = 0 }, InterfaceIds.Response);
        response.Headers = HeadersImpl.Make(dom, "immutable");
        return response;
    }

    public static ResponseNative static_redirect(DomRealm dom, string url, ushort status)
    {
        WebUrl parsed = FetchUrls.Parse(dom, url, "execute 'redirect' on 'Response'");
        if (status is not (301 or 302 or 303 or 307 or 308))
            throw JsException.RangeError("Failed to execute 'redirect' on 'Response': Invalid status code");
        ResponseNative response = Host.Make(dom, new ResponseNative { Status = status }, InterfaceIds.Response);
        response.Headers = HeadersImpl.Make(dom, "immutable", [new KeyValuePair<string, string>("Location", parsed.Href)]);
        return response;
    }

    public static ResponseNative static_json(DomRealm dom, JsValue data, Dict_ResponseInit init)
    {
        var json = (JsObject)dom.Global.Get("JSON").O;
        JsValue text = ((JsFunction)json.Get("stringify").O).Call1(new JsValue(json), data);
        if (text.IsUndefined)
            throw JsException.TypeError("Failed to execute 'json' on 'Response': The data is not JSON serializable.");
        ResponseNative response = Host.Make(dom, new ResponseNative(), InterfaceIds.Response);
        Initialize(dom, response, init, (System.Text.Encoding.UTF8.GetBytes(Conversions.ToString(text)), "application/json"));
        return response;
    }

    public static string get_type(DomRealm dom, ResponseNative self) => self.Type;
    public static string get_url(DomRealm dom, ResponseNative self) => self.Url;
    public static bool get_redirected(DomRealm dom, ResponseNative self) => self.Redirected;
    public static ushort get_status(DomRealm dom, ResponseNative self) => self.Status;
    public static bool get_ok(DomRealm dom, ResponseNative self) => self.Status is >= 200 and <= 299;
    public static string get_statusText(DomRealm dom, ResponseNative self) => self.StatusText;
    public static HeadersNative get_headers(DomRealm dom, ResponseNative self) => self.Headers;

    public static ResponseNative clone(DomRealm dom, ResponseNative self)
    {
        if (self.Used)
            throw JsException.TypeError("Failed to execute 'clone' on 'Response': Response body is already used.");
        ResponseNative copy = Host.Make(dom, new ResponseNative { Type = self.Type, Url = self.Url, Redirected = self.Redirected, Status = self.Status, StatusText = self.StatusText, Body = self.Body }, InterfaceIds.Response);
        if (self.Stream != null && self.Body == null)
        {
            ReadableStreamNative[] branches = ReadableStreamImpl.tee(dom, self.Stream);
            (self.Stream, copy.Stream) = (branches[0], branches[1]);
        }
        copy.Headers = HeadersImpl.Make(dom, self.Headers.Guard, self.Headers.List);
        return copy;
    }

    /// <summary>A response from the network as script sees it: basic (no CORS filtering yet), its headers immutable.</summary>
    internal static ResponseNative FromNetwork(DomRealm dom, FetchResponse response)
    {
        ResponseNative r = Host.Make(dom, new ResponseNative
        {
            Type = "basic", Url = WebUrl.Parse(response.Url.AbsoluteUri)?.Serialize(excludeFragment: true) ?? response.Url.AbsoluteUri,
            Redirected = response.Redirected, Status = (ushort)response.Status, StatusText = response.StatusText,
            Body = IsNullBodyStatus(response.Status) ? null : response.Body,
        }, InterfaceIds.Response);
        r.Headers = HeadersImpl.Make(dom, "immutable", response.Headers.Where(h => !h.Key.Equals("set-cookie", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("set-cookie2", StringComparison.OrdinalIgnoreCase)));
        return r;
    }
}

/// <summary>
/// The data: URL processor (Fetch §4.2.2, "scheme fetch"), done here for every host: the media type and the body, the
/// body percent-decoded and, with <c>;base64</c>, forgiving-base64 decoded; null for a URL it refuses.
/// </summary>
internal static class DataUrls
{
    public static FetchResponse Process(Uri url)
    {
        WebUrl parsed = WebUrl.Parse(url.AbsoluteUri);
        if (parsed == null || parsed.Scheme != "data")
            return null;
        string input = parsed.Serialize(excludeFragment: true)["data:".Length..];
        int comma = input.IndexOf(',');
        if (comma < 0)
            return null;
        string mime = input[..comma].Trim(' ', '\t', '\n', '\f', '\r');
        byte[] body = PercentEncoding.DecodeString(input[(comma + 1)..]);
        int semicolon = mime.LastIndexOf(';');
        if (semicolon >= 0 && mime[(semicolon + 1)..].Trim().Equals("base64", StringComparison.OrdinalIgnoreCase))
        {
            string text = new string(System.Text.Encoding.Latin1.GetString(body).Where(c => c is not (' ' or '\t' or '\n' or '\f' or '\r')).ToArray());
            if (text.Length % 4 == 0)
                text = text.EndsWith("==", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('=') ? text[..^1] : text;
            if (text.Length % 4 == 1 || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '+' or '/')))
                return null;
            text = text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=');
            body = Convert.FromBase64String(text);
            mime = mime[..semicolon].TrimEnd(' ');
        }
        if (mime.StartsWith(';'))
            mime = "text/plain" + mime;
        if (mime.Length == 0)
            mime = "text/plain;charset=US-ASCII";
        return new FetchResponse(url, 200, "OK", [new KeyValuePair<string, string>("Content-Type", mime)], body);
    }

    /// <summary>Whether a URL of <paramref name="scheme"/> is answered here, with no fetcher.</summary>
    public static bool IsLocal(string scheme) => scheme is "data" or "blob";

    /// <summary>A request through the page's fetcher, a data: or blob: URL answered here.</summary>
    public static Task<FetchResponse> Fetch(IFetcher fetcher, FetchRequest request, CancellationToken cancellation)
    {
        if (request.Url.Scheme == "data")
            return Process(request.Url) is { } response ? Task.FromResult(response) : Task.FromException<FetchResponse>(new IOException("not a valid data: URL"));
        if (request.Url.Scheme == "blob")
            return request.Method == "GET" && BlobUrls.Fetch(request.Url) is { } blob ? Task.FromResult(blob) : Task.FromException<FetchResponse>(new IOException("no blob at this blob: URL"));
        return fetcher?.FetchAsync(request, cancellation) ?? Task.FromException<FetchResponse>(new IOException("no fetcher"));
    }
}

/// <summary><c>fetch</c> (Fetch §5.6) through the page's <see cref="IFetcher"/>, the response read whole before the promise settles.</summary>
public static partial class WindowOrWorkerGlobalScopeImpl
{
    /// <summary>The global's origin, serialized (HTML §8.1.3.3): its document's, or a worker's script's.</summary>
    public static string get_origin(DomRealm dom, JsObject self) => dom.Host?.Origin ?? BlazorNative.Browser.Web.Url.WebUrl.Parse(Navigation.UrlOf(dom).AbsoluteUri)?.Origin ?? "null";

    /// <summary>A secure context (Secure Contexts §3.1, the URL's part only): https, wss, file, or a loopback host.</summary>
    public static bool get_isSecureContext(DomRealm dom, JsObject self)
    {
        Uri url = Navigation.UrlOf(dom);
        return url.Scheme is "https" or "wss" or "file" || url.IsLoopback || url.Host == "localhost" || url.Host.EndsWith(".localhost", StringComparison.Ordinal);
    }

    public static JsValue fetch(DomRealm dom, JsObject self, Union_Request_or_USVString input, Dict_RequestInit init)
    {
        PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
        RequestNative request = RequestImpl.Construct(dom, input, init);
        if (request.Signal.Aborted)
        {
            capability.Reject(request.Signal.Reason);
            return new JsValue(capability.Promise);
        }
        IFetcher fetcher = dom.Host?.Fetcher;
        if (request.Url.ToUri() is not { } url || fetcher == null && !DataUrls.IsLocal(request.Url.Scheme))
        {
            capability.Reject(JsException.TypeError("Failed to fetch").GetValue(dom.Realm));
            return new JsValue(capability.Promise);
        }
        var cancel = new CancellationTokenSource();
        bool settled = false;
        request.Signal.OnAbort.Add(() =>
        {
            if (settled)
                return;
            settled = true;
            cancel.Cancel();
            capability.Reject(request.Signal.Reason);
        });
        var outgoing = new FetchRequest(url)
        {
            Method = request.Method, Headers = [.. request.Headers.List], Body = request.Body, Mode = request.Mode, Credentials = request.Credentials,
            Cache = request.Cache, Redirect = request.Redirect, Client = Navigation.UrlOf(dom),
        };
        Task<FetchResponse> task = DataUrls.Fetch(fetcher, outgoing, cancel.Token);
        task.ContinueWith(t => dom.Host?.QueueTask(() =>
        {
            if (settled)
                return;
            settled = true;
            if (t.IsCompletedSuccessfully)
            {
                FetchResponse response = t.Result;
                if (request.Redirect == "error" && response.Redirected)
                    capability.Reject(JsException.TypeError("Failed to fetch: a redirect, and the redirect mode is 'error'").GetValue(dom.Realm));
                else
                    capability.Resolve(new JsValue(ResponseImpl.FromNetwork(dom, response).Wrapper));
            }
            else
                capability.Reject(JsException.TypeError("Failed to fetch").GetValue(dom.Realm));
        }), TaskScheduler.Default);
        return new JsValue(capability.Promise);
    }
}
