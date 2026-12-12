# 2-web — the web platform

The web platform the browser's pages run on (layers: [Browser-Plan.md](../Browser-Plan.md) §4.4, §4.5): the network layer from NET1; the event loop, the DOM bindings and the web APIs from WP1. It builds on the JavaScript engine below it and is portable .NET: nothing of os.net, and nothing of Blazor Native but where a slice binds to the engine's DOM.

| Slice | Holds |
| --- | --- |
| [network/](network/) | `BlazorNative.Browser.Web.Network` (Browser-Plan NET1): `WebNetwork`, every fetch over `HttpClient` (`http/`: requests and responses with their origins, redirects followed and reported, `file:` and `data:`); the cookie jar (`cookies/`, RFC 6265bis); the HTTP cache (`cache/`, RFC 9111). Its tests are in `common/tests/BlazorNative.Browser.Tests/web/network`, against Kestrel on loopback |
