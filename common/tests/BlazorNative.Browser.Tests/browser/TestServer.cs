using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BlazorNative.Browser.Tests.Browser;

/// <summary>An HTTP server on loopback serving fixed files, for the loader and the app's tests (no internet in tests).</summary>
public sealed class TestServer : IDisposable
{
    private readonly HttpListener _listener = new HttpListener();
    private readonly Dictionary<string, File> _files = new Dictionary<string, File>(StringComparer.Ordinal);

    /// <summary>A file served: its type, body and status, headers of its own, and how long the server waits before answering.</summary>
    private sealed record File(string Type, byte[] Body, int Status, (string Name, string Value)[] Headers, int DelayMilliseconds);
    private readonly List<string> _requests = new List<string>();

    public TestServer()
    {
        int port = FreePort();
        Root = new Uri($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add(Root.AbsoluteUri);
        _listener.Start();
        _ = ServeAsync();
    }

    public Uri Root { get; }

    public Uri this[string path] => new Uri(Root, path);

    /// <summary>The paths requested, in order.</summary>
    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_requests)
                return [.. _requests];
        }
    }

    public TestServer Add(string path, string type, string body, int status = 200, int delayMilliseconds = 0, params (string Name, string Value)[] headers)
        => Add(path, type, Encoding.UTF8.GetBytes(body), status, delayMilliseconds, headers);

    public TestServer Add(string path, string type, byte[] body, int status = 200, int delayMilliseconds = 0, params (string Name, string Value)[] headers)
    {
        lock (_files)
            _files["/" + path.TrimStart('/')] = new File(type, body, status, headers, delayMilliseconds);
        return this;
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
            _ = Task.Run(() => AnswerAsync(context));
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        string path = context.Request.Url!.AbsolutePath;
        lock (_requests)
            _requests.Add(path);
        File file;
        lock (_files)
            file = _files.GetValueOrDefault(path) ?? new File("text/plain", Encoding.UTF8.GetBytes("not found"), 404, [], 0);
        try
        {
            if (path.StartsWith("/redirect/", StringComparison.Ordinal))
            {
                context.Response.StatusCode = 302;
                context.Response.RedirectLocation = path["/redirect".Length..];
                context.Response.Close();
                return;
            }
            if (path == "/echo-cookie")
            {
                // The request's Cookie header, as the server saw it (Browser-Plan WP5's document.cookie).
                byte[] cookie = Encoding.UTF8.GetBytes(context.Request.Headers["Cookie"] ?? "none");
                context.Response.ContentType = "text/plain";
                await context.Response.OutputStream.WriteAsync(cookie);
                context.Response.Close();
                return;
            }
            if (path == "/echo")
            {
                await EchoAsync(context);
                return;
            }
            if (file.DelayMilliseconds > 0)
                await Task.Delay(file.DelayMilliseconds);
            context.Response.StatusCode = file.Status;
            context.Response.ContentType = file.Type;
            foreach ((string name, string value) in file.Headers)
                context.Response.AddHeader(name, value);
            context.Response.ContentLength64 = file.Body.Length;
            await context.Response.OutputStream.WriteAsync(file.Body);
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException)
        {
        }
    }

    /// <summary>
    /// <c>/echo</c>: a page showing the request's method, query, media type and body, as a form's target would (its
    /// script logs them as <c>echo: …</c>).
    /// </summary>
    private static async Task EchoAsync(HttpListenerContext context)
    {
        using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
        string body = await reader.ReadToEndAsync();
        static string Escape(string s) => WebUtility.HtmlEncode(s ?? "");
        string page = $$"""
            <!DOCTYPE html><html><head><title>Echo {{context.Request.HttpMethod}}</title>
            <style>body { font-family: sans-serif; margin: 20px; } pre { background: #ddf4ff; padding: 8px; }</style></head>
            <body><h1>{{context.Request.HttpMethod}} {{Escape(context.Request.Url!.PathAndQuery)}}</h1>
            <p id=type>{{Escape(context.Request.ContentType)}}</p><pre id=body>{{Escape(body)}}</pre>
            <script>console.log('echo: ' + document.title + ' | ' + location.search + ' | ' + document.getElementById('type').textContent + ' | ' + document.getElementById('body').textContent);</script>
            </body></html>
            """;
        byte[] bytes = Encoding.UTF8.GetBytes(page);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    public void Dispose() => _listener.Close();
}
