# Jsfiddle plan: jsfiddle.net works in the browser

A target-site plan, a companion to [Browser-Plan.md](Browser-Plan.md). Its stages, JF1 to JF6, take https://jsfiddle.net/ from "shows" to "works": code is typed into its three Monaco editors, Run shows the result, and the result's console reaches the page's console panel. HTML and CSS gaps are Blazor Native's and are fixed there, under its own instructions. The engine's and the web platform's gaps are this repository's. Performance comes last (JF6), once the site works.

## 1. Where it stands (2026-12-17, at `6591204`, headless at 1280×800)

The runs used `BNB_PAGE_PROBE` (Engineering-Notes) and `BLAZOR_NATIVE_HEADLESS_INPUT`.

- **The page shows.** The page chrome, the panel tabs and the "Start with a boilerplate" choices are drawn, with no script errors and no unhandled rejections. The probe sees three `.monaco-editor` elements and nine canvases.
- **The editors' size is decided by timing.** In one run the three editors were 514 × 294 px. In the next run they were 5 × 5 px inside 515 × 294 parents. `ResizeObserver` reports each target once, as it was laid out then (Tech-Debt W26), and Monaco's `automaticLayout` measures through it, so the editors' size depends on whether layout came before the first report.
- **An editor's line wraps at every word.** The HTML editor's content is one line ("1" is the only line number), but it is drawn one word per row in a narrow column. Monaco places each `.view-line` absolutely inside `.view-lines`, which has `white-space: nowrap` (Monaco's own CSS), so our layout either loses `nowrap` there or shrink-wraps an absolutely positioned box whose width should come from `width: 100%` or its content. The cause is not yet traced. If it is layout, it is Blazor Native's.
- **The tokens are not coloured.** All text is one grey. Monaco's tokens are `span.mtkN`, coloured by a `<style>` element it writes at run time. The tokenizer may also not have run. Not yet traced.
- **Run navigates the whole tab.** Clicking `a#run` loaded `https://fiddle.jshell.net/_display/?editor_console=true` as the top-level page, which then failed: "Cannot show this file … is application/json". The form's `target` names the result `iframe`, but an `iframe` here is a document the engine resolves and draws, with no browsing context of its own. `HTMLIFrameElement` binds reflected attributes only: there is no `contentWindow` or `contentDocument`, the frame runs no scripts, and nothing can be navigated by name. Why the server answered JSON (missing fields, headers or the editors' text) is not yet known: compare with Chromium.
- **Missing APIs the editors use** (the probe's feature test): `document.elementFromPoint` and `elementsFromPoint`, `caretRangeFromPoint` and `caretPositionFromPoint`, `Element.setPointerCapture`, `releasePointerCapture` and `hasPointerCapture`, `document.execCommand`, `Intl.Segmenter`, `DOMMatrix`, `FontFace`, `CompositionEvent` and `visualViewport`. Also missing, but not needed by the editors: `window.open`, `BroadcastChannel`, `indexedDB`, `crypto.subtle`, `Element.animate`, `navigator.serviceWorker` and `SharedWorker`.
- **Cost:** the page was shown 4.3 s to 8.8 s after it was opened. Idle, it allocated **1.85 MB per frame**, against 472 B on the same page before Monaco started. Typed input was presented 273 ms after the key.

## 2. Goal and success criteria

A run headless, driven by `BLAZOR_NATIVE_HEADLESS_INPUT`, and then a person at a window, can do the following:

1. See the three editors at their panels' size every time, with their lines on one row each and coloured tokens.
2. Click into the JavaScript editor, type code (letters, Enter, Backspace, arrows), select with the mouse and with Shift+arrows, copy and paste. The editor shows the text and its cursor where expected.
3. Press Run and see the result frame show the HTML panel's markup, styled by the CSS panel and changed by the JavaScript panel, with the tab still on jsfiddle.net.
4. See `console.log` from the fiddle's code in the page's Console panel.
5. Do all of this on the device (os.net) as well as on the desktop. On os.net, a stage is "never run" until it has run there.

Perf (JF6) has its own criteria: idle allocation back to the bytes-per-frame range, a key press drawn within one or two frames, and the page shown in a time comparable to the other M1 sites'.

## 3. Options considered

### 3.1 The result frame

- **A. Scripted nested browsing contexts (recommended).** Each `iframe` gets a browsing context: its own window and realm, its own event loop or a share of its parent's, `contentWindow`/`contentDocument`, `parent`, `top` and `frames`, navigation by `src`, by `location` and by a form's or a link's `target`, and `load` events on the element. `postMessage` and `MessageEvent.source` work across frames. jsfiddle needs all of it, and so does most of the web: embeds, ads, OAuth pop-ins and payment forms.
- **B. Special-case the result frame.** This is not a browser, and it is rejected.

A cost to weigh: the frame's document is today resolved synchronously by the engine (Tech-Debt B4). A scripted frame has to be loaded asynchronously and navigated after the page is shown. It is the same work as B4's fix, and it needs Blazor Native's frame resolver to accept a document supplied later (Mirror-Plan's frames, Browser-Requirements WR36–WR38). If the engine lacks that, it is Blazor Native's work.

