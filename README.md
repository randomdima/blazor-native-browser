# Blazor Native Browser

A web browser built as a Blazor Native app. It loads real pages over HTTPS, shows them with Blazor Native's engine, and runs their JavaScript compiled to IL, with no JavaScript VM: each JS function becomes a .NET method that the runtime's JIT compiles and optimises like any other. It runs on a development machine (Linux, Wayland) and on os.net, from the same assemblies.

It is a project of its own beside Blazor Native (`../blazor-native`), whose engine it consumes as packages, and os.net (`../os.net`), which runs it as an app. This project holds the JavaScript compiler and runtime library, the web APIs, the network layer and the browser app; HTML and CSS are Blazor Native's.

## Trying it

On Linux with Wayland and a Vulkan driver, with the .NET 11 SDK, git and `glslc` (shaderc) installed. Blazor Native is checked out beside this repository and packed first: the browser consumes its engine as packages from `../blazor-native/build/packages`.

```sh
git clone https://github.com/randomdima/blazor-native.git
git clone https://github.com/randomdima/blazor-native-browser.git
dotnet build blazor-native/BlazorNative.proj -t:Pack
cd blazor-native-browser
dotnet run --project 3-browser/app/BlazorNative.Browser.App -c Release -- --Browser:Url=https://jsfiddle.net/
```

The first build also fetches webref's Web IDL and the Unicode data, so it needs the network once. More options, headless runs and running it on os.net: [Running the browser](#running-the-browser). What works and what does not: [Status.md](Status.md) and [Tech-Debt.md](Tech-Debt.md); playback of video and audio is not implemented yet.

## Docs

- [Browser-Plan.md](Browser-Plan.md): the plan, its options, decisions, stages and open questions.
- [CLAUDE.md](CLAUDE.md): how to work here (stages, gates, rules, where knowledge goes).
- [Tech-Debt.md](Tech-Debt.md): open defects, gaps and cleanups.
- [Engineering-Notes.md](Engineering-Notes.md): gotchas, tools and environment facts.
- [sites/](sites/): the target-site plans, each taking one site from "shows" to "works": [Jsfiddle-Plan.md](sites/Jsfiddle-Plan.md) (jsfiddle.net), [Speedometer-Plan.md](sites/Speedometer-Plan.md) (Speedometer 3.1), [Youtube-Plan.md](sites/Youtube-Plan.md) (YouTube up to playback).
- [docs/](docs/): the plans that span layers: [Memory-Plan.md](docs/Memory-Plan.md), the browser's own memory, measured per page against Chromium, and the stages that reduce it (ME0–ME18).
- [Status.md](Status.md): where it stands: the last milestone (M1), its gate results and the target sites on both machines.

## Layout

Layers that depend only on those below them, split into feature slices (Browser-Plan §4.5):

| Folder | Holds |
|---|---|
| [1-javascript/](1-javascript/) | The JavaScript engine: the runtime library and the regular expression engine (`common/`) and the compiler (`compiler/`) |
| [2-web/](2-web/) | The web platform: the network layer (`network/`, from NET1); a page's scripts (`scripting/`, from WP1: the event loop, timers, the script elements, the window's own members); the DOM's bindings generated from Web IDL (`common/`, from WP2) |
| [3-browser/](3-browser/) | The browser app (from BR0) |
| [common/](common/) | `build/` (the build's targets), `tools/` (the tree check), `tests/` (the unit tests, the test262 runner with its subsets and baselines, the web-platform-tests runner `Wpt` with its subsets and baselines, the benchmarks and their runner `JsBench`) |

The project-wide docs stay at the root, the plans that span layers go in `docs/`. Host code (tools, tests, runners) sits under a `tools/` or `tests/` folder and builds into `build/host/`; the rest into `build/bin/`.

## Building

What it needs: the .NET 11 SDK (pinned by `global.json`) and git; Blazor Native's packages, packed in its checkout beside this one (`dotnet build ../blazor-native/BlazorNative.proj -t:Pack`, into `../blazor-native/build/packages`, which `NuGet.config` names); `Test` also a Vulkan device (the browser's app tests run it headless); the network once, to fetch webref's Web IDL that the DOM bindings are generated from (`build/deps/webref`), the Unicode Character Database the regular expression engine's tables are generated from (`build/deps/ucd-VERSION`), and `Test262` and `Wpt` theirs; `Bench` also Node (optional: without it only the engine runs).

The build's root is `BlazorNative.Browser.proj`; its targets are in `common/build/`. `BlazorNative.Browser.slnx` beside it lists the projects for the IDE and for the build, so a command names the file: a bare `dotnet build` at the root fails with MSB1011. Package versions are in `Directory.Packages.props`.

