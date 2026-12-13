using System.Text;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Url;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>An XMLHttpRequest or its <c>upload</c> object: an event target with the progress handlers (XHR §3.1).</summary>
public class XhrTargetNative : DomNative
{
}

/// <summary>
/// An <c>XMLHttpRequest</c> (XHR §3) through the page's <see cref="IFetcher"/>: asynchronous requests settle as tasks with
/// their events; a synchronous one blocks the thread until the response is in. Text, JSON and empty response types; the
/// binary ones (ArrayBuffer, Blob) since WP4b; <c>document</c> is not supported.
/// </summary>
public sealed class XhrNative : XhrTargetNative
{
    public ushort ReadyState;
    public string Method = "GET";
    public WebUrl Url;
    public bool Async = true, Send, UploadComplete, Timedout, WithCredentials, UploadListener;
    public readonly List<KeyValuePair<string, string>> RequestHeaders = new List<KeyValuePair<string, string>>();
    public FetchResponse Response;
    public bool NetworkError;
    public string ResponseType = "";
    public string OverrideMime;
    public uint Timeout;
    public XhrTargetNative Upload;
    public CancellationTokenSource Cancel;

    /// <summary>Which send() the current settlement belongs to: an open() or abort() since makes it stale.</summary>
    public int Generation;
    public JsValue JsonResponse = JsValue.Undefined;
    public bool JsonParsed;
}

public sealed class ProgressEventNative : EventNative
{
    public bool LengthComputable;
    public double Loaded, Total;
}

public static class ProgressEventImpl
{
    public static ProgressEventNative Construct(DomRealm dom, string type, Dict_ProgressEventInit init)
    {
        ProgressEventNative e = EventImpl.Init(new ProgressEventNative(), type, init);
        (e.LengthComputable, e.Loaded, e.Total) = (init.LengthComputable, init.Loaded, init.Total);
        return e;
    }

    public static bool get_lengthComputable(DomRealm dom, ProgressEventNative self) => self.LengthComputable;
    public static double get_loaded(DomRealm dom, ProgressEventNative self) => self.Loaded;
    public static double get_total(DomRealm dom, ProgressEventNative self) => self.Total;
}

public static class XMLHttpRequestImpl
{
    public static XhrNative Construct(DomRealm dom) => new XhrNative();

