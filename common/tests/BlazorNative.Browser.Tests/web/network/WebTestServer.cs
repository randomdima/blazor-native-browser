using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BlazorNative.Browser.Tests.Web.Network;

/// <summary>
/// Kestrel on loopback for the network layer's tests (no internet in tests): plain HTTP, or HTTPS with a certificate
/// for <c>localhost</c> and 127.0.0.1 issued by a CA made for the test run (<see cref="TestCertificates"/>). Each
/// request is logged with the client's port, which tells connections apart.
/// </summary>
public sealed class WebTestServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<(string Path, int ClientPort, IHeaderDictionary Headers)> _log = new();

    private WebTestServer(WebApplication app, Uri root) => (_app, Root) = (app, root);

    public Uri Root { get; }

    public Uri this[string path] => new Uri(Root, path);

    /// <summary>The requests served, in order: the path with its query, the client's port and the request's headers.</summary>
    public (string Path, int ClientPort, IHeaderDictionary Headers)[] Requests => [.. _log];

    public string[] Paths => [.. _log.Select(r => r.Path)];

    public static async Task<WebTestServer> StartAsync(RequestDelegate handler, bool https = false, string host = "127.0.0.1")
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen =>
        {
            if (https)
                listen.UseHttps(TestCertificates.Server);
        }));
        WebApplication app = builder.Build();
        WebTestServer server = null;
        app.Run(async context =>
        {
            server!._log.Enqueue((context.Request.Path + context.Request.QueryString, context.Connection.RemotePort, new HeaderDictionary(context.Request.Headers.ToDictionary())));   // Kestrel reuses its own
            await handler(context);
        });
        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var root = new UriBuilder(address) { Host = host, Path = "/" }.Uri;
        server = new WebTestServer(app, root);
        return server;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

/// <summary>A CA made once per test run, and a server certificate it issued for <c>localhost</c> and 127.0.0.1; the CA is what a test's network trusts.</summary>
public static class TestCertificates
{
    private static readonly Lazy<(X509Certificate2 Ca, X509Certificate2 Server)> Made = new(Make);

    public static X509Certificate2 Ca => Made.Value.Ca;

    public static X509Certificate2 Server => Made.Value.Server;

    private static (X509Certificate2, X509Certificate2) Make()
    {
        using RSA caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=Browser Tests CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        X509Certificate2 ca = caRequest.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));

        using RSA serverKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        byte[] serial = RandomNumberGenerator.GetBytes(12);
        using X509Certificate2 issued = request.Create(ca, now.AddDays(-1), now.AddDays(29), serial);
        X509Certificate2 server = X509CertificateLoader.LoadPkcs12(issued.CopyWithPrivateKey(serverKey).Export(X509ContentType.Pkcs12), null);
        return (X509CertificateLoader.LoadCertificate(ca.RawData), server);
    }
}
