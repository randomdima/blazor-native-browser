# Speedometer plan: Speedometer 3.1 runs to a score in the browser

A target-site plan, a companion to [Browser-Plan.md](../Browser-Plan.md), modelled on [Jsfiddle-Plan.md](../Jsfiddle-Plan.md). Its stages, SM1 to SM4, take https://browserbench.org/Speedometer3.1/ from "shows" to "runs every default suite to completion and shows a score", with each workload doing the work it is driven to do. Correctness comes first; speed is recorded as a baseline at the end (SM4) and only obvious blockers are optimised. HTML and CSS gaps are Blazor Native's and are fixed there, under its own instructions. The engine's and the web platform's gaps are this repository's.

## 1. Where it stands (2026-12-18, at `fb48d98`, headless at 1280×800)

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
| SM1 | The runner: a frame's initial `about:blank` `load` within its insertion (HTML §4.8.5); `URL.createObjectURL` and `revokeObjectURL` with a blob URL store that `fetch` and XHR read (File API §8) | `2-web` | `FrameTests`, `BinaryWebTests` (each failing before); the WPT `browsers` and `fetch` subsets lose nothing. The ES5 TodoMVC suite completes and the score shows. |
| SM2 | The three failing suites: `Charts-observable-plot`'s `instanceof`, `React-Stockcharts-SVG`'s missing element, `Perf-Dashboard`'s iteration error | as found | Each suite alone completes with no error in page or frame; each cause has its reduced test. |
| SM3 | Correctness: each default suite's DOM after each step against Chromium's, and what differs fixed | as found | The probe's facts equal Chromium's for every step of every default suite. |
| SM4 | The whole run and its baseline: the default 20 suites at 10 iterations, the score and per-suite means; Chromium's on the same machine; obvious blockers only | as found | The run completes with a score and no uncaught error; the numbers recorded in §9. |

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

None yet.
