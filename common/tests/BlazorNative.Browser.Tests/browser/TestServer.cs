using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BlazorNative.Browser.Tests.Browser;

/// <summary>An HTTP server on loopback serving fixed files, for the loader and the app's tests (no internet in tests).</summary>
public sealed class TestServer : IDisposable
{
    private readonly HttpListener _listener = new HttpListener();
    private readonly Dictionary<string, (string Type, byte[] Body, int Status)> _files = new Dictionary<string, (string, byte[], int)>(StringComparer.Ordinal);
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

    public TestServer Add(string path, string type, string body, int status = 200) => Add(path, type, Encoding.UTF8.GetBytes(body), status);

    public TestServer Add(string path, string type, byte[] body, int status = 200)
    {
        lock (_files)
            _files["/" + path.TrimStart('/')] = (type, body, status);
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
            string path = context.Request.Url!.AbsolutePath;
            lock (_requests)
                _requests.Add(path);
            (string Type, byte[] Body, int Status) file;
            bool found;
            lock (_files)
                found = _files.TryGetValue(path, out file);
            if (!found)
                file = ("text/plain", Encoding.UTF8.GetBytes("not found"), 404);
            if (path.StartsWith("/redirect/", StringComparison.Ordinal))
            {
                context.Response.StatusCode = 302;
                context.Response.RedirectLocation = path["/redirect".Length..];
                context.Response.Close();
                continue;
            }
            context.Response.StatusCode = file.Status;
            context.Response.ContentType = file.Type;
            context.Response.ContentLength64 = file.Body.Length;
            await context.Response.OutputStream.WriteAsync(file.Body);
            context.Response.Close();
        }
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
