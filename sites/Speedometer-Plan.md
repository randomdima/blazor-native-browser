# Speedometer plan: Speedometer 3.1 runs to a score in the browser

A target-site plan, a companion to [Browser-Plan.md](../Browser-Plan.md), modelled on [Jsfiddle-Plan.md](Jsfiddle-Plan.md). Its stages, SM1 to SM4, take https://browserbench.org/Speedometer3.1/ from "shows" to "runs every default suite to completion and shows a score", with each workload doing the work it is driven to do. Correctness comes first; speed is recorded as a baseline at the end (SM4) and only obvious blockers are optimised. HTML and CSS gaps are Blazor Native's and are fixed there, under its own instructions. The engine's and the web platform's gaps are this repository's.

## 1. Where it stands

**2026-12-18, after SM4:** the default run (20 suites, 10 iterations) completes with no uncaught error and shows a score: 7.80 ± 1.3 and 8.20 ± 1.3 in two runs headless, against Chromium 159's 34.1 ± 1.9 and 35.0 ± 1.8 on the same machine (§9, SM4). The survey below is the starting point.

**2026-12-22, after W46's first step** (Tech-Debt W46): 9.04, 8.86 and 9.67 against 8.79, 8.94 and 8.75 before, alternated in one session, Chromium 29.5–36.4 (§9, "W46").

**2026-12-23, W46's second step:** the realms of the documents a frame left are no longer kept alive by the runner's inline caches, and the code cache keeps recent images loaded; a Blazor Native leak keeps the rest (§9, "W46, second step").

**2026-12-23, W46's third step:** 10.49, 10.29 and 10.49 against 9.94, 9.72 and 9.94 before it, alternated at a low load, Chromium 35.5 (§9, "W46, third step").

**2026-12-23, the strings' first step:** appends to a string binding accumulate and a concatenation chain is one string: a run allocates 20.6 GB on the page's thread instead of 32.5 (strings 2.7 GB instead of 15.1), jQuery's suite is a fifth faster and TipTap's a third; the score moved within its spread (§9, "Strings, first step").

**2026-12-23, the strings' second step:** `JSON.stringify`, numbers to strings, `join` and one-character strings allocate less: 19.8 GB a run on the page's thread, strings 2.1 GB; the score within its spread (§9, "Strings, second step").

### The starting point (2026-12-18, at `fb48d98`, headless at 1280×800)

Speedometer's runner (`resources/main.mjs`, `benchmark-runner.mjs`, `tests.mjs`) puts one `iframe` in its page, navigates it to each workload (TodoMVC in many frameworks, two news sites, two editors, four chart workloads), drives it synchronously with synthetic events from the page's realm, and times each step with `requestAnimationFrame`, `setTimeout` and `performance.mark`/`measure`. Its URL parameters isolate the work: `?suites=A,B`, `?iterationCount=N`, `?startAutomatically`, `?developerMode`. The default run is 20 suites at 10 iterations.

The runs used `BNB_PAGE_PROBE` (Engineering-Notes) with a probe that wraps `globalThis.benchmarkClient`'s callbacks and logs each step, each iteration's per-suite totals, the final metrics and every error or rejection, in the page and in the workload's frame.

- **The page shows, and "Start" runs.** With `?startAutomatically` the runner starts, but every suite failed at its first step: the frame's `onload`, which the runner sets after inserting a frame with no `src`, heard the initial `about:blank`'s `load`, which the browser fired from a task instead of within the insertion. The runner therefore prepared each workload on a document still being parsed, before its scripts had attached their handlers, and TodoMVC's first step added no item (`Cannot read properties of undefined (reading 'click')` in the second step).
- **No score was shown:** the results page calls `URL.createObjectURL` for its download links, which was not bound (`undefined is not a function`).
- **With both fixed (SM1), each suite run alone** (`?suites=NAME&iterationCount=1&startAutomatically`): 17 of the 20 default suites complete with no error. Three do not:
  - `Charts-observable-plot` completes, but each step throws `Right-hand side of 'instanceof' is not an object` in the frame, so its charts are not drawn;
  - `React-Stockcharts-SVG`'s second step, `PanTheChart`, finds no element to drive (`Cannot read properties of null (reading 'dispatchEvent')`, `tests.mjs` line 975) and the run stops;
  - `Perf-Dashboard` completes, but its frame throws `[object Object] is not iterable` in `_sampleTimeSeries` 20 times.
- **Not yet known:** whether the 17 suites that complete do the work they are driven to do (items added, toggled and removed, pages navigated, text highlighted, charts drawn), and the whole default run's score.

## 2. Goal and success criteria

1. The page loads, "Start Test" (or `?startAutomatically`) runs every default suite at the default 10 iterations to completion, and the summary shows a score, with no uncaught error or rejection in the page or its frames.
2. Each workload does its work: its DOM after each step matches Chromium's (item counts, checked states, the navigated section, the editor's text, the chart's marks), checked by a probe, not only by the absence of errors.
3. A baseline is recorded: the score and each suite's mean time, beside Chromium's on the same machine in the same session.
4. A suite that needs something large (a whole missing API) is filed in Tech-Debt and skipped through `?suites=`, so the rest completes; the plan's results name it.

## 3. Options considered

### 3.1 How a suite's correctness is checked

- **A. A probe in the workload's frame comparing its DOM with Chromium's (recommended).** After each step the probe records a few facts of the workload's DOM (the counts and states the step changes); the same probe runs in Chromium over the DevTools protocol (Engineering-Notes, "Comparing a live site's DOM with Chromium"). The facts must agree. This checks the work, not only the absence of errors, and stays outside the browser's code.
- **B. Screenshots of each step.** Speedometer's frame is hidden behind the running view and a step's result is undone by the next, so pixels say little. Rejected as the main check; a last frame is still looked at.
- **C. Speedometer's own validation.** It has none for most workloads: a step that does nothing completes, faster. Not enough.

### 3.2 What a stage fixes

