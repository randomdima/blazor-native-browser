# Status: Browser M1

**Browser M1** is the first milestone shared by three projects that sit side by side: this browser; [Blazor Native](../blazor-native/Status.md), the HTML and CSS engine it draws pages with; and [os.net](../os.net/common/Status.md), a .NET operating system that runs it as an app. It was gated on 2026-12-17 and tagged `browser-m1`.

## What M1 delivers

A web browser that loads real sites over HTTPS and runs their JavaScript, with no JavaScript VM. Each JS function is compiled to a .NET method (a `DynamicMethod`), and the runtime's JIT compiles it. The same assemblies run on a Linux development machine and on os.net's device, a Ryzen 7 255 mini PC.

- **JavaScript:** ES2025 compiled to IL. On os.net the engine's own tiers are off, because os.net's runtime tiers `DynamicMethod`s itself; os.net says so with the AppContext switch `BlazorNative.Browser.JavaScript.RuntimeTiersDynamicMethods` (Browser-Plan §4.3 item 8).
- **Web platform:** the DOM, events, forms, history, URL, `fetch` and XHR, encoding, storage, workers, messaging, mutation observers, custom elements and shadow DOM, each as far as its stage took it (Browser-Plan §7).
- **Network:** HTTPS with HTTP/2, Brotli, cookies, an in-memory HTTP cache.
- **The ten target sites shown** on both machines (table below), with clean consoles but for w3.org's own timeout.
- **Gated commit:** `a01ea4b`, built against Blazor Native `845fe7c`'s `0.1.0-dev` packages, with os.net at `3eacf7f`.

## How to run it

```sh
dotnet build BlazorNative.Browser.proj -t:Test                       # build, tree check, unit tests
dotnet run --project 3-browser/app/BlazorNative.Browser.App -c Release -- --Browser:Url=example.com
dotnet build BlazorNative.Browser.proj -t:Pack                       # the package os.net's image takes
```

On os.net, the browser runs from os.net's checkout: `osnet-remote reload --image=browser-device`, then `osnet-remote exec 'run browser --Browser:Url=URL --Seconds=N'`. Details are in [README.md](README.md) and os.net's `common/Build-And-Run.md`.

## Gate results (at `a01ea4b`, 2026-12-17)

| Gate | Result |
|---|---|
| `-t:Test` | 304 of 304 passed |
| `-t:Test262`, eager (the default) | 115,375 of 116,239 scenarios (99.3%), no baseline drop |
| `-t:Test262 -p:Test262Lazy=true` | 114,035 of 116,239 (98.1%), no drop |
| `-t:Test262 -p:Test262PromoteAt=1` | 115,375 of 116,239 (99.3%), no drop |
| `-t:Test262 -p:Test262CodeCache=before`, `=after` | 115,375 of 116,239 each, no drop |
| the same, each with `-p:Test262Lazy=true` | 114,035 of 116,239 each, no drop |
| `-t:Wpt`, 16 subsets | 21,306 of 32,811 subtests; nothing the baselines pass was lost; one `wp1` subtest newly passes |
| `-t:Sites` | GitHub shown, 0 engine errors |

No known flaky test failed, and the J15 test262 timeouts did not occur.

## The ten target sites

The device ran os.net `f271cd4` (M1's pin `3eacf7f` adds only os.net's Tech-Debt C43 fix, in its collector, after the device pass) on the `browser-device` image at 2560 × 1440 (ratio 2). The ten sites ran in one boot, the browser started and stopped once per site. **The device's link runs at 100 Mb/s** (a cable or switch fault, os.net Tech-Debt S90). The development machine ran the same build headless at 1280 × 800 under a load average of about 1. "Shown in" is the time from the request to the first render of the page.

| Site | Device: shown in | Development machine | Console errors on the device |
|---|---:|---:|---|
| example.com (HTTPS) | 756 ms | 370 ms | none |
| danluu.com | 715 ms | 614 ms | none |
| info.cern.ch (HTTP) | 309 ms | 283 ms | none |
| news.ycombinator.com | 1,696 ms | 1,538 ms | none |
| lite.cnn.com | 886 ms | 891 ms | none |
| en.wikipedia.org/wiki/HTML | 960 ms | 630 ms | none |
| www.w3.org | 1,385 ms | 735 ms | one, the page's own (`3000ms timeout exceeded`), on both machines |
| developer.mozilla.org (HTML) | 2,805 ms | 1,940 ms | none |
| github.com/dotnet/runtime | 9,160 ms | 6,903 ms (disk code cache warm) | none; no `Maximum call stack size exceeded` |
| npmjs.com | 1,553 ms (Cloudflare's "Just a moment..." page) | 3,146 ms (the real page) | none |

**Screenshots** were taken on the device and looked at:

- GitHub shows its header, tabs, the file list with commit messages, and the About column.
- Wikipedia shows its contents column, the issues box and the infobox.
- MDN shows its three columns and its ads.
- Hacker News shows its list.

**JsBench on the device:** `offline-assembler`, through `JsBench one`, averaged 829 ms per iteration (first 1,547 ms). At BR3 it took 3,004 ms (os.net R47's fix); the development machine took 1,151 ms then. `richards` averaged 70 ms (first 197–226 ms).

## Known gaps

These are in [Tech-Debt.md](Tech-Debt.md):

- **Speed:** GitHub is slow to settle on both machines, because of the JIT's work. Promotions are compiled off the page's thread since Jsfiddle-Plan JF6. Since JF7, functions with loops, generators and async functions start at tier 0 on the desktop, and hot loops leave for optimised code: GitHub is shown in 5.7–5.9 s there, from 8.0–8.5 s. A long top level is still one method (J36).
- **No code cache on os.net:** it cannot load its saved images there (J26; os.net E59).
- **On the device, only page loads have run:** clicks, typing and form posts have not run there (W8).
- **Script:**
  - errors carry no source location (W5);
  - a script that never returns holds the UI thread (W7, W27);
  - Intl is minimal (J20).
- **Web platform:** gaps stop where their stages took them (W15–W26, W30), and survey-found APIs are missing (W31).
- **Storage:** cookies, the cache and storage are not persisted (N3).
- **Security is deferred:** no CORS and no same-origin policy (Browser-Plan §5, W18).
- **npm serves the device a bot check** where it serves the development machine the real page; not looked into.
- **Known flaky tests:**
  - B6, B8, W14, W20 and J29;
  - J5, a `-t:Bench` stack overflow;
  - J15, test262 timeouts.
