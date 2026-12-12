# 2-web — the web platform

The web platform the browser's pages run on (layers: [Browser-Plan.md](../Browser-Plan.md) §4.4, §4.5): the network layer from NET1; a page's scripts and its event loop from WP1; the DOM bindings and the web APIs from WP2. It builds on the JavaScript engine below it and is portable .NET: nothing of os.net, and nothing of Blazor Native but where a slice binds to the engine's DOM.

| Slice | Holds |
| --- | --- |
| [scripting/](scripting/) | `BlazorNative.Browser.Web.Scripting` (Browser-Plan WP1): a document's scripts, `PageScripting` (`scripts/`: HTML's script processing over Blazor Native's parser, the realm per document), its event loop (`loop/`: tasks, timers, microtasks, animation frames; `EventLoopHost`, the UI thread or a thread of its own) and the window's hand-written first bindings (`window/`: timers, `console`, events, a small `document`; `ShellGlobal`, a global with no document). Its tests are in `common/tests/BlazorNative.Browser.Tests/web/scripting`, its web-platform-tests run by `common/tests/Wpt` |
| [network/](network/) | `BlazorNative.Browser.Web.Network` (Browser-Plan NET1): `WebNetwork`, every fetch over `HttpClient` (`http/`: requests and responses with their origins, redirects followed and reported, `file:` and `data:`); the cookie jar (`cookies/`, RFC 6265bis); the HTTP cache (`cache/`, RFC 9111). Its tests are in `common/tests/BlazorNative.Browser.Tests/web/network`, against Kestrel on loopback |