Same-origin access between frames (`contentDocument` across origins) follows the spec's origin check, but security is deferred (user decision). The check is kept where it is cheap and does not decide the design.

### 3.2 Observers

`ResizeObserver` and `IntersectionObserver` should run the spec's steps at each rendering update (HTML's "update the rendering": gather active observations, broadcast, repeat at deeper depths, then the loop-limit error). That means reading sizes after layout, from Blazor Native's laid-out boxes, at the frame callback the event loop already runs (`UiWindow.RequestAnimationFrame` runs before style and layout, so the observation needs a point after layout, or the next frame's). Whether the engine offers a post-layout hook, or the observations run at the next frame's start against the previous layout, is decided at implementation time. Either is spec-shaped enough, as long as a size change is reported within one frame and an unchanged size costs no allocation.

### 3.3 Editor input

Monaco reads the DOM to map points to text. Its hit testing uses `caretRangeFromPoint` (or `caretPositionFromPoint`), with `elementFromPoint` as a fallback. Its drags use pointer capture. Its typing goes through a hidden `textarea`: `keydown` (with `key`, `code` and `keyCode`), `beforeinput`, `input`, the composition events, and the textarea's `selectionStart` and `selectionEnd`. Copy, cut and paste use the clipboard events and `execCommand` as a fallback. Each of these is a small binding over Blazor Native's hit testing, text positions and input. What the engine does not expose (hit testing to a text offset, for example) is a Blazor Native requirement.

