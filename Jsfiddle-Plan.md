# Jsfiddle plan: jsfiddle.net works in the browser

A target-site plan, a companion to [Browser-Plan.md](Browser-Plan.md). Its stages, JF1 to JF6, take https://jsfiddle.net/ from "shows" to "works": code is typed into its three Monaco editors, Run shows the result, and the result's console reaches the page's console panel. HTML and CSS gaps are Blazor Native's and are fixed there, under its own instructions. The engine's and the web platform's gaps are this repository's. Performance comes last (JF6), once the site works.

## 1. Where it stands (2026-12-17, at `6591204`, headless at 1280×800)

The runs used `BNB_PAGE_PROBE` (Engineering-Notes) and `BLAZOR_NATIVE_HEADLESS_INPUT`.

- **The page shows.** The page chrome, the panel tabs and the "Start with a boilerplate" choices are drawn, with no script errors and no unhandled rejections. The probe sees three `.monaco-editor` elements and nine canvases.
- **The editors' size is decided by timing.** In one run the three editors were 514 × 294 px. In the next run they were 5 × 5 px inside 515 × 294 parents. `ResizeObserver` reports each target once, as it was laid out then (Tech-Debt W26), and Monaco's `automaticLayout` measures through it, so the editors' size depends on whether layout came before the first report.
- **An editor's line wraps at every word.** The HTML editor's content is one line ("1" is the only line number), but it is drawn one word per row in a narrow column. JF1 found the editor empty: the text is jsfiddle's notice, an overlay whose `width: max-content` Blazor Native did not read (fixed, §9).
- **The tokens are not coloured.** All text is one grey. JF1 found this is the notice, grey in Chromium too; code in the editors is coloured (§9).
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
| JF2 | `ResizeObserver` and `IntersectionObserver` observe every rendering update, by the spec's steps (W26's observer part) | `2-web`; a post-layout hook from Blazor Native if needed | The WPT `resize-observer` and `intersection-observer` subsets gain, and none are lost. jsfiddle's editors are at their panels' size in 10 of 10 runs. **Done 2026-12-17** (§9). |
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
- ~~Where observations read their sizes~~ **Decided in JF2:** after each update of the window's page, from the layout it has just made, through Blazor Native's existing `UiPage.AfterUpdate` (no engine change); layout is brought up to date again only after callbacks ran (§9).
- Whether `execCommand` goes beyond what editors use (formatting commands on `contenteditable`). Expected: no, filed in Tech-Debt.
- How far JF6 goes: the idle allocation and the input latency at least, and the rest by profile.

## 9. Results

(Filled in as stages close.)

**JF1 (2026-12-17): the editors' lines and colours.** Neither symptom was in the editors' own text: the editors were empty.