    private static void Fire(DomRealm dom, DomNative target, string type) => EventTargetImpl.Dispatch(dom, target.Wrapper, EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, type));

    private static void Progress(DomRealm dom, DomNative target, string type, long loaded, long total)
    {
        ProgressEventNative e = EventImpl.Make(dom, new ProgressEventNative(), InterfaceIds.ProgressEvent, type);
        (e.LengthComputable, e.Loaded, e.Total) = (total > 0, loaded, Math.Max(0, total));
        EventTargetImpl.Dispatch(dom, target.Wrapper, e);
    }

    private static void SetState(DomRealm dom, XhrNative self, ushort state)
    {
        self.ReadyState = state;
        Fire(dom, self, "readystatechange");
    }

    public static ushort get_readyState(DomRealm dom, XhrNative self) => self.ReadyState;

    public static void open(DomRealm dom, XhrNative self, string method, string url) => open(dom, self, method, url, true, null, null);

    /// <summary>open (§3.5.1): the method checked and normalized, the URL parsed against the page's base, the state reset.</summary>
    public static void open(DomRealm dom, XhrNative self, string method, string url, bool async, string username, string password)
    {
        if (!HeadersImpl.IsToken(method))
            throw DomError.Syntax(dom, $"'{method}' is not a valid HTTP method.");
        if (method.ToUpperInvariant() is "CONNECT" or "TRACE" or "TRACK")
            throw DomError.Security(dom, $"'{method}' HTTP method is unsupported.");
        string upper = method.ToUpperInvariant();
        method = upper is "DELETE" or "GET" or "HEAD" or "OPTIONS" or "POST" or "PUT" ? upper : method;
        WebUrl parsed = WebUrl.Parse(url, FetchUrls.Base(dom)) ?? throw DomError.Syntax(dom, $"'{url}' is not a valid URL.");
        if (username != null)
            parsed.SetUsername(username);
        if (password != null)
            parsed.SetPassword(password);
        if (!async && self.ResponseType != "" && Navigation.Page(dom) != null)
            throw DomError.InvalidState(dom, "Synchronous requests from a document must not set a response type.");
        self.Cancel?.Cancel();
        self.Generation++;
        (self.Method, self.Url, self.Async, self.Send, self.UploadListener, self.Response, self.NetworkError, self.JsonParsed) = (method, parsed, async, false, false, null, false, false);
        self.RequestHeaders.Clear();
        if (self.ReadyState != 1)
            SetState(dom, self, 1);
    }

    public static void setRequestHeader(DomRealm dom, XhrNative self, string name, string value)
    {
        if (self.ReadyState != 1 || self.Send)
            throw DomError.InvalidState(dom, "The object's state must be OPENED.");
        value = value.Trim(' ', '\t', '\n', '\r');
        if (!HeadersImpl.IsToken(name))
            throw DomError.Syntax(dom, $"'{name}' is not a valid HTTP header field name.");
        if (value.IndexOfAny(['\0', '\r', '\n']) >= 0)
            throw DomError.Syntax(dom, $"'{value}' is not a valid HTTP header field value.");
        if (HeadersImpl.IsForbiddenRequestHeader(name, value))
            return;
        int at = self.RequestHeaders.FindIndex(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
            self.RequestHeaders[at] = new KeyValuePair<string, string>(self.RequestHeaders[at].Key, self.RequestHeaders[at].Value + ", " + value);
        else
            self.RequestHeaders.Add(new KeyValuePair<string, string>(name, value));
    }

    public static uint get_timeout(DomRealm dom, XhrNative self) => self.Timeout;

    public static void set_timeout(DomRealm dom, XhrNative self, uint value)
    {
        if (!self.Async && self.ReadyState == 1 && Navigation.Page(dom) != null)
            throw DomError.InvalidAccess(dom, "Timeouts cannot be set for synchronous requests made from a document.");
        self.Timeout = value;
    }

    public static bool get_withCredentials(DomRealm dom, XhrNative self) => self.WithCredentials;

    public static void set_withCredentials(DomRealm dom, XhrNative self, bool value)
    {
        if (self.ReadyState is not (0 or 1) || self.Send)
            throw DomError.InvalidState(dom, "The value may only be set while the object's state is UNSENT or OPENED.");
        self.WithCredentials = value;
    }

    public static XhrTargetNative get_upload(DomRealm dom, XhrNative self) => self.Upload ??= Host.Make(dom, new XhrTargetNative(), InterfaceIds.XMLHttpRequestUpload);

    /// <summary>send (§3.5.6): the body extracted, then the request made through the page's fetcher, synchronously or as tasks.</summary>
    public static void send(DomRealm dom, XhrNative self, Union_Document_or_Blob_or_BufferSource_or_FormData_or_URLSearchParams_or_USVString_Nullable body)
    {
        if (self.ReadyState != 1 || self.Send)
            throw DomError.InvalidState(dom, "The object's state must be OPENED.");
        byte[] content = null;
        string type = null;
        if (self.Method is not ("GET" or "HEAD") && body.Which >= 0)
        {
            (content, type) = body.Which == 0
                ? (Encoding.UTF8.GetBytes(body.V0.DocumentElement is { } root ? BlazorNative.Html.HtmlSerializer.Serialize(root) : ""), "text/html;charset=UTF-8")
                : BodyImpl.Extract(dom, Union_Document_or_Blob_or_BufferSource_or_FormData_or_URLSearchParams_or_USVString_Nullable.ToJs(dom, body));
            int ct = self.RequestHeaders.FindIndex(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase));
            if (ct < 0 && type != null)
                self.RequestHeaders.Add(new KeyValuePair<string, string>("Content-Type", type));
            else if (ct >= 0 && body.Which == 5 && self.RequestHeaders[ct].Value.Contains("charset=", StringComparison.OrdinalIgnoreCase))
                self.RequestHeaders[ct] = new KeyValuePair<string, string>(self.RequestHeaders[ct].Key, System.Text.RegularExpressions.Regex.Replace(self.RequestHeaders[ct].Value, "charset=[^;]*", "charset=UTF-8", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        }
        self.UploadComplete = content == null;
        self.Timedout = false;
        self.Send = true;
        IFetcher fetcher = dom.Host?.Fetcher;
        Uri url = self.Url.ToUri();
        var request = new FetchRequest(url ?? new Uri("about:blank"))
        {
            Method = self.Method, Headers = [.. self.RequestHeaders], Body = content, Mode = "cors", Credentials = self.WithCredentials ? "include" : "same-origin", Client = Navigation.UrlOf(dom),
        };
        int generation = self.Generation;
        self.Cancel = self.Timeout > 0 ? new CancellationTokenSource(TimeSpan.FromMilliseconds(self.Timeout)) : new CancellationTokenSource();
        CancellationToken token = self.Cancel.Token;
        Task<FetchResponse> task = url == null ? Task.FromException<FetchResponse>(new IOException("not a URL")) : DataUrls.Fetch(fetcher, request, token);
        if (!self.Async)
        {
            try
            {
                task.Wait();
            }
            catch (AggregateException)
            {
            }
            Settle(dom, self, task, timedOut: token.IsCancellationRequested && self.Timeout > 0, sync: true);
            return;
        }
        Progress(dom, self, "loadstart", 0, 0);
        if (self.Upload != null && !self.UploadComplete)
            Progress(dom, self.Upload, "loadstart", 0, content.Length);
        task.ContinueWith(t => dom.Host?.QueueTask(() =>
        {
            if (self.Generation == generation && self.Send)
                Settle(dom, self, t, timedOut: token.IsCancellationRequested && self.Timeout > 0, sync: false);
        }), TaskScheduler.Default);
    }

    /// <summary>The response's end (§3.5.6, "process response end of body"), or the request error steps.</summary>
    private static void Settle(DomRealm dom, XhrNative self, Task<FetchResponse> task, bool timedOut, bool sync)
    {
        if (!task.IsCompletedSuccessfully)
        {
            RequestError(dom, self, timedOut ? "timeout" : "error", sync);
            return;
        }
        self.Response = task.Result;
        long length = self.Response.Body?.Length ?? 0;
        if (!sync && self.Upload != null && !self.UploadComplete)
        {
            self.UploadComplete = true;
            long sent = self.Response.Body == null ? 0 : 0;
            Progress(dom, self.Upload, "progress", sent, sent);
            Progress(dom, self.Upload, "load", sent, sent);
            Progress(dom, self.Upload, "loadend", sent, sent);
        }
        self.UploadComplete = true;
        if (!sync)
        {
            SetState(dom, self, 2);
            if (self.ReadyState != 2)
                return;
            SetState(dom, self, 3);
            Progress(dom, self, "progress", length, length);
        }
        self.Send = false;
        SetState(dom, self, 4);
        Progress(dom, self, "load", length, length);
        Progress(dom, self, "loadend", length, length);
    }

    /// <summary>"Request error steps" (§3.5.6): DONE, then the error's event; a synchronous request throws instead.</summary>
    private static void RequestError(DomRealm dom, XhrNative self, string kind, bool sync)
    {
        (self.ReadyState, self.Send, self.Response, self.NetworkError) = (4, false, null, true);
        if (sync)
            throw kind == "timeout" ? DomError.Make(dom, "TimeoutError", "The request timed out.") : DomError.Make(dom, "NetworkError", "A network error occurred.");
        Fire(dom, self, "readystatechange");
        if (self.Upload != null && !self.UploadComplete)
        {
            self.UploadComplete = true;
            Progress(dom, self.Upload, kind, 0, 0);
            Progress(dom, self.Upload, "loadend", 0, 0);
        }
        Progress(dom, self, kind, 0, 0);
        Progress(dom, self, "loadend", 0, 0);
    }

    /// <summary>abort (§3.5.8): the request ended as aborted, then UNSENT without an event.</summary>
    public static void abort(DomRealm dom, XhrNative self)
    {
        self.Cancel?.Cancel();
        self.Generation++;
        if (self.ReadyState is 1 && self.Send || self.ReadyState is 2 or 3)
            RequestError(dom, self, "abort", sync: false);
        if (self.ReadyState == 4)
        {
            (self.ReadyState, self.Response) = (0, null);
        }
    }

    public static string get_responseURL(DomRealm dom, XhrNative self) => self.Response == null ? "" : WebUrl.Parse(self.Response.Url.AbsoluteUri)?.Serialize(excludeFragment: true) ?? "";
    public static ushort get_status(DomRealm dom, XhrNative self) => self.Response == null ? (ushort)0 : (ushort)self.Response.Status;
    public static string get_statusText(DomRealm dom, XhrNative self) => self.Response?.StatusText ?? "";

    public static string getResponseHeader(DomRealm dom, XhrNative self, string name)
    {
        if (self.Response == null || IsHiddenHeader(name))
            return null;
        string[] values = [.. self.Response.Headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value)];
        return values.Length == 0 ? null : string.Join(", ", values);
    }

    private static bool IsHiddenHeader(string name) => name.Equals("set-cookie", StringComparison.OrdinalIgnoreCase) || name.Equals("set-cookie2", StringComparison.OrdinalIgnoreCase);

    /// <summary>getAllResponseHeaders (§3.6.6): names lowercased, sorted and combined, CRLF after each.</summary>
    public static string getAllResponseHeaders(DomRealm dom, XhrNative self)
    {
        if (self.Response == null)
            return "";
        var output = new StringBuilder();
        foreach (IGrouping<string, KeyValuePair<string, string>> group in self.Response.Headers.Where(h => !IsHiddenHeader(h.Key)).GroupBy(h => h.Key.ToLowerInvariant()).OrderBy(g => g.Key.ToUpperInvariant(), StringComparer.Ordinal))
            output.Append(group.Key).Append(": ").Append(string.Join(", ", group.Select(h => h.Value))).Append("\r\n");
        return output.ToString();
    }

    public static void overrideMimeType(DomRealm dom, XhrNative self, string mime)
    {
        if (self.ReadyState is 3 or 4)
            throw DomError.InvalidState(dom, "The object's state must not be LOADING or DONE.");
        self.OverrideMime = mime;
    }

    public static string get_responseType(DomRealm dom, XhrNative self) => self.ResponseType;

    public static void set_responseType(DomRealm dom, XhrNative self, string value)
    {
        if (self.ReadyState is 3 or 4)
            throw DomError.InvalidState(dom, "The response type cannot be set if the object's state is LOADING or DONE.");
        if (!self.Async && self.ReadyState == 1 && Navigation.Page(dom) != null)
            throw DomError.InvalidAccess(dom, "The response type cannot be changed for synchronous requests made from a document.");
        if (value == "document")
            return;
        self.ResponseType = value;
    }

    /// <summary>The text response (§3.6.9): the body decoded by the override MIME type's charset, else the response's, else UTF-8; a BOM wins.</summary>
    private static string Text(XhrNative self)
    {
        if (self.Response?.Body is not { } body)
            return "";
        string type = self.OverrideMime ?? self.Response.Headers.FirstOrDefault(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value ?? "";
        return TextDecoderImpl.DecodeAll(body, TextEncodings.Find(Charset(type)) ?? TextEncodings.Utf8);
    }

    private static string Charset(string type)
    {
        int at = type.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : type[(at + 8)..].Split(';')[0].Trim().Trim('"');
    }

    public static JsValue get_response(DomRealm dom, XhrNative self)
    {
        if (self.ResponseType is "" or "text")
            return new JsValue((object)(self.ReadyState is 3 or 4 ? Text(self) : ""));
        if (self.ReadyState != 4 || self.Response == null)
            return JsValue.Null;
        if (!self.JsonParsed && self.ResponseType is "arraybuffer" or "blob")
        {
            self.JsonParsed = true;
            byte[] bytes = self.Response.Body ?? [];
            string type = self.OverrideMime ?? self.Response.Headers.FirstOrDefault(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value ?? "";
            self.JsonResponse = self.ResponseType == "arraybuffer" ? new JsValue(ArrayBufferObject.Create(dom.Realm, bytes.AsSpan())) : new JsValue(BlobImpl.Make(dom, bytes, type).Wrapper);
        }
        if (!self.JsonParsed)
        {
            self.JsonParsed = true;
            try
            {
                var json = (JsObject)dom.Global.Get("JSON").O;
                self.JsonResponse = ((JsFunction)json.Get("parse").O).Call1(new JsValue(json), new JsValue((object)Text(self)));
            }
            catch (JsException)
            {
                self.JsonResponse = JsValue.Null;
            }
        }
        return self.JsonResponse;
    }

    public static string get_responseText(DomRealm dom, XhrNative self)
    {
        if (self.ResponseType is not ("" or "text"))
            throw DomError.InvalidState(dom, "The value is only accessible if the object's 'responseType' is '' or 'text'.");
        return self.ReadyState is 3 or 4 ? Text(self) : "";
    }

    public static Document get_responseXML(DomRealm dom, XhrNative self)
    {
        if (self.ResponseType is not ("" or "document"))
            throw DomError.InvalidState(dom, "The value is only accessible if the object's 'responseType' is '' or 'document'.");
        return null;
    }
}