`Intl.Segmenter` is the engine's, and is limited to one locale by the user's decision: grapheme segmentation from the BCL's `StringInfo` and text elements, and word segmentation from Unicode's default word-boundary rules (UAX #29). It is not dictionary-based.

## 4. Key design decisions and constraints

- **Fix the general mechanism, never the site.** No code may name jsfiddle or Monaco. Every gap gets a reduced test page or a web-platform-test, and jsfiddle is the integration proof.
- **Layout and CSS bugs go to Blazor Native,** reduced to a page that shows the same failure. They are fixed there, with its gates, and its packages are repacked as 0.1.0-dev.
- **The probe and the headless input are the proof.** Each stage's results record the probe's lines and the PNGs. Where an interaction cannot be expressed in headless input, the headless input is extended in Blazor Native rather than skipped. For example, letters in `key`, which is noted as missing in Engineering-Notes ("Headless input has no Ctrl+A").
- **Compare with Chromium** (`/usr/bin/chromium-browser --headless=new`, Engineering-Notes) for what the site sends and receives, the Run form's POST above all.
- **Situational extras go to Tech-Debt** by the QOL rule. Examples: `DOMMatrix`, `FontFace`, `visualViewport` and `window.open`, unless a stage finds jsfiddle needs them.

## 5. Stages

| Stage | What | Where | Gate |
|---|---|---|---|
| JF1 | Monaco's line layout: one row per line (the `nowrap`/absolute-width cause), and the tokens' colours (runtime `<style>` rules for `mtkN`, or the tokenizer not running) | Blazor Native for layout and CSS; this repository if it is the bindings (for example `CSSStyleSheet.insertRule` on a `<style>`) | A reduced page matching Chromium in UiReferenceCheck. jsfiddle's HTML editor shows its line on one row, coloured. |
| JF2 | `ResizeObserver` and `IntersectionObserver` observe every rendering update, by the spec's steps (W26's observer part) | `2-web`; a post-layout hook from Blazor Native if needed | The WPT `resize-observer` and `intersection-observer` subsets gain, and none are lost. jsfiddle's editors are at their panels' size in 10 of 10 runs. |
| JF3 | Editor input: `elementFromPoint`, `elementsFromPoint`, `caretRangeFromPoint` and `caretPositionFromPoint`; pointer capture; `keydown` and `keyup` with the right `key`, `code` and `keyCode` (W22's keyup); `beforeinput`, `input` and composition on a `textarea` and its selection; `execCommand` for copy, cut, paste, `insertText` and `delete`; the clipboard events; `Intl.Segmenter` | `2-web`, `1-javascript` (Segmenter); Blazor Native for hit testing and headless letters | WPT subsets for each (`cssom-view` elementFromPoint and caret, `pointerevents` capture, `uievents` keys, `editing` execCommand, test262 `intl402/Segmenter` for the one locale). Headless: click into the JS editor, type, select and paste, and the probe reads the text back from Monaco's model. |
| JF4 | Scripted frames: a browsing context per `iframe`; `contentWindow`/`contentDocument`; `parent`, `top`, `frames` and named access; navigation of a frame by `src`, `location` and a `target`ed form or link; the element's `load`; cross-frame `postMessage` with `source`; frames loaded asynchronously (closes B4) | `2-web/scripting`, `3-browser/app`; Blazor Native for frames supplied later | The WPT `html/browsers` and `webmessaging` subsets gain, none lost. A local page posting a form into a named frame, and frames messaging each other, in the app tests. jsfiddle's Run leaves the tab on jsfiddle.net and the result frame shows a fiddle. |
| JF5 | End to end: the Run POST as Chromium sends it, the result frame's console reaching the Console panel, and whatever JF1–JF4 left that jsfiddle meets. On the device too. | as found | Headless: type HTML, CSS and JS, Run, and the PNG shows the styled result and the console line. The same on os.net, recorded in the results. |
| JF6 | Performance, once JF5 is green: the 1.85 MB per frame while idle (the cursor's blink restyling or relayouting the page?), input to presented time, and time to shown | wherever the profile points | Idle allocation in bytes per frame. Key to presented time within two frames on the desktop. Time to shown recorded on the desktop and on the device. Each against the numbers in §1. |

JF1, JF2 and JF4 are independent of each other. JF3 is independent too, except that its headless proof needs JF2's sized editors. JF5 needs all four.

## 6. Risks and failure modes

- **Frames reach everywhere.** Realms per frame, event loops, `window` identity (`WindowProxy`), navigation and history per frame, unload. The stage may split: JF4a for contexts and `contentWindow` and `postMessage`, JF4b for navigation by target. The cut is decided when the work starts.
- **Hit testing to a text offset** may not exist in Blazor Native. If not, it is a requirement there and JF3 waits on it.
- **Observers at every frame** must cost nothing when nothing changed. An idle page must stay idle (Browser-Plan: "an idle page still costs nothing").
- **Monaco tolerates missing APIs** by feature detection, so a gap can show only as wrong behaviour, not as an error. The probe's feature list and Chromium's behaviour are the reference.
- **The site changes under us.** jsfiddle is live. A failure that is jsfiddle's own (an A/B test, a server error) is recorded, not chased.
- **os.net:** frames add realms per page (Tech-Debt C41/C42 on contexts stuck `Unloading`), and the device's link is 100 Mb/s.

## 7. Test intentions

- **Each gap:** a reduced page or a WPT subset that fails before the fix and passes after it.
- **The editors:** sized, one row per line, and coloured, on every run, not just one.
- **Typing:** reaches Monaco's model, checked through the probe, not just pixels.
- **Run:** the tab's URL is unchanged, the frame's document is the fiddle's, and its `console.log` shows in the panel.
- **No losses:** the gates in Browser-Plan §6 do not regress (Test, Wpt, test262, Sites), nor do Blazor Native's (Test, UiReferenceCheck, Templates) when it is touched.

## 8. Open decisions

- One event loop per frame, or a page's frames sharing one. HTML allows both within an agent. Decided in JF4.
- Where observations read their sizes: a post-layout hook, or the next frame against the last layout. Decided in JF2.
- Whether `execCommand` goes beyond what editors use (formatting commands on `contenteditable`). Expected: no, filed in Tech-Debt.
- How far JF6 goes: the idle allocation and the input latency at least, and the rest by profile.

## 9. Results

(Filled in as stages close.)