Every blocker is fixed as a general web-platform, engine or layout mechanism with a reduced test (a unit test, a WPT subset, or a Blazor Native reference page). No code names Speedometer or its workloads. A missing API that is large (the plan's threshold: a new subsystem, not a binding over what exists) is filed and its suite skipped.

## 4. Key design decisions and constraints

- **Fix the general mechanism, never the site** (Jsfiddle-Plan §4's rule).
- **Runs are reproducible:** a fresh `--Browser:Profile` under `.tmp/speedometer/` per run, the probe at 0 s, headless at 1280×800 (Speedometer's frame is 800×600; the page warns below 850×650).
- **Chromium is the reference** for behaviour and for the baseline's numbers (`/usr/bin/chromium-browser --headless=new`), run in the same session as the browser's runs, as the machine is shared (Engineering-Notes, "Benchmarks").
- **Speed:** only obvious blockers (a step that takes seconds where Chromium takes milliseconds because of one cause found by a profile). The engine's general speed is outside this plan.
- **Situational extras go to Tech-Debt** by the QOL rule (the results page's gauge drawing, `revokeObjectURL` at unload).

## 5. Stages

| Stage | What | Where | Gate |
|---|---|---|---|
| SM1 | The runner: a frame's initial `about:blank` `load` within its insertion (HTML §4.8.5); `URL.createObjectURL` and `revokeObjectURL` with a blob URL store that `fetch` and XHR read (File API §8) | `2-web` | `FrameTests`, `BinaryWebTests` (each failing before); the WPT `browsers` and `fetch` subsets lose nothing. The ES5 TodoMVC suite completes and the score shows. **Done 2026-12-18** (§9) |
| SM2 | The three failing suites: `Charts-observable-plot`'s `instanceof`, `React-Stockcharts-SVG`'s missing element, `Perf-Dashboard`'s iteration error | as found | Each suite alone completes with no error in page or frame; each cause has its reduced test. **Done 2026-12-18** (§9) |
| SM3 | Correctness: each default suite's DOM after each step against Chromium's, and what differs fixed | as found | The probe's facts equal Chromium's for every step of every default suite. **Done 2026-12-18** (§9: 55 of 58 steps equal, three differences explained) |
| SM4 | The whole run and its baseline: the default 20 suites at 10 iterations, the score and per-suite means; Chromium's on the same machine; obvious blockers only | as found | The run completes with a score and no uncaught error; the numbers recorded in §9. **Done 2026-12-18** (§9: 7.80 and 8.20 against Chromium's 34.1 and 35.0) |

SM2 and SM3 are independent; SM4 needs both.

## 6. Risks and failure modes

- **The run is long:** 20 suites × 10 iterations, each preceded by a frame navigation; a leak per navigation (realms, frames' views) shows only late. SM4 watches the process's memory and the realms alive.
- **Timing-sensitive paths:** the runner's rAF/`setTimeout` choreography and `performance.mark` names; a mark missing after an error cascades into the next step. Fix the first error, not the cascade.
- **Event semantics across realms:** the runner makes its events in its own realm and dispatches them on the frame's nodes, and reads the frame's geometry for mouse events; a gap there shows as a workload that ignores its input, not as an error.
- **The site is live:** browserbench.org serves it; a change there is recorded, not chased.

## 7. Test intentions

- **Each blocker:** a reduced test that fails before its fix and passes after.
- **Each suite:** completes alone, and its probe's facts equal Chromium's.
- **The whole run:** completes with a score, twice, from fresh profiles.
- **No losses:** `-t:Test`, `-t:Wpt` (no subtest lost; harness-status drops listed), `-t:Sites`; test262 if `1-javascript` is touched and `-t:Bench` if its compiler or runtime is; Blazor Native's `Test`, `UiReferenceCheck` and `Templates` if it is touched.

## 8. Open decisions

- Which DOM facts each workload's probe records (decided per suite in SM3, as few as show the step's work).
- Whether an `iterationCount` below 10 is enough for the baseline if a full run is too slow on the shared machine (decided in SM4, and said in the results).

## 9. Results

**SM1 (2026-12-18): the runner's needs.** The ES5 TodoMVC suite runs to its score; with SM2 every default suite does (§1's survey).

- **The frame's `load`:** the runner inserts its `iframe` with no `src`, then, a microtask later, sets `onload` and the workload's `src`. HTML runs an inserted frame's initial `about:blank` `load` within the insertion ("process the iframe attributes" with initialInsertion: the iframe load event steps run directly), so the handler hears only the workload's. The browser queued it as a task (`FrameContext.ProcessAttributes`), so the runner's handler heard `about:blank`'s, prepared the workload on a document still being parsed, found `.new-todo` before the app's scripts ran, and its first step added nothing. A frame made by the bindings' insertion steps now fires it at once; one found later (a scan of the parser's frames, a read of `contentWindow`) still queues it, as script may be reading a property then. Reduced page `.tmp/speedometer/red/frame-load.html` (not committed): Chromium logs `inserted:about:blank onload:child.html:ran=true`, the browser logged an extra `onload:about:blank:ran=false`. Test: `FrameTests.AnInsertedBlankFramesLoadFiresWithinTheInsertion`.
- **Blob URLs:** the results page makes its download links with `URL.createObjectURL(new Blob(…))` and threw `undefined is not a function` before showing the score. `URL.createObjectURL` and `revokeObjectURL` are bound (the `URL` interface now takes the File API's partial), over a blob URL store for the process (`BlobUrls`: `blob:ORIGIN/UUID` to the blob's bytes and type, not its object, so it keeps no realm alive), which `fetch`, XMLHttpRequest and the bindings' other loads read where they read `data:` URLs (`DataUrls.Fetch`), and script elements, modules, workers and `importScripts` read too (`ScriptEnvironment.LoadScript`): with `createObjectURL` bound, the web-platform-tests that start workers from blob URLs (`workers/constructors/Worker/Blob-url.html`, four `webmessaging` tests, `xhr/close-worker-with-xhr-in-progress.html`) timed out until the workers could load them. Test: `BinaryWebTests.BlobUrlsAreMadeFetchedAndRevoked`. Left: Tech-Debt W43.
- **`srcdoc` was not bound** on `HTMLIFrameElement` (its IDL type is a union with TrustedHTML, so `reflect` passed it over), so `frame.srcdoc = …` made an expando and the frame stayed `about:blank`. Found by the gate: two web-platform-tests had passed only because the queued `about:blank` `load` reached a handler set after the insertion. It is now reflected (`reflect HTMLIFrameElement.srcdoc srcdoc`). Test: `FrameTests.AnInsertedBlankFramesLoadFiresWithinTheInsertion`'s srcdoc frame.
- **Callbacks of a removed frame's realm** (found by the gate once `srcdoc` loaded): with `srcdoc` working, `event-listener-not-fully-active-callback.html`'s frames defined their callbacks, and two of its subtests, which had passed with the callbacks undefined, failed: a listener or an event handler whose function comes from a frame since removed was still called. DOM's "inner invoke" and HTML's event handler processing skip a callback whose realm's document is not fully active: a realm is marked when its document is unloaded (`DomRealm.Discarded`, set by `PageScripting.Dispose`), and a listener or handler of such a realm is passed over. A callback object's realm is the one whose `Object.prototype` ends its prototype chain, found without reading a property: a first version read its `handleEvent`, which `EventListener-handleEvent.html` counts, and lost three of its subtests. The file now passes 5 of 5.

**SM2 (2026-12-18): the three failing suites.** Each now completes alone with no error in the page or its frame, and the three causes found on the way are general ones.

- **`Charts-observable-plot`: an inlined callee skipped its parameter's default.** Plot's `valueof(data, value)` calls `map(data, value, type)` with `type` undefined, and `map(values, f, type = Array)` is one `return` of an expression, small enough for the compiler to inline it at a direct call (`FunctionEmitter.InlineBody`, Browser-Plan §4.1). The inliner substituted the arguments for the parameters as they came, so `type` was `undefined`, not `Array`, and `values instanceof type` threw. `function m(t = 5) { return t; } m()` gave `undefined` (a function expression, never inlined, gave 5). A callee whose parameters are not all plain identifiers (a default, a pattern, a rest) is no longer inlined. Test: a `CompilerTests.Runs` case with a default, a pattern with a default and a rest.
- **`React-Stockcharts-SVG`: `getComputedStyle` gave `auto` for a width.** The chart sizes itself from its parent's computed `width` less its paddings (react-stockcharts' `fitWidth`), got `parseFloat("auto")`, NaN, and never rendered, so the runner found no element to pan. CSSOM's resolved value of `width`, `height`, the margins and the paddings is the used value when the element is rendered: a computed style now gives those in px from the layout (by `box-sizing` for `width` and `height`, brought up to date at the read), and the computed value for an element with no box for them (not rendered, or `width` of a non-replaced inline). Test: `DomBindingTests.ComputedBoxSizesAreTheirUsedValues`.
- **`Perf-Dashboard`: a block inside an inline element.** The dashboard threw `[object Object] is not iterable` in its own `_sampleTimeSeries`, a path Chromium never takes: its time-series view has no iterator, and the path runs only when a chart is narrower than its points. The chart was 197 px wide where Chromium's is 446 px: its custom elements keep the default `display: inline`, their shadow trees hold blocks, and Blazor Native laid a block inside an inline out as inline content, shrunk to its text. Fixed there (its Web-Pages-Plan WE28, `d7d78b2`: the inline broken around the block, CSS 2.1 §9.2.1.1; reference page `79-block-in-inline`), packages repacked as `0.1.0-dev`. The reduced page (`.tmp/speedometer/red/blockininline.html`: a block in a `span` and two in a shadow tree under an inline host) measured 36, 95 and 100 px wide, Chromium 800, 800, 800; now 800, 800, 800.
- **Found while checking the stock chart's steps (SM3's probe): a frame's timers ran after its page's.** The chart overrides `requestAnimationFrame` with `setTimeout(f, 0)` and renders a zoom from such a timer; the runner measures the step with a `setTimeout(f, 0)` of its page set later. Each document's loop armed its own wake, and each wake posted a turn of its own loop, so the order of two documents' due timers depended on which wake fired first and how passes of the UI thread fell. In the run the chart's timers had not run by the time the runner looked (a frame tick logged every 50 ms by a probe stopped for seconds while the UI thread drew the chart), and the zoom step's DOM was the unzoomed chart's, 790 elements. A turn on the host now runs the due timers of every loop of the tab's agent in the order of their due times and its tasks oldest first, across documents (`EventLoop`'s `ScriptAgent` keeps the sequence), which is HTML's one event loop per agent; on the parser's flow a loop still runs its own. Test: `FrameTests.APageAndItsFramesTimersRunInDueOrder` (failing before: `frame0,frame30,page10,page40`). The zoom step now ends with 448 elements, Chromium's 442: the zoom's anchor differs, as an SVG element inside an `svg` has no box for script (Tech-Debt W44).
- **Left:** W44 (SVG geometry for script), W45 (none of this has run on os.net), W13's remaining computed values.

**Gates of SM1–SM3** (a worktree at `9cea2a1` with these changes, against Blazor Native's `0.1.0-dev` packages from its `8cfae6b`, which hold WE28, its follow-up and the host loop's fix of SM4):
- `-t:Test` 376 of 376.
- test262 (the compiler's inliner changed): eager 115,533, lazy 114,193, `-p:Test262PromoteAt=1` 115,533 scenarios, every subset at its baseline, none lost or gained. `-t:Bench` (the eleven JS1 benchmarks against Node in the same session): nbody 13.7, spectralnorm 6.5, fannkuch 4.7, mandelbrot 2.3, navier-stokes 7.1, crypto 12.1, richards 16.0, splay 8.6, hash-map 11.8, cdjs 6.4, binarytrees 4.1 times Node's average, JF7's within noise.
- `-t:Sites`: GitHub shown with 0 engine errors.
- `-t:Wpt`, gains recorded with `-p:WptAccept=true`: `workers` +129 (workers from blob URLs), `fetch` +24, `history` +17, `browsers` +9, `scripting-1` +7, `events` +5, `xhr` +3, `webmessaging` +2, and one each in `dom`, `shadow-dom`, `images` and `wp1`. Accepted losses, each a test that had passed by the old behaviour's accident or that now goes further and waits for what is missing:
  - `dom/events/EventListener-addEventListener.sub.window.js`, its one subtest PASS → TIMEOUT: the runner does not substitute `.sub` templates, so the frame's `src` (`https://{{hosts[alt][]}}:…`) is no URL and the frame's initial `load` now fires within the insertion, before the test listens, as HTML says for such a frame (the queued `load` had reached the listener);
  - `html/browsers/the-window-object/window-reuse-in-nested-browsing-contexts.tentative.html`, two subtests PASS → FAIL: the test is marked outdated in its own comment (whatwg/html#3267) and expects the initial `load` queued; its `EventWatcher` now sees the `load` fired within the insertion;
  - harness OK → TIMEOUT with no subtest lost: `webmessaging/Channel_postMessage_transfer_xsite_incoming_messages.window.js` (the same `.sub` URL), `html/semantics/embedded-content/the-img-element/environment-changes/picture-resize-complete.html` (its `srcdoc` frame now loads, and it waits for a `MediaQueryList` `change`, W26), `html/canvas/element/manual/draw-element-image/onpaint-remove-iframe.tentative.html` (its `srcdoc` frame now loads, and it waits for HTML-in-canvas's `paint`), `html/semantics/embedded-content/the-iframe-element/iframe_sandbox_anchor_download_allow_downloads.tentative.html` (its `srcdoc` frames now load, and it waits for downloads the runner cannot observe);
  - `html/webappapis/timers/timer-nesting-not-inherited-in-microtask.html` failed in the first subset after the build in two runs (a timer 15–21 ms late) and passed 3 of 3 alone: Tech-Debt W14's flake, kept passing in the baseline.

**SM3 (2026-12-18): each step's work against Chromium's.** A probe (`.tmp/speedometer/facts.js`, not committed) wraps the runner's `didRunTest` and counts the workload frame's DOM after each step, shadow roots included: elements, the length of the trimmed text, `li` elements, checked inputs, SVG elements, canvases, shadow hosts. The same probe ran in Chromium 159 over the DevTools protocol (Engineering-Notes, "Running Speedometer 3.1"), the default 20 suites at one iteration each.

- **55 of the 58 steps give the same counts.** Every TodoMVC step (100 items added, all toggled, all deleted, in the twelve frameworks, light and complex DOM), the news sites' three navigations, TipTap's two steps, the chart.js steps and the dashboard's three steps.
- **Three differ, none a defect of the work:**
  - the CodeMirror editor renders 65 lines where Chromium renders 62 (8 to 10 more elements, 50 more characters). CodeMirror draws the lines near its viewport, and its estimate of the viewport differs slightly (its scroller 543,160 px tall here against 543,323 px; its line height 18.1875 px in both);
  - observable-plot's text differs by 3 characters, the length of a random class name the library makes for each chart (`plot-341831bf8a7a` against `plot-28b7d9d60eb4c`), different from run to run in Chromium too;
  - the stock chart's zoom step ends with 448 elements, Chromium's with 442: its zoom is anchored at the mouse, which the library maps through an SVG element's box, and the browser gives SVG elements inside an `svg` no box (Tech-Debt W44).
- **Before SM2's fixes** the zoom step ended with 790 elements (the unzoomed chart), found by this probe and traced to the frame's timers (SM2's last item).

**SM4 (2026-12-18): the whole run and its baseline.** The default run, `https://browserbench.org/Speedometer3.1/?startAutomatically` (20 suites, 10 iterations), headless at 1280×800 with a fresh profile and the probe, alternated twice with Chromium 159 (`--headless=new --disable-gpu`, the same probe over the DevTools protocol) in one session, load average about 3 (other agents' work on the machine).

- **The run completes** in 110–116 s (Chromium 43–47 s), with no uncaught error or rejection in the page or its frames, and shows its score. The summary's gauge is not drawn: its dial is a `background-image: image-set(…)`, which Blazor Native does not read (its Tech-Debt E22); the number is.
- **The obvious blocker, fixed** (Blazor Native's `5ce39c9`): every step that changed the page waited 250 ms. The runner measures a step's asynchronous part with a `setTimeout(f, 0)` set in an animation frame callback; when that frame drew a change, the timer's work was queued while the display had not taken the frame, the host's next pass skipped the frame and the queued work with it, and the pass after waited the idle wait's 250 ms. A profile of the ES5 suite showed the UI thread idle for most of each step (360–830 ms busy in each 5 s), and a probe timing the runner's callbacks showed the timer set at 90.8 ms run at 342.7 ms. With the fix such a timer runs 1–5 ms after the frame; before it, the ES5 suite's iterations took 455–465 ms each and a default run scored 1.50–1.55 at one iteration (§1's survey, SM3's runs).
- **The baseline** (ms, each suite's mean over its 10 iterations; the ratio is the two runs' sum against Chromium's):

| Suite | Run 1 | Run 2 | Chromium 1 | Chromium 2 | Ratio |
|---|---:|---:|---:|---:|---:|
| TodoMVC-JavaScript-ES5 | 91.3 | 86.4 | 26.0 | 25.2 | 3.5 |
| TodoMVC-JavaScript-ES6-Webpack-Complex-DOM | 120.5 | 100.3 | 24.9 | 24.2 | 4.5 |
| TodoMVC-WebComponents | 42.9 | 37.9 | 15.3 | 14.1 | 2.7 |
| TodoMVC-React-Complex-DOM | 188.3 | 172.8 | 24.5 | 23.5 | 7.5 |
| TodoMVC-React-Redux | 247.8 | 230.2 | 25.8 | 24.8 | 9.5 |
| TodoMVC-Backbone | 82.3 | 75.9 | 20.5 | 19.8 | 3.9 |
| TodoMVC-Angular-Complex-DOM | 139.9 | 153.7 | 23.8 | 23.2 | 6.3 |
| TodoMVC-Vue | 45.2 | 45.3 | 17.2 | 17.4 | 2.6 |
| TodoMVC-jQuery | 298.7 | 315.2 | 77.2 | 74.4 | 4.0 |
| TodoMVC-Preact-Complex-DOM | 39.3 | 33.8 | 11.1 | 11.2 | 3.3 |
| TodoMVC-Svelte-Complex-DOM | 34.9 | 32.5 | 9.8 | 9.7 | 3.4 |
| TodoMVC-Lit-Complex-DOM | 49.9 | 51.1 | 14.0 | 13.4 | 3.7 |
| NewsSite-Next | 265.4 | 255.9 | 86.1 | 84.2 | 3.1 |
| NewsSite-Nuxt | 247.0 | 238.9 | 64.8 | 62.2 | 3.8 |
| Editor-CodeMirror | 140.0 | 143.5 | 19.6 | 18.8 | 7.4 |
| Editor-TipTap | 184.5 | 167.8 | 48.2 | 46.5 | 3.7 |
| Charts-observable-plot | 217.5 | 226.0 | 37.1 | 37.0 | 6.0 |
| Charts-chartjs | 752.8 | 704.2 | 64.2 | 64.5 | 11.3 |
| React-Stockcharts-SVG | 384.7 | 328.7 | 58.6 | 59.0 | 6.1 |
| Perf-Dashboard | 484.0 | 426.3 | 57.2 | 54.4 | 8.2 |
| Geomean | 137.3 | 130.0 | 29.5 | 28.7 | 4.6 |
| **Score** | **7.80 ± 1.3** | **8.20 ± 1.3** | **34.1 ± 1.9** | **35.0 ± 1.8** | |

- **Where the rest goes** is not profiled further (Tech-Debt W46 holds the leads): the first iteration takes about twice the later ones (324–340 ms against 154–210 ms; Chromium 41–43 against 32–36), which is the engine compiling the workloads; chart.js draws on the CPU canvas (11 times Chromium); the stock chart's SVG is rebuilt as a picture at each layout (Blazor Native's E13; a probe saw frames of about a second while the chart was drawn); the React suites are 7.5–9.5 times Chromium.
- **Not done:** a run at a window's ratio 2, and on os.net (W45).

**W46 (2026-12-22): the first step on the score.** Each suite profiled with `.tmp/w46/profile.cs` (Engineering-Notes, "Profiling Speedometer"), the code cache on, the largest cost taken, fixed as a general mechanism and measured alternated against the commit before (`8c10475`), alone and in whole runs; the machine shared with other agents' test262, WPT and QEMU runs (load average 2–35; the numbers below at 2–8).

- **for-in walked the prototype chain's every key at each loop:** `ForInIterator` listed each object's own keys (three lists and a sort), then Object.prototype's, checked each with `GetOwnProperty` into a visited set. It was 36 % of React-Redux's UI thread. The keys a for-in visits are now cached per receiver shape with the chain's shapes they came from (V8's enum cache: `Op.ForInKeys`, on `Shape`), valid while every prototype keeps its shape (a dictionary prototype also by `Shape.Epoch`); while the loop runs, a key is looked up again only after the receiver's shape or a prototype changed. Objects whose keys are not all in their shape (arrays, typed arrays, string wrappers, arguments, namespaces, proxies, legacy platform objects) say so (`JsObject.HasOrdinaryKeys`) and keep the old walk. `Object.keys` takes the same per-shape list of own enumerable keys. A for-in microbenchmark: 269 → 55 ms (Node 17), `Object.keys` 321 → 87 ms (Node 7). React suites 20–27 % faster alone.
- **A frame's first step ran before the frame was laid out:** an `iframe`'s document fired `load`, and the runner started the step, before the host's next update gave the frame's view a size; script read 0 × 0 (`innerWidth`, `getBoundingClientRect`, empty computed values), so chart.js made its chart 84 × 42 and redrew it whole at its resize observer's first report, inside the next step. `PageFrames.Show` now lays the view out at the content box the host last painted the frame with. chart.js 900 → 650 ms alone (its tooltip step 405 → 122 ms; the draw step now draws at the right size), and every frame's initial layout moved out of its first step's time. Test: `AppTests.AFrameIsLaidOutByItsLoad` (0 × 0 before).
- **A closure cost five shape transitions and two arrays:** `MakeFunction` and `MakeArrow` added `length`, `name` (and a sloppy function's `arguments`, `caller`, `prototype`) one by one, growing the slot array from 4 to 8. A function's code now learns the shapes its first closure reached (`FunctionCode.ClosureShape`, the prototype object's too) and later closures store their slots at once: 1 M closures 235 → 109 ms.
- **`Object.assign`** walks a source's cached keys (above), checking a key again only once a getter changed the source's shape; **bound functions** with no or one bound argument pass arguments on without an array (`BoundFunction.Call0`–`Call3`); **`String.prototype.replace`** with a string pattern and replacement and no `$` is one search and one concatenation.
- **Tried and not kept** (Tech-Debt J47): the code cache's fallback promotions (each realm analysing CodeMirror's 1.9 MB module again, 70–110 ms inside a step) removed by an optimisable copy of each tier-0 image method: fallbacks 197 → 77 and images 19 % larger, no measurable change at a low load. GC settings: a 64 MiB gen0 budget made a quarter as many collections and the same total pause.
- **The whole run** (ms, each suite's mean over three runs before and after, four of Chromium 159; three pairs alternated):

| Suite | Before | After | Chromium | Before × | After × |
|---|---:|---:|---:|---:|---:|
| TodoMVC-JavaScript-ES5 | 87.4 | 93.0 | 26.2 | 3.3 | 3.6 |
| TodoMVC-JavaScript-ES6-Webpack-Complex-DOM | 119.4 | 131.1 | 25.7 | 4.6 | 5.1 |
| TodoMVC-WebComponents | 39.2 | 43.3 | 15.0 | 2.6 | 2.9 |
| TodoMVC-React-Complex-DOM | 181.4 | 157.2 | 24.6 | 7.4 | 6.4 |
| TodoMVC-React-Redux | 245.1 | 172.4 | 26.0 | 9.4 | 6.6 |
| TodoMVC-Backbone | 70.6 | 73.7 | 20.4 | 3.5 | 3.6 |
| TodoMVC-Angular-Complex-DOM | 120.5 | 121.8 | 24.9 | 4.8 | 4.9 |
| TodoMVC-Vue | 46.0 | 44.7 | 18.1 | 2.5 | 2.5 |
| TodoMVC-jQuery | 272.3 | 288.0 | 79.9 | 3.4 | 3.6 |
| TodoMVC-Preact-Complex-DOM | 32.6 | 27.6 | 11.7 | 2.8 | 2.4 |
| TodoMVC-Svelte-Complex-DOM | 29.8 | 28.2 | 10.4 | 2.9 | 2.7 |
| TodoMVC-Lit-Complex-DOM | 45.6 | 61.8 | 14.5 | 3.1 | 4.3 |
| NewsSite-Next | 254.1 | 265.5 | 87.2 | 2.9 | 3.0 |
| NewsSite-Nuxt | 244.7 | 239.6 | 65.6 | 3.7 | 3.7 |
| Editor-CodeMirror | 134.2 | 156.4 | 20.0 | 6.7 | 7.8 |
| Editor-TipTap | 156.7 | 170.3 | 49.0 | 3.2 | 3.5 |
| Charts-observable-plot | 183.5 | 181.1 | 38.9 | 4.7 | 4.7 |
| Charts-chartjs | 700.7 | 463.6 | 67.9 | 10.3 | 6.8 |
| React-Stockcharts-SVG | 290.4 | 266.9 | 61.2 | 4.7 | 4.4 |
| Perf-Dashboard | 312.4 | 340.9 | 56.4 | 5.5 | 6.0 |
| Geomean | 122.4 | 120.2 | 30.1 | 4.1 | 4.0 |
| **Score** | **8.79, 8.94, 8.75** | **9.04, 8.86, 9.67** | **29.5, 36.4, 33.4, 35.3** | | |

- **What moved and what did not:** React-Redux −30 %, React −13 %, chart.js −34 %, the stock chart −8 %. CodeMirror, Lit, TipTap, ES6 and Perf-Dashboard were 9–35 % slower in the whole runs, consistently across five pairs (with and without the dropped copies), but not when run alone or five at a time (Perf-Dashboard 446 against 465 ms, CodeMirror 152 against 158 ms): a cost that comes from running after the other suites, not found (Tech-Debt W46). The JS5 benchmarks alternated twice in one session: within noise or faster (splay −9 %, raytrace −4 %, cdjs −3 %; nbody, crypto, richards, hash-map ±2 %).
- **Where the rest goes** (Tech-Debt W46, J47): GC pauses (6–7 s of a 120 s run), quadratic string concatenation (jQuery, ES5), the CPU canvas's rasterizer and text (chart.js, Perf-Dashboard), the frame's rendering after each step (the light TodoMVC suites), the code cache's fallback analysis (CodeMirror), the first two iterations' compiling.
- **Gates** (rebased on `5a9c3df`: `-t:Test` 425 of 425, test262 eager and lazy at their baselines, promote-at-1 but for J15's `S7.4_A6.js` at a load average of 10, `-t:Sites` 0 engine errors; before, in a worktree at `8c10475` with the change, under load): `-t:Test` 419, the known flakes B6 and C6 failing in some whole runs and passing alone; test262 eager, lazy and promote-at-1 at their baselines but for J15's two timeouts under load (both also timing out without the change); `-t:Sites` GitHub with 0 engine errors; `-t:Wpt` no subtest lost but W14's flake and C8's.
- **Never run on os.net** (Tech-Debt W45's rule): none of it ran on the device.

**W46, second step (2026-12-23): what kept the realms, and the code compiled again.** The machine was shared with other agents' builds and test runs throughout (load average 9–27), which put the whole runs at 4–7 rather than 9; every comparison below is alternated in one session.

- **The heap grew all run long.** A profile of the default run (`.tmp/w47/profile.cs`, `PROF_HEAP=1`: the heap after each GC and the pauses per 10 s) showed the old generation growing by about 35 MB/s to 3.4 GB, the large object heap to 2.3 GB, and the GC handles to 255,000 by the end; 1,273 gen0 GCs (3.1 s), 576 gen1 (6.7 s, 10–16 ms each) and 13 background gen2 (4.2 s from start to end). A heap dump 80 s into the run (`.tmp/w47/dump.cs`, Engineering-Notes "What keeps a page left") found 80 realms reachable where the page and its frame have 2, 1.8 GB of the old generation's 2.2 GB reachable. Their paths from the roots, grouped:
  - **37 through the runner's inline caches:** `tests.mjs`'s and `benchmark-runner.mjs`'s sites (`click`, `querySelector`, `focus`, `dispatchEvent`, `getBoundingClientRect`, …) cached the shapes of the frame's elements, whose prototypes are the frame realm's, and polymorphic entries their values (the frame realm's `focus` and kin): each site kept up to six documents the frame had left. A site now caches no object of another realm (`PropertySite.Caches`): a site knows its realm's `%Object.prototype%` (`Home`, given by the compiler and the code cache's reader), and an object's realm is told by the `%Object.prototype%` ending its prototype chain (a `RealmObjectPrototype`); an object whose chain ends in a null-prototype object is cached as before. Code driving another realm's objects takes the slow path for them (a counting build saw such refusals too rare to rank among the slow paths of a chart suite). Test: `CompilerTests.ARealmWhoseObjectsAnotherReadIsCollected` (the dropped realm alive before).
  - **41 through Blazor Native's host image store,** which keeps every inline `svg` scene a frame ever drew through a nested adoption (Browser-Plan §4.2, "A nested frame's images forgotten by the host's store"). Not fixed here. A throwaway build of the engine forgetting such adoptions left 4 realms and 76 MB of the old generation reachable at 80 s; a profiled default run with it kept the old generation at about 240 MB and the large object heap at 460 MB to the end. Its gen1 GCs still took 16–17 ms each: their cost is what survives a gen0 and a gen1 (each step's DOM, layout and app state), not the old generation's size.
- **Once realms died, their code did too.** With the realms no longer kept, a code cache image no realm used for a few seconds was collected, and the frame's next load of the same suite loaded it and compiled its methods again: 13.1 s of the UI thread's JIT went to image methods in a default run (25,195 methods), against 5.4 s before the change (some images had been kept by the leaked realms). The 64 images opened last (up to 64 MiB) now stay loaded (`CodeImage.Keep`; Speedometer's 24 images are 20 MB): 4.2 s (10,994 methods). It is a likely part of what W46 found slower in whole runs than in suites run alone, where a suite's next iteration comes before a collection; the suites' times under this load could not show it.
- **Found on the way:** with `%Object.prototype%` of its own class, `Op.IndexSafe`, which takes only exact `JsObject`s and a few classes as ordinary, judged every array's chain unsafe and sent element stores to the slow path: the SVG suites took 1.4–1.6 times as long until it allowed it (Engineering-Notes).
- **The score** (default run, three alternated pairs, load average 12–15): 6.44, 5.93 and 6.25 before, 6.31, 6.02 and 5.75 after: no change measurable under that load. Its suites' means moved within the runs' spread. The gain the heap would give waits for Blazor Native's half.

**W46, third step (2026-12-23): the first loads of cached code, and allocation in common paths.** Each change below is measured by what it removes in a profile, which a shared machine's load does not change, and the whole by alternated default runs.

- **A cached image's methods compiled ahead.** At an image's first load in the process its methods (tier-0, directly optimised, generator bodies) go to the two JIT threads that compile chunks ahead, in the order they were emitted when it was recorded, which is the order of their first calls (`CompileOptions.PrefetchImages`, `BNB_JS_IMAGE_PREFETCH=0` off). CodeMirror, WebComponents and Lit at four iterations, profiled: image methods compiled on the UI thread 428 ms (1,184 methods) → 43 ms (131), iteration 1 428 → 328 ms.
- **The fallback's analysis begun as the script loads** (Tech-Debt J47): once a load of an image needed a fallback unit, later realms' loads begin its analysis on the thread pool (`CachedScript.AnalyzeAhead`); the page's thread finds it done or waits for the rest. CodeMirror alone at six iterations: 519 → 177 UI-thread samples in `AnalyzeForCache`, the rest the first realm's.
- **Calls with four to six arguments in registers** (`Op.Call4`–`Call6`, `JsFunction.Call4`–`Call6`): compiled code built an array for every call with more than three, 5.1 M arrays of four to six values in a default run (a counting build: 6.9 M argument arrays in all); and an array made for a call (spread, seven or more arguments) is handed to a callee taking an array as it is (`ScriptFunction.CallArray`), where `Invoke` copied it.
- **Unmapped arguments objects at a learnt shape** per argument count (`Op.CreateArguments`, as closures since W46's first step): 1.04 M a run, each built property by property with its overflow grown.
- **JSON strings cut from the text:** `JSON.parse` built every string through a `StringBuilder`; a string with no escape is now one substring, and a key repeated in a parse is made once.
- **A shadow tree's sheets read again only when a `style` changed:** every `textContent` or `innerHTML` set anywhere in a shadow tree parsed its `style` elements again (`Shadows.Refresh` from `Tree.ReplaceAll`), and every component instance parsed the same text; now only a replacement that removes a `style` refreshes the root, and a document's shadow sheets are parsed once per text and base URL (`Shadows.Parsed`, immutable and shared). Test: `ShadowAndCustomElementTests.ShadowSheetsFollowTheirStyleElements`.
- **Custom elements' tree walk:** `CustomElements.Inserted`, `Leaving` and `UpgradeTree` walked a tree through a recursive iterator, an object per node yielded through every level above it, at every insertion and removal once any page in the process had defined a custom element: 650 MB of iterators a run. A walk with a reused stack now, which collects only the elements that need something (a callback, or a name or `is` value a definition may match).
- **Allocation on the UI thread**, a profiled default run each, before and after all but the last item: 35.8 → 33.0 GB (strings 15.3 → 15.0 GB, `JsValue[]` 4.17 → 3.49, `char[]` 1.69 → 1.26, `CssToken[]` 1.36 → 0.87, `StringBuilder` 0.45 → 0.19); gen0 GCs 1,286 → 1,145, gen1 564 → 557. The gen1 collections, three quarters of the pause, are set by what survives (§9, "W46, second step"), so fewer allocations shorten the pause little.
- **The score** (default run, three alternated pairs at a load average of 2–3, the commit before this step against it): 9.94, 9.72 and 9.94 before, 10.49, 10.29 and 10.49 after; Chromium 159 35.5 and 35.5 in the same session. Iteration 1 202–210 → 150–164 ms; CodeMirror 129–138 → 90–101 ms, Perf-Dashboard 321–330 → 277–281 ms, ES6 109–155 → 104–111 ms. The runs before W46's second step scored 9.51 and 9.33 in the same session.
- **Left open:** observable-plot measured 190–201 ms in the whole runs after against 170–181 before, but not alone (six alternated runs with Angular: 251 against 260 ms); Angular 217 against 200 ms in those, within their ±10 % spread. Neither the calls nor the work ahead changed it when turned off one at a time.
- **Server GC, measured for a decision** (not changed: the app's GC mode applies on os.net too, whose runtime it would need; the user's to decide): `DOTNET_gcServer=1` on the third step's build, three alternated pairs at a load average of 1–2: 12.47, 12.37 and 12.47 against 10.66, 10.76 and 10.71, the same peak resident memory (5.6 GB in both, most of it Blazor Native's leak above). Its gen1 collections are marked on several threads, which is where the pause goes (§9, "W46, second step").

**Strings, first step (2026-12-23): appends to a string binding accumulate, and a concatenation chain is one string.** The user's constraint: strings stay .NET `string` (Memory-Plan §4), so no rope or other second representation that values carry; what changed is compiled code's own storage. Profiled with `.tmp/w47/profile.cs` (Engineering-Notes, "Profiling Speedometer": allocation ticks by JavaScript function, by suite and by size class), the default run with the code cache off for names, against `e5ec079`.

- **Where the strings went:** 15.1 GB of the run's 32.4 GB on the page's thread were strings, 12.9 GB of them made by `Operators.Add`. 11.8 GB were appends to one string binding that copied it each time, quadratic in its length: jQuery's 7.5 GB (Handlebars 4's `each` helper, whose `execIteration` closure does `ret += fn(…)` on the helper's variable), TipTap's 2.9 GB (ProseMirror's `textBetween`, `text += …` in the callback given to `nodesBetween`), the ES6 suite's 0.76 GB (`show`'s `t += …` in a `forEach` callback) and the ES5 suite's 0.55 GB (`view = view + template` in a loop). Three of the four are closures appending to their parent's variable. Most of the rest were a chain's intermediates: Handlebars' compiled templates are one `return "<li …" + … + "…"` of 15 to 20 operands, each `+` a new string (jQuery 0.65 GB of strings under 4 KB).
- **String accumulators:** a function's `var` or `let` declared with a string literal or template that its own code appends to, or that a closure captures, gets a second slot beside its storage (the environment slot after it, or an IL local when nothing captures it; `Binding.Accumulates`, decided from the declaring function's own code, so every method of it and of its closures agrees, lazy, eager, cached or a fallback). An append made as a statement (`s += x`, `s = s + x`, `s = s + "…" + …`) marks the binding, evaluates the right side, and appends to a `StringAccumulator` there once the string reaches 256 characters; a read makes the string, once, and any other write drops the accumulator. The value read is a string throughout; the right side may read or write the binding meanwhile and still gets what concatenation gives (the accumulator only grows, so the length marked names the old value). Tests: `CompilerTests.StringAccumulatorsGiveWhatConcatenationGives` (every such interference, a generator, a TDZ, `for (let …)`, in eager, lazy and tier-0 compiles, and the allocation of 2,000 appends bounded: 1.2 GB before, under 64 MB now).
- **Chains in one concatenation:** `a + b + c + …` from its first string literal or template on is one `string.Concat` (of an array past four parts), each operand converted as it is evaluated (ToPrimitive with the default hint, then ToString), the operands before the literal added as values first; a template literal likewise. Test: `CompilerTests.Runs`' chain cases (the order of `valueOf` calls and the hints).
- **Allocation** (a profiled default run each, the code cache on, both built against Blazor Native's packages of `0484793`): 32.5 → 20.6 GB on the page's thread, strings 15.1 → 2.7 GB, `Operators.Add` 12.9 → 0.2 GB (the accumulators' own characters 0.27 GB); gen0 collections 1,124 → 582, gen1 524 → 521. The gen1 collections, three quarters of the pause, are set by what survives (§9, "W46, second step") and did not move. jQuery alone: strings 8.6 → 1.7 GB. YouTube's cold load (30 s headless, two runs each): 8.9 and 11.1 GB allocated → 2.3 and 2.2 GB, strings 7.0 and 9.3 GB → 0.4 GB (a function accumulating in a loop on the page's thread), its page's thread busy 3–9 % less; jsfiddle's cold load unchanged (its strings were 55 MB of 880 MB).
- **The score** (default run, three alternated pairs at a load average of 2–4): 10.07, 10.08 and 9.76 before, 10.20, 9.61 and 10.61 after, within the runs' spread. jQuery 284–293 → 209–259 ms, TipTap 165–175 → 96–127 ms; the other suites moved within their spread (Lit and Preact, slower in two of the whole runs, measured the same alone: 78–87 against 71–85 ms).
- **Gates** (a worktree at `e5ec079` with the change): `-t:Test` 441 of 441; test262 eager and lazy at their baselines; promote-at-1 at its baselines but for J15's `S7.4_A6.js` (strict), a timeout at a load average of 14–17, which passed alone with and without the change (4.4 s); `-t:Sites` GitHub with 0 engine errors; `-t:Bench` within noise of the commit before in the same session.
- **Never run on os.net** (Tech-Debt W45).

**Strings, second step (2026-12-23): the runtime's string paths.** What the first step left, by site in the same profile: `JSON.stringify` 0.47 GB (ES5's and ES6's stores save their whole list at every change), number-to-string conversions, one-character strings, event handler attribute names.

- **`JSON.stringify` writes one text:** every value was serialized as a string of its own, then joined into its parent's (each level copied again, and a key quoted, then concatenated with its value); now everything is written once into one builder, a member whose value turns out undefined cut back, a string with nothing to escape copied in one piece (`SearchValues`), an object's keys taken from its shape's cached list (the snapshot EnumerableOwnProperties asks for), integers written without a string.
- **Numbers to strings:** a fraction was formatted by .NET's round-trip form, then cut into digits and exponent and put together again (eight strings); .NET's "R" text is now returned when it is plain notation, which is JavaScript's for the same value, and an integer of either sign in the safe range is one string. Decimal digits alone (up to nine) are read without the general parse.
- **`Array.prototype.join`** converts the elements in order into a pooled array and makes one string of the summed length (`string.Join`), where a `StringBuilder` grew by chunks.
- **One-character strings** (a string's element, `charAt`, `at`, `split("")`, a one-character slice, a string iterator's step, `String.fromCharCode` of one) are shared for Latin-1 (`Conversions.CharToString`); .NET made a new one each time.
- **Names made once:** an element's event handler content attribute was looked up as `"on" + type` at every dispatch through it, and every realm made `"get " + name` and `"set " + name` for each of its thousands of accessors; both are now made once per name.
- **Allocation** (a profiled default run each, against the first step): 20.6 → 19.8 GB on the page's thread, strings 2.7 → 2.1 GB, gen0 collections 582 → 546; `JSON.stringify`'s frames left the profile's top thirty. YouTube's cold load: 2.24 → 2.10 GB, strings 0.39 → 0.25 GB.
- **The score** (default run, three alternated pairs at a load average of 2): 10.93, 10.75 and 10.24 with the first step, 10.42, 10.77 and 10.85 with this one, within the spread; ES5 80–87 → 63–80 ms, ES6 113–132 → 99–128 ms, the others within theirs.
- **Gates** (a worktree at `795eea6` with the change): `-t:Test` 440 of 441, Tech-Debt B6 failing and passing three runs alone; test262 eager, lazy and promote-at-1 at their baselines; `-t:Sites` GitHub with 0 engine errors; `-t:Wpt` at its baselines but for W55's flake; `-t:Bench` within noise of the first step's in the same afternoon. Rebased on `6a32b30` (Memory-Plan ME6), which changed another method of `Host.cs`: `-t:Test` 439 of 442, B6, C6 and W42 failing and each passing three runs alone.
- **Left** (Tech-Debt W46): the HTML parser's strings (Blazor Native's), accumulators' reads, `replace`'s and `JSON.parse`'s results, URL parsing at every read of `location`'s members, a frame's `src` and a message's origin (0.07 GB), and the gen1 pauses, which allocation did not move.
- **Never run on os.net** (Tech-Debt W45).