| Command | Does |
|---|---|
| `dotnet build BlazorNative.Browser.proj` | Builds every project, in Release (`-c Debug` for Debug). |
| `dotnet build BlazorNative.Browser.proj -t:Test` | Builds, then the tree check (the docs' links, host code apart, the folder, layer and project rules) and `BlazorNative.Browser.Tests`; results in `build/test-results`. |
| `dotnet build BlazorNative.Browser.proj -t:Test262` | Fetches test262 at its pinned commit into `build/deps/test262` (once), then runs each stage's gate subset (`common/tests/test262-subsets`: `js1.txt`, the JS1 language subset, strict only; `js2.txt`, the JS2 built-ins' directories, `js3.txt`, the JS3 features' tests, `js4.txt`, the module tests, `js5.txt`, RegExp's, and `js7.txt`, all of `language/` and `annexB/`, sloppy and strict where a test is a script) in-process through the compiler (`compile` engine: a fresh realm per test, eager parse) and writes pass rates per directory and per feature to `build/test262/compile-SUBSET.md`, a summary on stdout. Fails when a directory's or feature's rate drops below a subset's stored baseline `common/tests/test262-baselines/eager/compile-SUBSET.tsv` (a subset with no baseline yet writes one); `-p:Test262Accept=true` records the runs as the new baselines. `-p:Test262Subset=js2` runs one subset, `-p:Test262Subset=none` the whole suite, `-p:Test262Engine=parse` only Acornima's parse phase, `-p:Test262Filter="language/expressions built-ins/Array"` some directories of each (not compared). |
| `dotnet build BlazorNative.Browser.proj -t:Wpt` | Fetches the web-platform-tests at their pinned commit into `build/deps/wpt` (once, sparse: `WptPaths`), then runs each gate subset (`common/tests/Wpt/subsets`: `wp1.txt`, the timers, the microtask queue and animation frames; `dom.txt`, the DOM's nodes, collections, token lists and traversal; `events.txt`, its events and AbortSignal; `forms.txt`, HTML's forms; `history.txt`, the History and Location interfaces and fragments; `url.txt`, `fetch.txt` and `xhr.txt`, the URL Standard, `fetch` and XMLHttpRequest; `encoding.txt`, the Encoding Standard) through the browser's scripting, each test on an event loop of its own, and writes `build/wpt/SUBSET.md`, a summary on stdout. Fails when a subtest that passed in the stored baseline `common/tests/Wpt/baselines/SUBSET.tsv` does not; `-p:WptAccept=true` records the run, `-p:WptFilter="html/webappapis/timers/zero"` runs some paths (not compared). |
| `dotnet build BlazorNative.Browser.proj -t:Bench` | Runs the JS1 benchmarks (`common/tests/bench`, [its README](common/tests/bench/README.md)) through the engine and through Node, each in fresh processes (`-p:BenchRuns=5`), then the compiler alone on every function of them; writes `build/bench/JS1.md` (first and average iteration, the ratio to Node, the compiler's cost per function), a summary on stdout. Fails when a benchmark's own check fails. `-p:BenchStage`, `-p:BenchOnly=a,b`, `-p:BenchNode=none`. |
| `dotnet run --file common/tools/tree-check.cs -- --report` | The tree check alone, listing violations without failing. |
| `dotnet build BlazorNative.Browser.proj -t:Pack` | Packs the browser app, published framework-dependent, as `build/packages/BlazorNative.Browser.Apps.0.1.0-dev.nupkg`, for os.net's image; packing again drops that version from the NuGet cache. |
| `dotnet clean BlazorNative.Browser.proj` | Deletes `build/`, the fetched test262 and Unicode data with it. |

## Running the browser

A Release build is precompiled (ReadyToRun) for the machine it is built on; `dotnet publish 3-browser/app/BlazorNative.Browser.App -c Release -o DIR` gives the same in a folder of its own.

```sh
dotnet run --project 3-browser/app/BlazorNative.Browser.App -c Release                              # a window (Wayland)
dotnet run --project 3-browser/app/BlazorNative.Browser.App -c Release -- --Browser:Url=example.com  # opening an address
dotnet build/bin/BlazorNative.Browser.App/Release/net11.0/browser.dll --Browser:Url=/path/page.html  # once built
```

The toolbar has Back, Reload, the address (Enter goes there: a URL, a host such as `localhost:8080`, or a file's path) and the settings menu (Home, About). `--Browser:Home=URL` sets the home page (`about:home` by default), `--Browser:Scripts=false` runs no script (and shows `noscript`), `--Seconds=N` ends it after N seconds. Each navigation is logged on stdout (`browser: shown URL "TITLE" in N ms`, `browser: failed URL: …` with the parser's errors), a page's scripts too (`browser: scripts URL: N run in N ms; the first compiled in … and ran in …`), and its `console` and uncaught errors (`browser: console.log: …`, `browser: console.error: Uncaught …`).

Headless, as Blazor Native's apps run (its README, Building): `BLAZOR_NATIVE_PLATFORM=Headless` draws off screen, `BLAZOR_NATIVE_HEADLESS_PNG=FILE` writes the last frame, `BLAZOR_NATIVE_HEADLESS_INPUT="wait 800; click 600,22; key End; key Shift+Home; type localhost:8080; key Enter"` drives it.

What shows: pages as Blazor Native's HTML parser reads them, malformed ones recovered as browsers do (Browser-Plan BR0's results), their stylesheets and PNG and SVG images, canvases scripts draw on (Browser-Plan WP7), the page as soon as its sheets arrived and its images as they come. Pages, sheets and images go through the network layer (Browser-Plan NET1): cookies, the HTTP cache (Reload revalidates, Back shows what was shown), redirects; a page from the cache logs `(cache: Hit)` or `(cache: Revalidated)`. Scripts run (Browser-Plan WP1): inline and external, `async` and `defer`, `document.write`, the timers, microtasks and `requestAnimationFrame`, with the DOM's bindings generated from Web IDL (Browser-Plan WP2: nodes, elements, events and their handlers, `classList`, `dataset`, inline and computed style, geometry; the engine's input reaches pages as DOM events; TodoMVC works); module scripts with import maps (BR1), storage, messaging and dedicated workers (WP5). Tabs (Control+T, Control+W, the menu), and the history, downloads and settings pages (BR2). Custom elements and shadow DOM (WP6).

On os.net: pack it here (`-t:Pack`), then in os.net `dotnet run --project common/tools/qemu -- --image=browser` boots into it full screen (os.net's `4-apps/ui/README.md`). From the desktop's home screen it opens as a tab, a view of the desktop's page, where pages show as well (Blazor Native's Mirror-Plan N10).

## Licence

MIT: [LICENSE](LICENSE). Third-party code and data: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
