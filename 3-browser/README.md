# 3-browser — the browser app

The browser as a Blazor Native app: its toolbar and pages in Razor, a page's document shown by the engine in a frame. It builds on the layers below (layers: [Browser-Plan.md](../Browser-Plan.md) §4.5) and on Blazor Native's packages.

| Slice | Holds |
| --- | --- |
| [app/](app/) | `BlazorNative.Browser.App` (`browser`): the toolbar (back, reload, the address, the settings menu), the content frame, the error page, the history; the loader over the network layer (`Model/NetworkPageLoader.cs`), a page's resources as the engine's asynchronous port (`Native/PageResources.cs`) and the seam the JavaScript engine plugs into (`Native/IPageScripts.cs`; the engine's scripts per page through it, `Native/PageScripts.cs`, from WP1) |

The app keeps to Blazor Native's hosting-model contract (its Hosting-Model-Plan §2): `Components/` and `Model/` name nothing of the engine, only `Native/` does, the startup and the content areas (`NativeContentAreas`, one `NativeContentArea` per tab). How to run it: [README.md](../README.md), "Running the browser".
