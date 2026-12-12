# Blazor Native Browser — Tech debt

Open defects, cleanups and simplifications. Each item says where the problem is, what is wrong, the intended fix, its size (S/M/L) and the phase that closes it: a stage of [Browser-Plan.md](Browser-Plan.md) §7 (SP0–SP4, B0, JS1–JS9, WP1–WP5, NET0–NET2, BR0–BR3), **Later**, or **Any** (independent; take it whenever convenient).

Remove an item when it is fixed: git history keeps the record. IDs are stable, a letter for the area and a number never reused: **J** the JavaScript compiler and runtime, **W** the web platform, **N** the network layer, **B** the browser app, **C** the build, tests and layout. A reference such as `Tech-Debt J4` finds its row here. Rows stay in ID order.

What the browser waits for in Blazor Native or os.net is not an item here: it is listed in Browser-Plan §4.2 and §4.3, and tracked in those projects' registers.

- **A fix cites its evidence:** the faulting site, a reproducer, or a test that failed before the fix and passes after it. A plausible cause without one is a lead, and the item stays open.
- **An item whose root cause is unknown stays open.** Not recurring is not a fix.
  - It closes when the cause is found, or by a recorded decision to stop chasing it that says what would reopen it.
  - Until then it keeps its trap: what to record on the next occurrence.
- **Never run.** Code written for a target it has never run on (os.net in QEMU, the device) has an item. The item says "never run" and what was checked instead ([CLAUDE.md](CLAUDE.md), "Verified on target").
- **Every bug found goes in,** however small, with where it was seen.

| ID | Where | Problem | Fix | Size | Phase |
|---|---|---|---|---|---|
| B1 | `3-browser/app/BlazorNative.Browser.App/Native/PageResources.cs` | Blazor Native's resource port is synchronous (Browser-Requirements WR11): what BR0 does not fetch before showing a page (background images, images and sheets a later change adds, a nested frame's document) is fetched when the engine asks, blocking that thread, the UI thread at worst, for a whole request; a failed fetch is remembered for the page's life | The engine's asynchronous port (WR11, WR12) over NET1's network layer; until then extend the prefetch only if a page shows the stall | M | NET1 |
| B2 | `3-browser/app/BlazorNative.Browser.App/Native/NativeContentArea.cs` | Run as a view of another app's page (os.net's desktop tab), the browser cannot show pages: a view renders into a mirrored document whose frames the host resolves, so `Show` reports it on the error page (Browser-Plan §4.2, "content frames in a view"). Never run as a view; checked by reading `BlazorNativeHost.StartMirrored` and `MirrorViews` | Blazor Native lets a guest supply its frames' documents to the host; then the browser's resolver serves both ways | M | BR1 |
| B3 | `3-browser/app/BlazorNative.Browser.App/Model/Browser.cs` | The history keeps URLs only, and `Uri` equality ignores the fragment, so a link to another fragment of the shown page scrolls without an entry, and Back does not return to the previous fragment; no forward button | WP3's history (entries with state, scroll positions, fragments); forward with BR1 | S | WP3 |
| C1 | `common/tests/Test262`, `common/build/Test262.targets` | The runner reports pass rates but keeps no baseline: a drop in a feature's rate (CLAUDE.md, Gates) is found only by comparing reports by hand | Keep the last accepted per-feature and per-directory rates in the repository; the `Test262` target fails when one drops and says which | S | JS1 |
| N1 | `3-browser/app/BlazorNative.Browser.App/Model/SimplePageLoader.cs` | Temporary until NET1: one `HttpClient` with no cookies, no cache (Reload and Back fetch again), no `Accept-Language`, gzip and deflate only, whole bodies before parsing, redirects followed without being reported, a 30 s timeout, no origins tracked (CLAUDE.md asks for them on every request) | NET1's network layer behind the same `IPageLoader` | M | NET1 |