- **The line "wrapping at every word"** is jsfiddle's notice ("# [NEW] Cursor shaders …"), shown in an empty HTML editor. It is not a `.view-line`: it is a content widget, `div.codePlaceholder` with a `pre` in `white-space: pre-wrap`, absolutely positioned inside Monaco's `.contentWidgets`, a positioned box of 0 × 0. An auto width there shrinks to the min-content, one word a row, in Chromium too (a reduced page, `.tmp/jf1/abs.html`); jsfiddle's sheet gives the notice `width: max-content` (nested three deep: `body { & .monaco-editor .codePlaceholder { &.codePlaceholder_changelog { width: max-content } } }`) and `max-width` 466 px, and Blazor Native dropped `max-content` as an invalid width (its Tech-Debt E31). Nesting itself was read. Fixed there: the intrinsic sizing keywords as widths, minimums and maximums (Blazor Native Web-Pages-Plan WE24, reference page `76-sizing-keywords`). The `.view-line`s were never at fault: `nowrap` holds, and their width is `.view-lines`', which Monaco sets from the editor's size (1 px in a 5 × 5 editor, JF2's).
- **The grey** is the notice's colour, grey in Chromium too. The tokenizer runs and the colours apply: Monaco writes its `mtkN` rules as the text of a `<style class="monaco-colors">` (158 KB, set at run time, `media="screen"`), which the engine reads (a reduced page, `.tmp/jf1/tok.html`); with code in the editors (`https://jsfiddle.net/boilerplate/jquery`) the spans are `mtk10` `rgb(86, 156, 214)`, `mtk4` `rgb(156, 220, 254)`, `mtk12` `rgb(128, 128, 128)`, as Monaco's theme says.
- **Found on the way, fixed here:** `getComputedStyle` gave a plain `CSSStyleDeclaration`, so its properties by name (`s.color`, `s.whiteSpace`, `s['white-space']`) were undefined and only `getPropertyValue` read them; Web IDL's return type is `CSSStyleProperties`, which the inline style already was (`WindowImpl.getComputedStyle`; `DomBindingTests.ComputedStyleIsReadByPropertyName`, failing before).
- **Left:** Monaco adds some rules through `style.sheet.insertRule` (its decoration classes), and a `style` element has no `sheet` here, so they are skipped silently (Tech-Debt W13; Blazor Native's WR10).
- **jsfiddle** (headless at 1280×800, the browser built against the repacked packages; the editors sized by a probe standing in for JF2, which re-reports each `ResizeObserver` target 8 s after `observe`): the notice is 446 × 160 px (8 rows; Chromium 461 × 160, its monospace face wider) and drawn as in Chromium (`.tmp/jf1/after-sized.png`); the jQuery boilerplate's HTML panel shows its four lines on four rows, coloured (`.tmp/jf1/after-jquery.png`). Without the stand-in the editors are still 5 × 5 px in most runs (JF2), the notice 446 × 160 inside them. Chromium's: `.tmp/jf1/cdp.png`. The PNGs are not committed.
- **Gates:** Blazor Native (`26ea8ca`): `Test` 3,071 of 3,071, `UiReferenceCheck` 115 of 115, `Templates -p:TemplatesRun=true` 3 of 3, packages repacked as `0.1.0-dev`. Here, in a worktree at `c25ba08` with only this change (other stages' work uncommitted beside it): `Test` 323 of 323 (a first run 322 of 323, Tech-Debt J29's flake again, noted there); `Wpt` every one of the 17 subsets at its baseline, no drop and no gain; `Sites` GitHub shown with 0 engine errors. 1-javascript untouched, so no test262.

**JF2 (2026-12-17): the observers at every rendering update.**
- **Where the steps run (the §8 decision):** after each update of the window's page, which styles, lays out and paints the tabs' frames with it (Blazor Native's `UiPage.AfterUpdate`, there already, so no engine change and no repack). A pass of the UI loop runs the page's tasks and frame callbacks, then the update, then these steps, so a change a task makes is observed in the same pass and reported within the frame. The event loop subscribes (`EventLoopHost.OnUpdated`) only once something is observed, and asks for one frame then; an idle page still asks for none. A host with no such update (a page shown as a view, os.net's desktop tab) runs the steps after the frame callbacks of the frames it asks for. A post-layout hook was the plan's other option; the next frame against the last layout would have reported a frame late.
- **`ResizeObserver`** (Resize Observer §3.4, `css/RenderingObservers.cs`): gather active observations at a depth, broadcast, lay out again only after callbacks ran, gather deeper, then the loop-limit `ErrorEvent` ("ResizeObserver loop completed with undelivered notifications.") for what was skipped; the content, border and device-pixel content boxes, `contentRect` with the padding offset; the first observation always reported (0 × 0 too), and observing a target again with the same box keeps what was reported (as Chromium; the specification's reset made the depth loop report its error on pages that observe from a callback). The size is read from the engine's principal box in layout units, so an unchanged page compares numbers and allocates nothing.
- **`IntersectionObserver`** (Intersection Observer §3.2.8): the root (implicit, an element or a document), `rootMargin` parsed and serialised as the specification says (px or percent, one to four values, a `SyntaxError` otherwise), thresholds sorted and checked (`RangeError`), recomputed at each update: the target's bounding box clipped by the clipping ancestors on its containing block chain and by the root's rectangle grown by the margin, edge-inclusive; an entry when the threshold index or `isIntersecting` changes, delivered by a task, after the resize observers'. Below the lowest threshold is not intersecting, and the implicit root does not observe another document's target (both as Chromium). What is left is Tech-Debt W37.
- **jsfiddle** (headless, 40 s, the probe at 30 s): before, 3 of 3 runs had the editors 5 × 5 or 0 × 0; after, **10 of 10 runs** have all three editors at **514 × 293 in their 515 × 294 panels**, Monaco's observer called 7 times in each, no script error; five more runs after rebasing on JF1 the same. Allocated per frame after the first second (the whole loop, the page loading and the cursor blinking included) is bimodal, about 120–140 KB or 515–530 KB, with or without this stage: before, 364, 521 and 490 KB; after, 119–134 KB in the ten runs; rebased on JF1, 126, 522, 526, 518 and 528 KB, and JF1's commit alone 139 and 521 KB (editors 5 × 5). The observers are quiet once the page has loaded (32 intersection entries and 7 resize callbacks in its first 10 s, none after), so the rest is the page's own (JF6). The steps themselves allocate nothing on a page whose observations did not change (`RenderingObserverTests.AnUnchangedPageAllocatesNothingInTheRenderingSteps`: 0 B over 1,000 updates).
- **The web-platform-tests:** two new subsets, run with the engine's view (the runner's `@layout`, Engineering-Notes): `resize-observer` **41 of 88 → 68 of 98** and `intersection-observer` **194 of 500 → 241 of 512** (the old implementation measured with the same runner; totals grow as more tests reach their end), baselined. What still fails is mostly the runner's (scripts see no layout while the page is parsed, the window's named properties W22, frames, `idlharness.js`) and W37's gaps. Every other subset unchanged, no subtest lost: `wp1` 70, `dom` 4,197, `events` 535, `forms` 2,976, `history` 257, `url` 8,059, `fetch` 694, `xhr` 618, `encoding` 176, `webstorage` 1,283, `workers` 399, `webmessaging` 208, `mutationobserver` 130, `custom-elements` 862, `shadow-dom` 237, `images` 625, `canvas` 2,634.
- **Gates:** `-t:Test` green, 328 tests (new: `RenderingObserverTests`, 5, on a page `TestPage` lays out); `-t:Wpt` no loss; `-t:Sites` GitHub shown with no engine error. Never run on os.net (W37).
