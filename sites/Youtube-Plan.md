# YouTube plan: youtube.com is usable, and a video plays

A target-site plan, a companion to [Browser-Plan.md](../Browser-Plan.md), modelled on [Jsfiddle-Plan.md](Jsfiddle-Plan.md). It covers three levels, each with its own goal and stages:

1. **Home and search:** the home page and the search results render and can be used.
2. **Watch page:** the player's chrome, the comments and the recommendations render.
3. **Playback:** a video plays, with its sound.

The work goes through general mechanisms. HTML and CSS gaps belong to Blazor Native and are fixed there. Missing hardware and drivers belong to os.net. Nothing has been built yet: this document is the review (2026-12-18), and the user decides what starts.

## 1. Where it stands (2026-12-18, at `9cea2a1`, headless at 1280×800)

### 1.1 How it was looked at

- **Runs:** the browser headless with a fresh `--Browser:Profile` per run. Each run injected a probe at 0 s (`BNB_PAGE_PROBE`), which recorded:
  - errors and rejections, `console.error` and `console.warn`;
  - every `fetch` and XHR that failed;
  - about 170 globals and members, tested for presence;
  - the DOM's state at set times;
  - each `MediaSource.isTypeSupported` question and each `addSourceBuffer`.
- **Reference:** Chromium 159 headless, run over the DevTools protocol with the same probe.
- **What was run:**
  - most runs used a worktree at `9cea2a1` with one diagnostic line not committed: the stack trace added to the console's "Uncaught (browser)" line;
  - the first two runs used the main tree's build;
  - CPU profiles came from Jsfiddle-Plan JF7's EventPipe program (Engineering-Notes, "Profiling a page load").
- **Location:** the machine's address is in Poland, so YouTube shows its EU consent dialog to a fresh profile, in Chromium too.
- **Getting past one blocker:** to see what lies behind a blocker, a probe stood in for the missing feature, as Jsfiddle-Plan JF1 did. Each stand-in is named where it was used.
- **Evidence:** all of it is under `.tmp/yt/`, which is not committed:
  - probes: `probe*.js`, `standins.js`, `standin-request.js`, `mse.js`, `diag*.js`;
  - Chromium's driver: `cdp.mjs`;
  - logs and frames: `home*`, `search*` and `watch*` `.log` and `.png`;
  - Chromium's runs: `chr-*/shot.png` and `chr-*.log`;
  - profiles: `prof/p1.txt` to `p3.txt`;
  - reduced pages: `pages/t1.html` and `t2.html`.

### 1.2 Level 1: home and search

**Today the page stays at YouTube's grey skeleton** (`home1.png`). Two script failures stop the app before its root element `ytd-app` is defined:

- **`Cannot read properties of undefined (reading 'prototype')`** in `webcomponents-all-noPatch.js`:
  - Shady DOM's polyfill patches the prototypes of `Text`, `Comment`, `CDATASection` and `ProcessingInstruction`;
  - the last two interfaces do not exist here (Tech-Debt W12);
  - the polyfill then stops halfway.
- **A rejection reading `[Symbol.iterator]` of undefined** in the base module: its polyfill check calls `Array.from(document.scripts)`, and `document.scripts` is not bound.

**With stand-ins for those three names, more failures follow, one after another:**

- `HTMLVideoElement` is not defined:
  - a class decorator names it as a type;
  - `video` is not bound (W28), and `document.createElement('video')` gives an `HTMLUnknownElement`, which Chromium does not.
- `AnimationEvent` is not defined (W31); `TransitionEvent` is the same gap.
- Every load takes about 50 s before the page is shown (§1.5).
- After the page is shown, the UI thread was busy for 75 s (§1.5).

**With seven stand-ins, YouTube's app runs:**

- the stand-ins:
  - the five interfaces above;
  - `document.scripts`;
  - large `data:` URLs given to `Request` turned into `blob:` URLs;
- the masthead, the search box and the consent dialog are drawn, close to Chromium's (`home8.png` against `chr-home/shot.png`);
- the watch page's DOM is Chromium's size: 5,749 elements against 5,740, and the 20 recommendation lockups are there.

**What is still wrong, with the stand-ins:**

- **The consent dialog cannot be clicked:**
  - the backdrop (`tp-yt-iron-overlay-backdrop`, fixed, z-index 2201, a child of `body`) is painted over the dialog (`tp-yt-paper-dialog`, fixed, z-index 2202, inside `ytd-app`), and it takes the click;
  - the dialog is not limited to the viewport's height, so its buttons fall below the fold;
  - each consent button is drawn twice: 5 buttons, where Chromium has 3;
  - clicked by script, "Reject all" works: the dialog closes and the search page's chips show (`search4.png`).
- **Search results do not show:**
  - `ytd-two-column-search-results-renderer` keeps its `hidden` attribute, and `ytd-app` never gets `mini-guide-visible`;
  - the mini guide keeps `disable-upgrade` and `hidden`;
  - only 4 of `ytInitialData`'s 22 items are stamped, where Chromium stamps 22.
  - So the app's responsive and rendering state never settles. The causes are not yet known; the leads are §1.4's template contents, `MediaQueryList` firing no `change` (W26), and the idle and frame scheduling (§1.4).
- **The home page itself shows no videos in Chromium either:** for a fresh profile with history off, YouTube's home shows "Your YouTube history is off". The search results page is level 1's real test.
- **Polymer warns:** "couldn't decode Array as JSON: [[data.…]]", which Chromium never prints (§1.4).
- **Thumbnails** are JPEG and WebP, which Blazor Native does not decode (its E44).

### 1.3 Level 2: the watch page

With the stand-ins, `https://www.youtube.com/watch?v=aqz-KE-bpKQ` shows:

- the title, the channel, the description box and the comments' skeleton;
- the recommendations, in the wrong place (`watch1.png` against `chr-watch/shot.png`).

**What is wrong:**

- **`/youtubei/v1/next` answers 400,** and so do `/youtubei/v1/att/log` and `/youtubei/v1/log_event`:
  - YouTube gzips these JSON bodies itself and sends `Content-Encoding: gzip`;
  - the network layer adds a request's headers to `HttpRequestMessage.Headers` only (`WebNetwork.cs`), where .NET silently refuses content headers;
  - the server therefore received gzip bytes it took for JSON: "Invalid JSON payload received… \u001f\b";
  - Chromium's same requests get 200.
  - `next` carries the comments and the continuation of the recommendations. `att/log` is the BotGuard attestation (§6).
- **The player is 640 × 0** where Chromium's is 873 × 491:
  - `#player-container-inner` gets no `padding-top`; Chromium resolves it from the custom properties as 491 px;
  - the columns are 656 and 608 px wide, against Chromium's 889 and 360;
  - `getComputedStyle(...).getPropertyValue('--ytd-watch-flexy-width-ratio')` is empty here and "16" in Chromium.
  - Whether the rule fails to match (Shady CSS's `style-scope` classes and attribute selectors) or fails to compute (`calc()` over `var()`, a flex basis of `1e-09px`) is for a reduced page to settle.
- **A `PlayerProxy error in method call` rejection** comes from the player API, which has no media element behind it.
- **The player says "Your browser can't play this video"**: there is no `MediaSource` and no playing `video`.

### 1.4 Defects found on the way

| Defect | Layer | Evidence |
|---|---|---|
| **The URL parser is quadratic in an opaque path and a fragment.** `WebUrl.BasicParse` appends each code point with `string +=`. A `data:` URL of 350 K characters (YouTube hands `ytInitialData` to `new Request` as `data:application/json;base64,…`) held the UI thread for 75 s and allocated about 600 GB. | browser (`2-web/common/…Url/WebUrl.cs`) | `pages/t1.html`: `new URL` of a 270 K `data:` URL takes 4,190 ms here and 0 ms in Chromium; `prof/p2.txt`, `p3.txt` |
| **Request content headers are dropped:** `Content-Encoding`, `Content-Language` and the rest. Only `Content-Type` reaches the content. | browser (`2-web/network/…/WebNetwork.cs`) | the 400 bodies in `watch4.log` |
| **A `template`'s contents belong to the main document,** not to an inert owner document. `template.content.cloneNode(true)` therefore upgrades the custom elements in the clone: once here, never in Chromium. Polymer clones template contents, so elements are constructed with their `[[binding]]` attributes, which explains the warnings, and possibly the doubled buttons. | Blazor Native (its E29) and the bindings | `pages/t2.html`: `ownerDocument of content === document` is true here, false in Chromium |
| **An event listener runs with no realm entered.** "Uncaught (browser) InvalidOperationException: no JavaScript realm is active on this thread" is raised from `Realm.Current` under `Operators.GetPrimitive`. The listener is called from `EventTargetImpl.Invoke` by host code that did not enter the page's realm. | browser (`2-web`) | `home5.log`, with the stack |
| **`requestIdleCallback` does not wait for an idle period.** A callback that asks again is called again at once: 865,191 times in 2 s, each told 50 ms remain. Chromium called it once in the same 2 s, and ran `requestAnimationFrame` 123 times where this browser ran it 50. | browser (`2-web/scripting`) | `watch3.log` and `chr-watch-diag3.log`, `diag3:` lines |
| **`getComputedStyle` gives no custom properties** (`getPropertyValue('--x')` is empty). | browser (W13) | `diag3:` lines |
| **Missing:** `document.scripts`, `CDATASection`, `ProcessingInstruction`, `HTMLVideoElement`, `AnimationEvent`, `TransitionEvent`, `CompressionStream`. Without `CompressionStream`, YouTube gzips in script. | browser | the probe's list (`home1.log`) |

### 1.5 Cost

**About 50 s before the page is shown.** The profile in `prof/p1.txt` shows one JIT compilation taking **45.0 s** on the parser's thread: `Batch951::js:anonymous#0`, the body of the app module's wrapper function.

- YouTube's `m=late,app` script is 9.8 MB. It is one immediately-invoked function wrapping 510 `try` blocks, Closure Compiler's module pattern.
- It is a function called once, not a top level, so JF6's rule (top levels at tier 0) does not apply. It is one method however long: Tech-Debt J36's case at ten times the size.
- The code cache does not help: the JIT is the cost, and it is paid again on every load.
- The base module's wrapper took 0.83 s.
- Everything else before "shown" took about 5 s.

**Which bundle the user agent gets:**

| User agent | Module set | Player |
|---|---|---|
| This browser's (`… BlazorNativeBrowser/0.1`) | ES5 (`…es5.O`, `player_ias`) | ES5 |
| A Chrome or Firefox string | ES2021 (`…2021.O`) | `player_es6` |

The ES5 code is larger and transpiled.

Chromium with this browser's user agent string still renders the site, so the string is not a blocker. With it, Chromium fetches 13 `googlevideo.com` URLs with made-up hosts, which fail. This browser fetched them too and got 403s; it is likely YouTube probing an unknown client.

### 1.6 Level 3: playback in Chromium, the reference

A normal video uses no EME. `requestMediaKeySystemAccess` was never called on a watch page, and `streamingData` has no DRM fields.

**How the media arrives:**

- The player response has **no progressive formats** (`formats` is empty) and no URL or `signatureCipher` on its 40 adaptive formats: they are 9 VP9, 8 AV1, 7 H.264, 9 Opus, 5 AAC, 1 E-AC-3 and 1 AC-3.
- Media arrives only through YouTube's server-driven streaming: `serverAbrStreamingUrl`, POST requests to `videoplayback`, answered with `application/vnd.yt-ump`.
- The player itself parses that response and feeds MSE.

**Steering by what is reported supported.** The probe made `isTypeSupported`, `canPlayType` and `decodingInfo` deny some codecs in Chromium:

| Reported supported | Source buffers the player made |
|---|---|
| Everything (Chromium's default) | AV1 in MP4 (`av01.0.04M.08`) and Opus in WebM |
| AV1, H.264, AAC and AC-3 denied | VP9 in WebM (`vp09.00.51.08…`, profile 0, 8-bit) and Opus in WebM |
| VP9, AV1 and Opus denied | H.264 in MP4 (`avc1.4D401F`) and AAC in MP4 (`mp4a.40.2`) |

- Two fresh uploads with 20 and 84 views behaved the same: AV1 and Opus by default, VP9 and Opus when AV1 and H.264 were denied (`chr-low-*.log`).
- So **YouTube can be steered to VP9 and Opus, both royalty-free,** on every video sampled.
- One web report from 2021 says videos under about 3,000 views were H.264 only. That no longer held for the two sampled, but it stays a risk (§6).

**The player's capability checks:**

- It asks `isTypeSupported` 36 different questions, including junk parameters (`width=99999`, `eotf=catavision`, `cryptoblockformat=invalidformat`). Chromium answers true to most of them.
- It calls `navigator.mediaCapabilities.decodingInfo` once.
- It never calls `canPlayType`.

**What this browser has:** `MediaSource`, `SourceBuffer`, `TimeRanges`, `MediaError`, `VideoFrame`, `AudioContext` and `navigator.mediaCapabilities` are all missing. `HTMLMediaElement` is creation and reflection only (W28). `URL.createObjectURL` cannot take a `MediaSource` (W43).

## 2. Goal and success criteria

Each goal is met headless first, driven by `BLAZOR_NATIVE_HEADLESS_INPUT`, then by a person at a window. Each also runs on the device, by the rule that work is "verified on target".

1. **Level 1:**
   - A fresh profile shows the consent dialog as Chromium does.
   - A click on "Reject all" closes it.
   - The search results page shows at least the items `ytInitialData` holds, with thumbnails, titles and channels laid out as in Chromium.
   - Typing a query into the search box and pressing Enter shows new results, without a full page load.
   - Clicking a result opens its watch page.
   - The page is shown within about 2× Chromium's time on the development machine; today it is 50–60 s against about 3 s.
   - No script error in the page that Chromium does not have.
2. **Level 2:** a watch page shows:
   - the player at Chromium's size, with its controls drawn;
   - the title, the channel and the description;
   - the recommendations column in its place;
   - the comments once scrolled to;
   - `next`, the comments' continuation and the logging endpoints all answering 2xx.
3. **Level 3:**
   - Big Buck Bunny (`aqz-KE-bpKQ`) and one fresh upload play from the start at 720p for 60 s, VP9 and Opus;
   - frames are presented at the video's rate within the budget's drops, and audio is heard on the desktop;
   - seeking, pause, resume and a quality change work;
   - A/V offset within ±45 ms;
   - 1080p30 plays on the desktop without dropping more than 1 % of frames;
   - on os.net, video plays, and so does audio once os.net has an audio driver.

## 3. Options considered

### 3.1 The 9.8 MB function (level 1's cost)

**Where the 45 s went** (YT2, measured before choosing; `DOTNET_JitTimeLogCsv` gives the JIT's phases per method on the shipped runtime, Engineering-Notes "The JavaScript engine"):

- **Not the parse, not our emission:** the app script through `JsBench one` (the module object stubbed) took 0.45 s to pre-parse, 0.26 s to parse, 0.18 s to analyse and 1.4 s to emit 7.0 MB of IL; the JIT took 44 s.
- **The JIT's GC-information encoding:** the wrapper's one method (7,037,397 bytes of IL, compiled at minimal optimisation as its size makes CoreCLR do) cost 165 G cycles, 92.8 % of them in the phase "Emit GC+EH tables"; register allocation was 3 %, everything else under 2 % each. Without that phase the JIT would have taken about 3 s, 0.4 µs a byte.
- **It grows with the square of the method's size:** prefixes of the wrapper took 0.84 G cycles at 327 KB of IL (38 % in that phase) and 3.1 G at 739 KB (62 %). A synthetic wrapper of call statements, no `try`: 0.05, 0.19, 0.71 and 2.9 G cycles in that phase at 5,000, 10,000, 20,000 and 40,000 statements. With a `try` every 20 statements it was 16 times as large (2.9 G at 10,000, 11.6 G at 20,000), but the number of `try` regions hardly mattered (250 or 1,000 at 20,000 statements: 10.9 or 11.6 G), and YouTube's wrapper with its 510 `try` blocks removed cost the same 163 G.
- **J36's two leads were not the cause:** 40,000 GC-tracked `JsValue` locals (one per statement) cost no more than 10; the basic blocks (2,832) did not decide it either.
- **So a method's size is the cliff, and bounded methods remove it.** The cost per method stays near-linear below about 50 KB of IL (the GC phase was a few percent there).

**Options:**

- **A. Split long statement lists at compile time (chosen, built at YT2).** Tech-Debt J36's fix, extended from top levels to any function:
  - a function's, script's or module's statement list longer than twice `CompileOptions.ChunkChars` (2,048 characters of its parse, so a skipped function's body does not count) runs as chunks of about that size: arrow-like functions with an empty scope whose parent is the list's scope, made and called in order, each compiled at its first call;
  - the list's scope's bindings all live in its environment, so a chunk reaches them as a closure does; `this`, `arguments` and `new.target` are the function's, as for an arrow; a chunk returns the hole when it runs to its end and any other value when a `return` in it ran, which its caller then returns; a script's chunk returns its completion value instead;
  - a long block, `try` or `if` statement in such a list is opened: its long blocks are split in turn, so the wrapper's 510 `try` blocks (one of them 2.9 MB of IL) are no single method either; loops, `switch` and labelled statements are never opened, since a `break` or `continue` could then target a statement outside a chunk;
  - past 32 chunks, runs of chunks are grouped into chunks that call them, so a list of any length gives methods of bounded size;
  - not split: generators and async functions (a suspension cannot cross a chunk's call), constructors (`super()` binds `this`), code with its own `with` or direct `eval`, sloppy code with Annex B block functions, and eval code;
  - a chunk's frame stands for its function's in error stacks; the code cache keeps the link.
  - **Chunks are emitted ahead** (`ChunkPrefetch`): once a function with chunks is emitted, one thread emits its chunks in source order under the unit's lock, and two have the JIT compile them, so the page's thread mostly finds the next chunk ready.
- **B. Interpret the wrapper's body, or its cold top-level statements.** Rejected: the user ruled out interpreters (CLAUDE.md, "Direction"). Compiling each chunk at its first call is the compiled form of "lazily compile what runs".
- **C. Rely on the code cache.** Rejected: an image holds IL, and the JIT is still paid every load.
- **D. Lazy inner function bodies.** Already so: of the script's 22,708 functions, 24 were compiled before the wrapper ran. The cost was the wrapper's own body.
- **E. Make the method cheaper for the JIT** (fewer GC slots, fewer temporaries, no `try`): measured above, neither changes the square; only the size does.
- **F. Ask the JIT for less** (a different interruptibility, or skipping the GC phase's work): no per-method switch exists, and the encoding is needed.

### 3.2 Which codecs to report and implement (level 3)

- **A. VP9 profile 0 and Opus only (recommended):**
  - both are royalty-free;
  - §1.6 shows YouTube chooses them when AV1 and H.264 are not reported;
  - both arrive in WebM, so one demuxer suffices;
  - `isTypeSupported` and `canPlayType` answer true for exactly what decodes, and the junk parameters as Chromium answers them (unknown parameters ignored), so the player's checks keep their meaning.
- **B. Add AV1:**
  - it is what YouTube prefers for Chromium, and it saves bandwidth;
  - but no mature managed decoder exists (§3.3);
  - and AV1's software decode costs about 2–3× VP9's.
  - Later, if the user wants it.
- **C. H.264 and AAC:**
  - managed decoders exist (§3.3);
  - but both are patent-encumbered: H.264's pool still lists patents into 2030, and AAC is still licensed by Via LA;
  - §1.6 found them unnecessary on the videos sampled.
  - Not recommended without the user's decision (§8).

### 3.3 Where decoders come from (managed, by os.net's rule)

Every candidate below was found by a web survey on 2026-12-18 and **must be checked again before even a spike**: the package, its licence file, whether it ships native binaries, and its build targets (CLAUDE.md, "Licences").

| Codec | Candidate | Licence | Notes from the survey |
|---|---|---|---|
| VP9 | SIPSorcery.VP9 (in `sipsorcery-org/sipsorcery`, `src/Codecs/SIPSorcery.VP9`) | BSD-3-Clause, with libvpx's licence and its patent grant | A managed port of libvpx 1.14. Profiles 0 and 1, 8-bit; bit-exact on 49 conformance streams. 1080p in 9.7 ms a frame on one core with `Vector128` (i9-10900), 3.2 ms on 4. 62 ms without SIMD. Unsafe code. New: released Nov–Dec 2026. |
| VP9 | libvpx's C through os.net's D91 (C compiled to IL through wasm) | BSD-3-Clause plus its patent grant | The decoder's C without its assembly; speed unknown, likely far below the SIMD port. |
| Opus | Concentus (`lostromb/concentus`) | BSD-3-Clause (libopus') | A managed port of libopus 1.1.2, fixed-point, bit-exact; 40–50 % of libopus' speed, far above real time. |
| Opus, AAC, H.264, containers | ManagedCodecs (`bisforboman/ManagedCodecs`) | MIT | Pure managed. H.264 runs at 1.4–3× FFmpeg's time. Its Opus, WebM, Matroska and fragmented MP4 readers are relevant even if its H.264 and AAC are not used. |
| AV1 | none mature | — | dav1d and rav1d are BSD-2-Clause and could be ported. libaom is BSD-2-Clause with the AOM patent licence, which adds defensive termination, reciprocity and a conformance condition. |
| AAC | FDK-AAC | — | Rejected: its licence adds conditions (no patent grant, renaming of modified versions). |
| WebM/EBML | NEbml | MIT | No dependencies; or a demuxer written here (WebM's subset for MSE is small). |

**Patent grants with conditions:** libvpx's grant ends if the licensee sues over the implementation; the AOM licence has defensive termination, reciprocity and a conformance condition. Whether such grants count as "further conditions" under the rule is the user's call (§8). The copyright licences themselves are permissive.

**Recommendation:**

- spike SIPSorcery.VP9 and Concentus as packages if their checks pass, else port them;
- write the WebM demuxer for MSE here, small and spec-shaped;
- keep the decoders behind an interface that names no package, so a port or a GPU path can replace them.

### 3.4 Where the media pipeline lives

- **A. Split by what is web-specific (recommended):**
  - **this repository:** `HTMLMediaElement`, MSE, demux and decode, all of the web platform's model, in a `2-web/media` slice;
  - **Blazor Native, as requirements:** a replaced box that presents frames a producer supplies, and an audio sink;
  - **os.net:** the audio driver.
  - This follows "HTML and CSS belong to Blazor Native" and "portable .NET above the platform layer".
- **B. The whole pipeline in Blazor Native,** as a media engine its apps could use. Larger in scope, and nothing there asks for it yet.

### 3.5 Presenting frames

**Recommended:** upload decoded Y, U and V planes as three 8-bit textures and convert to RGB in the renderer's shader. This is a Blazor Native requirement: a video box with a frame queue keyed by presentation time.

- The conversion on the GPU is nearly free.
- On the CPU it would cost about 2–4 ms a 1080p frame even with SIMD.
- Vulkan Video's decode extensions (VP9 since 2025, AV1, H.264) are fixed-function and driver-dependent. They are not IL on os.net and are not needed at 1080p; they are a later option only if a measured budget demands it.
- Moving the inverse transforms and loop filters to compute shaders is research, not planned.

### 3.6 Audio output

**Recommended:** an audio sink in Blazor Native's platform layer: buffers of PCM at a rate, and a clock that reports what has been played, which is the A/V sync master.

- **Desktop:** the platform's output; which API (PipeWire, PulseAudio or ALSA, through their C libraries on the desktop only) is decided there, licences checked.
- **os.net:** HD Audio, os.net's Hardware-Plan H10, not started. Until it exists, a silent sink that advances its clock in real time, as os.net's OpenAL device does, lets video play there.

## 4. Key design decisions and constraints

- **Fix the general mechanism, never the site.** No code names YouTube, its domains or its elements. Each gap gets a reduced page or a web-platform-test, and YouTube is the integration proof.
- **No user-agent tricks in code.** The user-agent string is one product decision (§8), not a per-site switch.
- **Answer capability queries truthfully:** report exactly what decodes, and follow Chromium's handling of parameters the browser does not know.
- **No SABR or UMP code in the browser.** The player's own script does that; the platform supplies:
  - `fetch` with binary request bodies;
  - binary response bodies, read as a stream once W18's streaming lands;
  - MSE.
- **The JavaScript engine runs the player's signature, `n` and BotGuard code as it is.** A wrong result there shows as 403s or throttled media, not as an error. These paths are tested against Node (§7).
- **Never sign in to a Google account; the consent dialog is answered by a click, never by setting its cookie.**
- **Layout and CSS bugs go to Blazor Native,** each reduced to a page that shows the same failure, and fixed there with its gates (UiReferenceCheck against Chromium); packages repacked as before.
- **Media's threads:**
  - demux and decode run off the UI thread;
  - presentation is paced by the compositor's frames;
  - the audio clock is the master;
  - nothing allocates per frame in steady state (Blazor Native's Design.md §3.2);
  - decoded planes come from pooled buffers.
- **Situational extras go to Tech-Debt** by the quality-of-life rule:
  - Picture-in-Picture, fullscreen beyond the element's box, `mediaSession`;
  - captions beyond `TextTrack`'s basics, unless a stage needs them;
  - `ManagedMediaSource`, Web Audio.

## 5. Stages

Sizes: S is days, M is about a week, L is weeks.

| Stage | What | Where | Size | Needs | Gate |
|---|---|---|---|---|---|
| **Level 1** | | | | | |
| YT1 | The quick defects of §1.4: the URL parser's appends linear; request content headers sent on the content; `document.scripts`; `CDATASection` and `ProcessingInstruction` as interfaces (no nodes needed); `AnimationEvent`, `TransitionEvent`; `HTMLVideoElement` bound (no playback); event dispatch entering its realm; `requestIdleCallback` once per idle period after a frame; custom properties in `getComputedStyle` | browser (`2-web`) | M | — | A test for each, failing before. `new URL` of a 1 MB `data:` URL in linear time. WPT `url`, `fetch`, `dom`, `events`, `html` subsets lose nothing. YouTube runs with no stand-ins but §3.1's. |
| YT2 | Long function bodies split (§3.1A): find J36's JIT cost first, then bounded methods (done, §9) | `1-javascript` | L | — | test262 every mode at its baseline; JsBench within noise. YouTube shown in under 10 s on the development machine (today 50–60 s); jsfiddle's module body faster too. |
| YT3 | Template contents in an inert owner document, so clones do not upgrade; adopting into the document on import | Blazor Native (E29), then the bindings | M | — | `pages/t2.html` equals Chromium. WPT `custom-elements`, `dom`, `shadow-dom` gain or hold. Polymer's "[[…]]" warnings gone. The consent buttons single. |
| YT4 | Search results and the app's responsive state: why `hidden`, `mini-guide-visible` and `disable-upgrade` stay, and why 4 of 22 items are stamped. Leads: `MediaQueryList` `change` (W26), YT1's idle callbacks, frame scheduling. | as found, `2-web` first | M | YT1, YT3 | 22 of 22 items stamped; the mini guide shown; the two-column renderer visible. Each cause reduced to a test. |
| YT5 | Layout and paint, each reduced against Chromium: fixed boxes' stacking and hit testing across `z-index` (the backdrop over the dialog); a flex column whose scroller is limited by `max-height`; the watch page's player height and column widths; fonts loaded after the first layout (YouTube Sans) | Blazor Native | M–L | YT1 | Reduced pages in UiReferenceCheck. Consent, search and watch frames compared with Chromium's (`chr-*/shot.png`). A headless click on "Reject all" closes the dialog. |
| YT6 | JPEG and WebP decoding (thumbnails, avatars) | Blazor Native (E44) | L | — | Its own; YouTube's thumbnails drawn. |
| YT7 | Level 1 end to end: consent by click, search typed and submitted in the page's box (an SPA navigation, `history.pushState`), a result clicked to its watch page | as found | M | YT1–YT6 | Headless input does the whole path on a fresh profile. PNGs against Chromium. No error Chromium lacks. Then on the device. |
| YT18 | Level 1's load within 2× Chromium (§2): where the 10.5 s to shown after YT2 go, then the largest costs removed as general mechanisms; the second visit through the code cache | `1-javascript` first, as found | M | YT2, YT7 | Search shown within about 6 s headless on a fresh profile, sooner warm; test262 in every mode at its baseline, `-t:Bench` within noise, `-t:Sites`, WPT nothing lost; YT7's and YT8's flows still work. |
| **Level 2** | | | | | |
| YT8 | The watch page: `next` and the logging endpoints at 2xx (YT1's header fix); comments loaded by scrolling (`IntersectionObserver` continuation); the recommendations column in place; the player's chrome drawn over an empty player at its size | as found; layout to Blazor Native | M | YT7 | Headless: comments and 20 recommendations present and laid out as Chromium's; the player's controls drawn. Then on the device. |
| **Level 3** | | | | | |
| YT9 | Spike (throwaway, `.tmp/`): check the licences and packages of the §3.3 candidates; decode a VP9 WebM and an Opus WebM with them; time 720p and 1080p decode on one and four threads, on the desktop and the device; compare libvpx through D91 if the user wants that route | spike | M | — | Findings and licence verdicts recorded here before YT11 starts; the decoder choice made. |
| YT10 | `HTMLMediaElement` and `HTMLVideoElement`: the load algorithm, `readyState`/`networkState`, `play()` promises and autoplay policy, `pause`, `currentTime`, seeking, `buffered`/`seekable`/`played` (`TimeRanges`), `MediaError`, the media events in order, `playbackRate`, `volume`/`muted`, `canPlayType`; a media clock | browser (`2-web/media`) | L | — | WPT `html/semantics/embedded-content/media-elements` subset baselined; events in Chromium's order on a test source. Closes W28. |
| YT11 | Media Source Extensions: `MediaSource` (`isTypeSupported`, `addSourceBuffer`, `endOfStream`, `duration`, `readyState`), `SourceBuffer` (append, remove, `buffered`, `timestampOffset`, append windows, `mode`, `abort`, the update events), the coded frame processing algorithm, eviction, `URL.createObjectURL(MediaSource)` (W43); a WebM demuxer for init and media segments (VP9, Opus) | browser (`2-web/media`) | L | YT10 | WPT `media-source` subset baselined. A local page appending WebM segments buffers the ranges Chromium does. |
| YT12 | The decoders behind a codec interface: VP9 profile 0 8-bit and Opus (YT9's choice); off-thread decode with pooled planes; capability answers (§3.2A) | browser (`2-web/media`) | L | YT9, YT11 | Decoded frames' checksums equal the reference decoder's on conformance streams. Decode within budget at 720p on the development machine. |
| YT13 | Frames presented: a video box with a frame queue by presentation time, planes as textures converted in the shader, letterboxing by `object-fit`; dropped frames counted | Blazor Native (new Browser-Requirements row), then the browser's binding | L | YT12 | A local test video's frames presented at their times. `getVideoPlaybackQuality` counts drops. Allocation per frame in steady state about zero. |
| YT14 | Audio output: the sink and its clock (§3.6) on the desktop; a silent sink on os.net | Blazor Native (platform layer); os.net later (H10) | M (desktop) | YT12 | A local test page's audio heard on the desktop. The clock's drift against wall time measured. os.net runs with the silent sink. |
| YT15 | Playback on YouTube: A/V sync on the audio clock; the player's streaming requests (binary POSTs, binary and, with W18, streamed responses); the `n` and signature transforms and BotGuard running in the engine; VP9 and Opus chosen by the capability answers | as found | L | YT8, YT10–YT14 | §2 level 3 on the desktop: two videos for 60 s at 720p, seek, pause, quality change, A/V offset measured. Every media request 2xx. |
| YT16 | Performance: 1080p30 and 720p60 within budget (SIMD paths, tile threads, buffer reuse); then the device | as profiles show | M–L | YT15 | ≤ 1 % dropped frames at 1080p30 on the desktop; device numbers recorded. Audio there once os.net's H10 exists. |
| YT17 | Optional, by the user's decision: AV1 (a dav1d port), or H.264 and AAC | browser | L each | YT16 | Per its own plan. |

**Order and dependencies:**

- YT1, YT2, YT3, YT6 and YT9 are independent.
- YT4 needs YT1 and YT3. YT5 can start beside YT1.
- Level 2 (YT8) needs level 1's path (YT7).
- Level 3's platform work (YT10–YT14) can start at any time, beside levels 1 and 2. Only YT15 needs the watch page.

## 6. Risks and failure modes

- **Bot defences:**
  - **What the web client needs:** a proof-of-origin token, minted by BotGuard (a bytecode VM written in JavaScript) after checks of its environment. yt-dlp's guide (July 2026) says media requests without one get 403s.
  - **Why this browser stands out:** BotGuard sees this browser's DOM, timings and engine, and an unknown client may be refused or served degraded streams. `att/log` failed here only because of YT1's header bug, but the check's verdict is unknown until that is fixed.
  - **Outside the plan's control:** this is the largest uncontrollable risk.
  - **What is allowed:** nothing may impersonate Chrome beyond the user-agent decision (§8), and no check may be worked around in code.
- **The engine's correctness:**
  - the `n` and signature transforms are deliberately obfuscated code;
  - a wrong result is silent: throttling or 403s.
  - Mitigation: run the player's own functions in the engine and in Node and compare (§7).
- **SABR keeps changing,** but the player's own JavaScript implements it, so changes cost nothing here unless they need a new web API.
- **H.264-only videos:** if YouTube serves some videos without VP9 (a 2021 report said fresh uploads were H.264 only), those cannot play until YT17 or a decision on H.264. Sample more fresh uploads at YT15 and record the rate.
- **Performance:**
  - Managed VP9 at 1080p is about 10 ms a frame on one desktop core; 1080p60 needs threads.
  - The device ran JavaScript 0.84–2.6× slower than the development machine (Browser-Plan §7, BR3), and its SIMD in JIT code is AVX2 or AVX-512 with `Vector<T>` at 16 bytes (os.net D59). Decode there is unmeasured until YT9.
  - Also unmeasured: the player's own JavaScript at 60 frames a second and its streaming loop.
- **The JIT and memory on os.net:** the 9.8 MB function is 45 s even on the desktop. os.net's JIT took 2× CoreCLR's time and 350 MiB for jsfiddle's 1 MB body (R46), so YT2 is a prerequisite for YouTube on the device at all.
- **Licences:**
  - SIPSorcery.VP9 is weeks old and its package's contents are unchecked;
  - Concentus' NuGet package has no SPDX expression; its `LICENSE` is libopus' BSD text;
  - patent grants with conditions (libvpx, AOM) need the user's ruling;
  - FDK-AAC is out.
  - Each is checked before a spike, as CLAUDE.md says.
- **The site changes under us:**
  - YouTube serves different bundles by user agent and runs A/B experiments; the `fexp` list is in every request;
  - a failure that is YouTube's own is recorded, not chased;
  - the consent flow depends on location: runs from outside the EU show no dialog, and the plan's gates assume this machine's location.
- **Scope:** MSE and the media element are large specifications. Their WPT subsets keep progress honest; YouTube's use is the priority.

## 7. Test intentions

- **Each defect of §1.4:** a reduced page or a WPT test that fails before and passes after; `pages/t1.html` and `t2.html` become such tests.
- **Level 1:**
  - the probe's facts against Chromium's: elements, custom elements defined, items stamped, attributes of the responsive state, the requests' statuses;
  - PNGs of consent, search and watch against Chromium's at the same size;
  - YouTube with no stand-ins.
- **Compile cost:** the time to shown and the JIT's largest method recorded per load; jsfiddle and the other M1 sites measured before and after YT2.
- **The engine on the player's code:**
  - the `n` and signature functions taken from a saved player script and run in the engine and in Node over many inputs, their outputs compared;
  - BotGuard's attestation request answered 2xx.
- **Media:**
  - WPT `media-source` and the media elements' subsets;
  - conformance streams for VP9 and Opus, checked bit-exact against the reference decoder;
  - a local page with known timestamps for A/V offset, seek accuracy and dropped frames;
  - steady-state allocation per frame measured.
- **On the device:** each stage's gate repeated through `osnet-remote` once the stage's code can run there; until then its Tech-Debt item says "never run".
- **No losses:** Browser-Plan §6's gates (Test, Wpt, test262 in every mode, Sites), and Blazor Native's (Test, UiReferenceCheck, Templates) when it is touched.

## 8. Open decisions

- **The user-agent string:**
  - today's gets YouTube's ES5 bundles;
  - a string that names an engine YouTube knows ("like Gecko", "Chrome/…") would get the ES2021 bundles: smaller code, closer to Chromium's behaviour, and less often treated as an odd client by bot checks;
  - it is a product decision for the whole browser, not for one site.
- **Which codecs are reported:**
  - VP9 and Opus only (recommended);
  - AV1 later (YT17) or never;
  - H.264 and AAC never, or only on a platform that has them licensed.
- **Patent grants:** whether libvpx's and AOM's grants count as "further conditions" under the licence rule.
- **Decoders: packages or ports.** Use the packages as they are, if their checks pass, or port them into this repository. Also whether the C route through os.net's D91 is wanted at all.
- **Where media lives:** this repository's `2-web/media` (recommended) or Blazor Native.
- **Audio on os.net:** level 3 on the device with a silent sink until os.net's Hardware-Plan H10, or H10 first.
- **How far level 1 goes for the home page:** for a fresh profile with history off it shows no feed in Chromium either. The goal is the search path.
- **Running out of the EU:** whether a gate also runs where no consent dialog appears. It cannot be arranged from this machine without a proxy, which corporate policy forbids.

## 9. Results

Three agents work this plan at once: one on the browser's stages (YT1, YT4, YT7, YT8), one on YT2 (the JavaScript engine) and one on Blazor Native (YT3's engine half, YT5, YT6). Each records its own stages here; what one finds in another's layer is noted under "For the other stages" with a reduced page, not fixed across the line.

**YT1 (2026-12-18): the quick defects and bindings.** YouTube's app now runs with no stand-in: the search page is stamped and the watch page has its player at its size, with no script error but the player's own (`PlayerProxy error in method call`, as it has no media element).

- **The URL parser** (`WebUrl.BasicParse`): the opaque path and the fragment are built in a `StringBuilder` and stored when their state ends; each code point was appended to the URL's string, which was quadratic. `new URL` of a `data:` URL with a fragment a quarter its length: 3.8 ms at 270 K characters (4,190 ms before), 20.7 ms at 1 MB, 75.6 ms at 4 MB, linear; Chromium 0.5, 2.9 and 10.1 ms (`.tmp/yt/yt1/pages/t1b.html`).
- **Request content headers** (`WebNetwork`): a header .NET refuses on the message (`Content-Encoding`, `Content-Language`, the other content headers) goes on the content; a request has content first when it has a body. YouTube's gzipped `log_event` and `att/log` (the BotGuard attestation) now answer 200 where they answered 400.
- **Bindings:** `CDATASection` and `ProcessingInstruction` as interfaces with no nodes (W12), `document.scripts`, `HTMLVideoElement` with its reflected attributes and `videoWidth`/`videoHeight` 0 (a canvas draws nothing from it; W28), `AnimationEvent` and `TransitionEvent` constructible (the engine fires neither; W31).
- **A listener runs in its realm:** event dispatch enters the callback's realm (a handler's, the page's) around each call, as Web IDL's "call a user object's operation" prepares to run script; a dispatch from host code had none (`no JavaScript realm is active on this thread`).
- **Idle callbacks** (Tech-Debt W47): an idle period is a task queued after the page's next frame, so a callback that asks again runs once a frame, not once a task (865,191 calls in 2 s before).
- **Custom properties in `getComputedStyle`:** `getPropertyValue('--x')` gives the value the engine's style holds for the element, trimmed. The watch page's player is now 880 × 495 (Chromium 873 × 491), from `--ytd-watch-flexy-width-ratio` and its kin; a value holding `var()` is still given unsubstituted (W13).
- **YouTube** (headless at 1280×800, fresh profiles, no stand-in; `.tmp/yt/yt1/search1.png`, `watch1.png` against `chr-search/shot.png`, `chr-watch/shot.png`): shown in 53–58 s (the 45 s compile, YT2's); the search page's masthead, chips and consent dialog drawn; 16 of `ytInitialData`'s items stamped at first, the list still hidden (YT4); the watch page's player 880 × 495 with its controls, the title, the channel and the first recommendations.
- **Tests:** `WebUrlTests` (an opaque path and a fragment encoded as before; a megabyte of each in linear time), `NetworkTests.ARequestsContentHeadersReachTheServerWithItsBody`, `DomBindingTests` (the interfaces' prototypes and members; a listener dispatched from host code with no realm entered; an idle callback that asks again, about once a frame; custom properties, cascaded and inline), each failing before.
- **Gates** (a worktree at `f78f8ad` with only this change): `-t:Test` 385 of 385; `-t:Wpt` no subtest lost to this change. Gains recorded: `custom-elements` +3, `shadow-dom` +2, `scripting-1` +2. Two drops that are not this change's, both filed: `url/IdnaTestV2.any.js` ended once with a runner `InvalidOperationException` and passed three reruns of the subset (Tech-Debt C4); `xhr/send-timeout-events.htm`'s harness times out in a build at `f78f8ad` without this change too, a race the runner's 404 wins (W49, accepted into the baseline). 1-javascript untouched, so no test262. Never run on os.net (W48).

**YT4 (2026-12-18): the search results' list and the app's responsive state.** The search page now settles as in Chromium: the two-column renderer visible, `ytd-app` and the mini guide with `mini-guide-visible`, the mini guide upgraded, and all 22 of `ytInitialData`'s items stamped (`.tmp/yt/yt1/search8.png` against `chr-search/shot.png`; the consent dialog closed by script, as a click cannot reach it yet: YT5). Three causes, each reduced against Chromium:

- **`hidden` was set to "zClosurez":** Polymer's binding sanitizer (polymer-resin) lets a falsy value through only when it is not `document.all` (`!v && v !== document.all`). With no `document.all`, `undefined !== undefined` was false, so every falsy binding value was replaced by its poison value `zClosurez`, which is truthy: `hidden="[[data.hideContents]]"` hid the list. `document.all` is now an `HTMLAllCollection` with [[IsHTMLDDA]] (the engine has it for test262): `typeof` "undefined", falsy, `== undefined`, yet `!== undefined` (`.tmp/yt/yt1/pages/t4.html`, the same as Chromium; not callable, W12).
- **The app chose its narrow layout:** script reads a viewport of 0 × 0 while the page is parsed, as the page has no view yet (W13), and no `resize` ever came. A `resize` dispatched by a probe after the page was shown made the app show its mini guide, so the resize steps (CSSOM View §13.1) now run after each update of a shown page: a `resize` at the window when the viewport differs from what script last saw, the first one right after the page is shown (W50).
- **A clone's custom elements were upgraded while it was being made:** `cloneNode` and `importNode` ran each constructor as its element was created, before its children and parent existed; now the clone's elements are upgraded once the whole clone exists, in tree order, as the [CEReactions] of those methods run them, and none in a document with no browsing context (`createHTMLDocument`'s, DOMParser's). `.tmp/yt/yt1/pages/t3.html`: `importNode` and the clone of an imported subtree now equal Chromium (the constructor sees its two children and its parent); the clone of a template's contents still upgrades here and not in Chromium, which is YT3's.
- **Polymer's "couldn't decode Array as JSON: [[…]]" warnings are YT3's:** a probe that adopted every template's contents into an inert document (a stand-in for YT3) removed them, and with them nothing else changed in the list's state.
- **Found on YT7's path, fixed here:** YouTube's SPA navigation calls a frame's pristine `History.prototype.pushState` on the page's own `history`; the bindings ran it against the frame's `about:blank` document (the realm of the function called), so it threw a `SecurityError`. `History`'s members now act on the window their object belongs to (`FrameTests.AnotherRealmsHistoryMethodActsOnTheHistoryItIsCalledOn`). `Location`'s members still take the calling function's realm (W16).
- **Tests:** `DomBindingTests.DocumentAllIsAnUndefinedLikeCollection`, `ShadowAndCustomElementTests.ClonesAreUpgradedOnceCompleteAndNotInDocumentsWithoutABrowsingContext`, `RenderingObserverTests.TheWindowGetsAResizeForTheViewportItIsShownIn` and the frame's history test, each failing before.
- **Gates** (a worktree at `54d21ee` with only this change): `-t:Test` 391 of 391; `-t:Wpt` no subtest lost to this change, gains recorded: `custom-elements` +11, `dom` +2, `shadow-dom` +2, `pointerevents` +1 and `xhr` +1 (W49's race, won the other way). The one drop was `wp1`'s timer test, Tech-Debt W14's flake at a load average of 20–29 (the subset alone right after: 2 of 3 runs pass). 1-javascript untouched, so no test262. Never run on os.net (W48).

**YT7, where it stood after YT4 (2026-12-18; done on the desktop below).** With YT1 and YT4, and Blazor Native's JPEG and WebP (its `eeb0535`, YT6), the whole path runs headless on a fresh profile but for the consent click: the probe `.tmp/yt/yt1/yt7b.js` clicks "Reject all" by script once the dialog shows, then `BLAZOR_NATIVE_HEADLESS_INPUT="wait 100000; click 600,75; key Control+a; type big buck bunny; key Enter; wait 25000; click 760,132"` types the query into the page's search box, gets 20 new results by an SPA navigation (`history.pushState`, no page load), and opens the first one's watch page with its player, its controls, its title and the recommendations (`.tmp/yt/yt1/yt7-5.png`). What still blocks the stage: the consent dialog cannot be clicked (YT5: the backdrop painted and hit over the dialog, and the dialog not limited to the viewport's height), the first page takes 53–60 s to show (YT2), and the duplicate consent buttons (YT3).

**YT8, where it stood after YT4 (2026-12-18; done on the desktop below).** The watch page's endpoints answer 2xx since YT1 (`player`, `log_event`, `att/log`; `next` once asked for). Its player is 880 × 495 with its controls drawn, the title, channel, actions and description are laid out, and the recommendations column holds its 20 lockups at x 912, 368 px wide (Chromium: 873 × 491, x 905, 360 px; the 7 px are the viewport's scrollbar, which the engine gives the body instead, below). The page cannot be scrolled (below), so the comments are never reached. With a probe standing in for the propagation (`html { overflow-y: scroll } body { overflow: visible }`, `.tmp/yt/yt1/standin-overflow.js`), scrolling to them asks `next` (200), stamps 20 comment threads and continues the recommendations to 40 (`.tmp/yt/yt1/yt8-2.png`), with no script error. Seen then: each thread's "N replies" button is drawn three times, as the consent dialog's buttons are doubled; to be checked again once YT3 lands. What blocks the stage: Blazor Native's overflow propagation (YT5, below), the consent click (YT5), YT3's duplicates, and the device run.

**For the other stages** (found by the browser's agent, reduced pages under `.tmp/yt/pages/`):

- **Blazor Native (YT5): the body's `overflow` is not propagated to the viewport** (CSS Overflow 3 §3.3). YouTube's sheet gives `body` `overflow-y: scroll` and `html` `visible`; Chromium scrolls the viewport (`documentElement.scrollHeight` 2,967), the engine makes `body` a scroll container 0 px high and the viewport never scrolls (`scrollHeight` 753, `scrollTo` does nothing). The watch page cannot be scrolled, so its comments are never reached and `next` is never asked for: YT8's comments wait for it. `t6-body-overflow.html`: Chromium `3000|657|0|0|900`, here `753|753|3000|0|0` (the document's and the body's scroll and client heights, then `scrollY` after `scrollTo(0, 900)`).
- **Blazor Native and the bindings (YT3):** `t3-template-clone.html` gives the order Chromium upgrades clones in; after YT4 only its lines B and D differ (a clone made inside the template's contents upgrades here), which an inert owner document for template contents fixes.

**YT3, YT5 and YT6 (2026-12-18): Blazor Native's part.** Engine commits on its `master`: `eeb0535` (YT6, after the renames-only `8e4713f` and `42d81d0`), `37432a2` (YT3), `bbcb416` and `22c040d` (YT5); packed as `0.1.0-dev`; its Web-Pages-Plan WE29–WE31 hold the details. Screenshots in `.tmp/yt/engine/`.

- **YT6, JPEG, WebP and GIF** (Blazor Native's E44, closed): decoders written in its repository from the specifications (ITU-T T.81 with JFIF and Adobe APP14; RFC 9649 and RFC 6386; GIF89a), managed code only, no package, so nothing native on os.net. They reproduce Chromium's rounding (libjpeg's integer IDCT and fancy upsampling, libwebp's chroma upsampling and colour constants), and 15 of YouTube's thumbnails decode to Chromium's pixels exactly. Speed on the development machine under other agents' load, the median of 400 decodes: a 480 × 360 baseline JPEG 1.3–1.6 ms, progressive 1.7–2.7 ms, lossy WebP 2.9–4.4 ms; each decode allocates its output and 9–24 KB more. The watch page's recommendations now show their thumbnails (`yt6-watch-thumbnails-after.png`). Left: arithmetic-coded JPEG, animation past the first frame, colour profiles (its E48–E50). VP8's and VP8L's tables were copied from the RFCs' text under the IETF Trust's BSD licence; RFC 6386's reference decoder (with Google's patent grant) was not read.
- **YT3, template contents in an inert document:** a `template`'s contents are now a `DocumentFragment` of the document's template contents owner, a document without a browsing context (`Element.TemplateContent`, `Document.TemplateContentsOwner`, `Document.IsTemplateContentsOwner`); the HTML parser builds them there at every depth, and adoption takes them along. **What this repository needs** (tried in a scratch copy, not committed): `HTMLTemplateElement.content` returns `Element.TemplateContent`; `CustomElements.LookUp` returns null for an element whose document `IsTemplateContentsOwner`; a template's clone clones its contents into the copy's (HTML §4.12.3). With that, `pages/t2.html` equals Chromium word for word, and Polymer's "couldn't decode Array as JSON" warnings are gone from the live page (0, where `search3.log` had 6). `t3-template-clone.html` then equals Chromium too once a clone's upgrades run after the whole clone is made (YT4 did that here), but for its last line: a `createHTMLDocument` document, which has no browsing context either, still upgrades.
- **The doubled consent buttons are not YT3's:** with the follow-up above they stay doubled. Each `yt-button-shape` holds two `button`s; tracing its callbacks shows `connectedCallback` called again while the element stays connected, from `webcomponents-all-noPatch.js` (stack lines 148, 179, 198) as well as from the platform, so the Custom Elements polyfill appears to run beside the native registry. A lead for this repository: find which of the polyfill's feature checks fails here (`.tmp/yt5` probes in Blazor Native's checkout: `live/probe4.js`, `live/cb.log`).
- **YT5, stacking:** positioned boxes with `z-index: auto`, inline-blocks, floats and flex items no longer paint their positioned descendants themselves; those stack in the enclosing stacking context (CSS 2.2 Appendix E), and fixed and sticky boxes make stacking contexts. The dialog is drawn and hit above the backdrop (`yt5-stacking-before.png`, `-after.png`, `-chromium.png` for the reduced page).
- **YT5, the dialog's height:** a flex column of auto height now flexes its items in its items' sum clamped by its max-height and min-height, so the dialog's body is 661 px of its 802 and scrolls (`yt5-flexmax-*.png`; the reduced page's heights now equal Chromium's, `d:300 dc:228 s:300 sc:260 b:200 bc:160 n:150 nc:110`). Live, with the stand-ins and the YT3 follow-up: the wheel scrolls the dialog's body by 141 px and `BLAZOR_NATIVE_HEADLESS_INPUT="wait 128000; wheel 640,500 20; wait 3000; click 592,672"` clicks "Reject all" (page 592,625), which closes the dialog (`yt5-consent-after.png`, `yt5-after-reject.png`). The wait covers the 75–95 s the page took to show under the machine's load.
- **YT5, the body's overflow** (`t6-body-overflow.html`): now `3000|753|3000|0|900`, Chromium `3000|657|0|0|900` (the 753 is this browser's viewport); the viewport scrolls. `body.scrollHeight` still counts the absolute app (3,000 against 0), Blazor Native's S136.
- **YT5, the player and the columns:** not layout. The `calc()` over custom properties that sizes the player gives Chromium's size in a reduced page and in a static copy of Chromium's DOM (`yt5-watch-static-*.png`), and Chromium lays out this browser's own live DOM exactly as the engine does. Found on the way and left in Blazor Native: a `base` element is not the base of the document's sheets and images (E51), and four layout differences in the static copy (E52).
- **YT5, late fonts:** faces of a sheet added after the first layout, or arriving after it, now load and the page is laid out again. The consent title's width differs for another reason: Google Fonts gives this browser's user agent static faces, so `font-variation-settings: "wdth" 25` has no axis to set (§8's user-agent decision).
- **Gates here, against the packages:** `Test` 375 of 376 (`EventLoopTests.TimersRunByDueTimeThenByOrderSet`, a timing test that passed three times alone). `Wpt` dropped three timing subtests, none caused by the engine: `timer-nesting-not-inherited-in-microtask.html` (dropped as well against the packages from before YT6), `xhr/send-timeout-events.htm` (a 1 ms timeout racing an upload; it passed and failed in turn against the same packages) and one `img` `srcset` subtest that passed when its subset ran again.
- **After the body-overflow follow-up** (`22c040d`): `Test` 376 of 376; `Wpt` with only `xhr/send-timeout-events.htm` dropped, the timing test above.

**YT3's browser half, YT7 and YT8 (2026-12-20): level 1 and level 2 headless on the desktop.** Against Blazor Native's packages with YT3, YT5 and YT6 (`0c96d1d`'s results above), then again on YT2's tree (`8fb4cb5`).

- **YT3, the bindings:** `HTMLTemplateElement.content` is the engine's `Element.TemplateContent`, a fragment of the inert template contents owner; `CustomElements.LookUp` finds no definition in that document (nor, since YT4, in any document without a browsing context, `createHTMLDocument`'s included); a template's deep clone clones its contents into the copy's (HTML §4.12.3). `pages/t2.html` and `t3-template-clone.html` now equal Chromium line for line, and Polymer's "couldn't decode Array as JSON" warnings are gone from the search and watch pages (0).
- **The doubled consent buttons and tripled "N replies" buttons:** not the polyfills. YouTube forces Shady DOM (`ShadyDOM={force:true,preferPerformance:true,noPatch:true}`, in Chromium too); its Custom Elements polyfill stays off, as the native registry passes its check. The extra `connectedCallback`s were the bindings' own, two defects:
  - an insertion called `connectedCallback` for the inserted subtree as it walked it, live: when an element's callback stamped its children (Shady DOM distributing `ytd-button-renderer`), the walk went on into them and called each `yt-button-shape` a second time, and each call rendered another `button`. `CustomElements.Inserted` now takes the subtree's elements before calling any (`pages/t9-callback-adds-child.html`: `outer inner outer inner` as Chromium, `outer inner inner …` before);
  - a move called no `disconnectedCallback`: `appendChild`, `insertBefore` and `replaceChild` of a node with a parent, and `adoptNode`, now remove it first with its removing steps (DOM §4.4; `pages/t8-moves-callbacks.html` equals Chromium).
  The consent dialog now has 3 buttons (`en`, "Reject all", "Accept all") and each thread one "N replies".
- **Found by the gate:** with template contents in their own document, appending a template's ancestor into its contents reached the engine's own check (`ArgumentException: a node cannot be inserted into itself`) instead of a `HierarchyRequestError`; the bindings' check now walks host-including ancestors (DOM §4.2.1), and `template-content-hierarcy.html` passes 4 of 4.
- **YT7, done on the desktop:** on a fresh profile, `BLAZOR_NATIVE_HEADLESS_INPUT="wait 80000; wheel 640,400 10; wait 2000; click 640,724; wait 8000; click 600,75; wait 500; key Control+a; type big buck bunny; key Enter; wait 25000; click 760,172; wait 40000"` scrolls the consent dialog, closes it with a trusted click on "Reject all", types the query into the page's box, gets 20 new results by an SPA navigation, and opens the first one's watch page (`.tmp/yt/yt1/yt7-7.png` against `chr-watch/shot.png`), with no script error and no Polymer warning (probe `.tmp/yt/yt1/yt7c.js`). On YT2's tree the same path runs with shorter waits (`wait 30000` first, `wait 12000` before the result): the search page is shown in 10.5 s (51–58 s before YT2), and the watch page opens (`.tmp/yt/yt1/yt7-8.png`). Left: §2's "within about 2× Chromium's time" (about 3 s there), YT2's to pursue, and the device run.
- **YT8, done on the desktop:** `watch?v=aqz-KE-bpKQ`, consent closed by a trusted click, then the wheel: `next` 200, 20 comment threads and then 30 as the continuation loads, each with one "N replies" button (`.tmp/yt/yt1/yt8-4.png`); a thread's replies opened by script (the button's place varies with the wheel's) load through `next` (200) and show 10 replies; player 880 × 495 with its controls, 20 recommendations, every `youtubei` request 2xx (`player`, `log_event`, `att/log`, `next`), no script error (probe `.tmp/yt/yt1/yt8e.js`); the same on YT2's tree (`.tmp/yt/yt1/yt8-7.png`). Left: the device run.
- **Tests:** `ShadowAndCustomElementTests.TemplateContentsAreInertAndClonedWithTheirTemplate` and `MovesDisconnectBeforeTheyConnectAndCallbacksAddingChildrenCallThemOnce`, failing before.
- **Gates** (a worktree at `8fb4cb5`, YT2's commit, with only this change): `-t:Test` 405 of 407, the two failures C6's and B6's, which failed at YT2's own gate without this change too (C6 also in two of three whole runs at `0c96d1d`, passing alone); `-t:Wpt` no subtest lost, gains recorded: `canvas` +13, `custom-elements` +7, `shadow-dom` +4, `browsers` +4, `dom` +3, `scripting-1` +3 (the template hierarchy test), `resize-observer` +2, `cssom-view` +2, most of the canvas, browsers, resize-observer and cssom-view ones Blazor Native's packages'. One `scripting-1` module test (`instantiation-error-2.html`, an event-order race) failed once while accepting and passed three runs alone; the baseline keeps it passing. 1-javascript untouched, so no test262.
- **On the device:** not run. YouTube cannot load there before YT2 (the 9.8 MB function's compile: §6), so YT7's and YT8's device gates wait for it (Tech-Debt W48).

**YT18 (2026-12-22): YouTube's search page shown in 6.5–8.8 s cold (median 7.0 s) and 4.2–4.8 s warm, from 10.3–12.8 s (median 11.7 s) and 7.3–8.5 s.** Measured headless at 1280×800 on `8c10475` (before) and the same tree with this change (after), alternated, fresh profiles for cold runs, load average 6–13 from the other agents' work; "shown" is the browser's own line, from the page's opening. Chromium 159 on the same machine, same URL, fresh profiles: first contentful paint 0.78–1.74 s, `DOMContentLoaded` 0.95–1.98 s, `load` 1.82–2.96 s with this browser's user agent (ES5 bundles; with Chromium's own, `load` 1.94–2.34 s).

- **§2's "within about 2× Chromium":** met warm; cold it is not yet, at about 7 s against the 6 s the stage took for 2× (twice Chromium's `load` on this machine is 3.6–5.9 s, twice its `DOMContentLoaded` about 2 s). Most of what is left is the JIT's per-method cost on the page's thread and Blazor Native's sheets and fonts (below).
- **Where the 10.5 s went** (`BNB_PAGE_SCRIPTS=1`, Engineering-Notes; profiles from `.tmp/ytperf/profile.cs` with its per-thread and timeline views): the process and the HTML 0.6 s; the small scripts and the network to the base module 0.8 s; the base module (1.26 MB) 1.0 s; the app script (9.6 MB) 6.4 s; the page's 580 KB `ytInitialData` script 0.6–0.8 s; then `DOMContentLoaded` handlers, the sheets and the fonts, 1.8 s. In the app script's 6.4 s the page's thread waited 2.5 s on the unit's lock for the thread emitting chunks ahead, which was busy 3.3 s; 65 % of that emission was the runtime's `ILGenerator` asking its module for a member's token at every instruction. The page's thread itself compiled 3,400 tier-0 methods (1.3 s of JIT), emitted 1.8 s and parsed 0.55 s. The code cache did not help a second visit: no cookie is kept (Tech-Debt N3), so each run is a new visitor whose experiments name another bundle, and a hit, when the bundle came again, still had every chunk compiled by the JIT on the page's thread.
- **Tokens once per module** (`BatchILGenerator`, Tech-Debt J45): a tier-0 method's member, type and string tokens are looked up once per emitted module and written as operands, a call's stack effect given to the runtime's generator; constants in their short forms, and a constant's load without the `Unsafe.As<T>` call that was 9 % of the IL. The app script's emission (both threads) 3.0–3.6 s → 1.5–1.8 s, its IL 7.9 → 5.9 MB with the templates below.
- **Literals of constants from templates** (`LiteralTemplate`, Tech-Debt J42 closed): an array or object literal holding only constants, at least 16 of them, is copied from data at each evaluation, its objects' final shape kept for later copies; the code cache keeps the template (its strings as UTF-16, as a lone surrogate needs). `ytInitialData`'s script went from a 635 KB method compiled in 0.37 s to 60 ms in all; the app script's largest method from 774 KB to 37 KB.
- **The page's thread first on the unit's lock:** chunks emitted ahead and promotions enter it only when no first call waits (2.5 s of waits → 0.5 s).
- **Units with direct eval promote and emit chunks in the background:** eval code is now analysed and emitted under its caller's unit's lock (`EvalSite.Unit`), so the reason those units promoted on the page's thread is gone: 183 synchronous promotions of the page's BotGuard script, one of 170 ms, left the page's thread.
- **Scripts prepared as they arrive** (`ScriptCompiler.Prepare`): an external classic script of 16 K characters or more has its code cache look-up, pre-parse, parse and analysis run on the thread pool once its source is in. For YouTube it gains little, as the app script arrives just when it is to run (the base module inserts it); it is what browsers do for scripts the parser meets early.
- **The pre-parse's names as ranges** (`LazyNames`): a skipped function's identifiers are a range of one list in source order, made into its set only when its parent is analysed, instead of a hash set merged into every enclosing function's: the app script's scan 290 → 170 ms warm.
- **A cached script's chunks compiled ahead:** the image's chunk methods go to the chunks' JIT threads in source order at load.
- **Tried and left:** four chunk JIT threads instead of two (no change cold: 7.6–8.7 s against 6.9–8.1 s alternated); eval code at tier 0 (not measured: 168 small evals, a few ms each).
- **What is left of the 7 s** (cold, after): the process and the HTML 0.6 s, the base module 0.6 s, the app script 3.8–4.2 s (the page's thread: 1.0 s of tier-0 JIT for 3,300 functions at about 0.3 ms each whatever their size, 0.6 s emission, 0.7 s lazy parse and analysis, 0.5 s waiting for the chunk being emitted, 0.8 s running), the page's last scripts 0.4 s, and 1.2 s after its parse: the `DOMContentLoaded` handlers 0.3–0.4 s, then Blazor Native's view: the 3.9 MB sheet parsed only then (0.6 s) and 56 font faces fetched after it before the view is made (0.3 s), handed over in Browser-Plan §4.2.
- **Warm** (one profile reused, the runs whose app script was a hit): shown in 4.2, 4.3, 4.8 and 4.8 s, against 7.3, 7.3 and 8.5 s before; a run whose bundle was new behaves as cold (7.5–9.0 s). The fallback still analyses the whole script on the page's thread at the first function the image lacks (474–1,016 fallbacks a visit, Tech-Debt J25).
- **The other sites** (cold, three runs each, alternated): jsfiddle shown 2.67–2.81 → 2.25–2.39 s and drawn 7.8–8.1 → 6.3–6.5 s; GitHub `/dotnet/runtime` 7.54–7.63 → 6.22–6.50 s; MDN's HTML page 1.67–1.73 → 1.57–1.60 s; no engine error in any.
- **YT7's and YT8's paths** after the change, YT7's input script with a 25 s first wait: the consent dialog closed by a trusted click, the query typed, 20 results by an SPA navigation, the first result's watch page; the watch page's `next` 200, 40 comment threads with one "N replies" each, 20 recommendations, every `youtubei` request 2xx, no script error.
- **Tests:** `LoadCostTests` (literals as their source makes them, a fresh copy each time, a 2,000-number array in under 1 KB of IL, kept in the code cache with lone surrogates; a script prepared on another thread, from source and from an image, one that does not parse reported on the realm's thread; a skipped function's names and assignments holding its children's; a unit with direct eval promoting in the background with eval code running). The IL size and the surrogates fail before.
- **Gates** (this worktree at `8c10475` with only this change): `-t:Test` 413 of 413. test262 eager, lazy, at promotion 1 and through the code cache before and after, eager and lazy: no drop but timeouts at the 10 s deadline on a machine at load average 20–33 (`S7.4_A6.js` and `S7.8.5_A2.1_T2.js` strict, as at YT2; `Script_Extensions_-_Unknown.js` and two `copyWithin/coerced-values-*-detached` files in some passes), each of which passed alone at load 7, the S7.8.5 file's sloppy scenario timing out alone in both trees as its baseline has it. The code cache passes first found the templates' lone surrogates lost (fixed, in the test above; the runner then crashed writing a report holding one). `-t:Wpt`: two drops, both passing alone in four and three runs after (`timer-nesting-not-inherited-in-microtask.html`, Tech-Debt W14's flake, and `workers/semantics/multiple-workers/008.html`, a race filed as C7). `-t:Sites`: GitHub shown, 0 engine errors. `-t:Bench` (JS5 stage, three processes each, before and after alternated twice): averages within noise or faster (spectralnorm −10.8 %, splay −10.8 %, richards −8.8 %, hash-map −8.4 %, fannkuch −7.8 %, crypto −7.7 %, binarytrees 0.0 %), but offline-assembler +4.8 % (597/643 and 649/663 ms by round, inside YT2's 748–940 ms spread before) and regexp-octane +5.3 % (one round −3.6 %, one +15 %); against Node: nbody 12.8, spectralnorm 6.5, fannkuch 4.6, mandelbrot 2.2, navier-stokes 7.1, crypto 11.3, richards 15.5, raytrace 12.3, splay 7.8, hash-map 10.9, cdjs 6.6, binarytrees 4.2, regexp-octane 5.0, regexredux 1.5, unipoker 12.4, offline-assembler 53.3 times its average. Never run on os.net (J46).
- **Left:** J45 (the runtime's private member; runtime-async bodies), J46 (never run on os.net), J43, J25 (the fallback's analysis on the page's thread), Browser-Plan §4.2's sheets and fonts; per-call positions (`MarkCall`, 11 bytes of IL a call) could come from IL offsets in tier-0 methods, which are not dynamic methods.

**YT18, the sheets and fonts (2026-12-23): from the parse's end to the view in 71–75 ms, from 0.66–0.69 s.** Browser-Plan §4.2's item, met by Blazor Native's Web-Pages-Plan WE32 (`93c75bf`): `NativeContentArea.PrepareView` makes the page's `FetchedResources` before the parse and gives `DocumentLoader.PrepareSheets` the document as the parser makes it (`PageParser`'s `begun`), so each linked sheet is fetched and parsed on the thread pool as its link enters the tree, and the view no longer waits for a `font-display: swap` face (Google Fonts' 56), which is swapped in when the faces have arrived.

- **Measured** headless at 1280×800, fresh profiles, the browser at `069623b` with this change against the engine at `102f42c` (before, `PrepareSheets` not called) and with WE32 (after), four runs each alternated, load average 9–14: from `LoadAsync`'s start to the view made 659, 682, 690 and 2,660 ms before (in the last a sheet first fetched then took 2.4 s), 71–75 ms after; shown 6.96–10.14 s (median 7.3 s) before, 6.52–8.04 s (median 6.75 s) after, drawn 0.1 s later in each. YouTube's 3.9 MB sheet was parsed 1.3–1.8 s after the process started, while the base module and the app script ran. The last frames are as before, the consent dialog's heading in YouTube Sans.
- **Left of the cold 6.75 s:** the scripts' (YT18 above: the app script's tier-0 JIT, emission, lazy parse and analysis on the page's thread), and 75 ms of the engine's style index and text port after the parse.
- **Gates** (a worktree at `069623b` with this change, the engine's packages from `93c75bf`): `-t:Test`: the tree check passed and the tests failed once, the failing test not shown at the target's verbosity; then `dotnet test` of the project three times, 428 of 428 twice and once B6's `ViewTests` flake (`Closed` expected, `Ended` found), on the view path this change does not take. `-t:Sites`: GitHub shown, 0 engine errors. Nothing in the JavaScript engine, the DOM bindings or the WPT runner changed.
- **Where the cold load goes now** (profile only, 2026-12-23, `59b71f0`; `.tmp/ytperf/profile.cs` with `PROF_THREADS=7500`, and `DOTNET_JitTimeLogCsv`, which this runtime's JIT honours: a row a method with its IL size and the JIT's cycles by phase). The app script (9.8 MB) ran in 4.0 s: pre-parse 0.33 s and its 3,217 functions' parse 0.37 s, analysis 0.44 s and emission 2.0 s over both threads. The page's thread, to 7.5 s of a profiled run (shown at 11.8 s under the profiler): 2.24 s busy, of it 0.65 s in the runtime with the first calls' JIT charged there (1,233 tier-0 methods, 473 ms, 0.38 ms each), 0.63 s in the compiler (analysis and emission), 0.52 s in Acornima's lazy parse, 0.22 s in `Reflection.Emit`, and 0.34 s more waiting on `CompilationUnit.EnterFirst` for the chunk being emitted ahead. The engine's own C# was JIT-compiled at tier 0 meanwhile: 0.40 s on the UI thread at startup, 0.59 s on the parser's flow, 0.21 s on the page's thread. YT18's "about 0.3 ms each whatever their size" does not hold: over the run's 12,009 tier-0 methods (13.1 MB of IL) the JIT's median time grows with IL size, by the CSV's clock 0.42 under 128 bytes, 0.60 to 256, 0.92 to 512, 1.47 to 1 KB, 3.7 to 4 KB and 8.6 to 16 KB (its absolute scale is uncertain: its counter's rate, 983 M a second, is not the CPU's), so less IL a function (`MarkCall`'s 11 bytes a call among it) is JIT time saved.
- **Left, not taken here:** these are in the JavaScript compiler and its code cache (`emit/`, `cache/`), where another stage's changes are in progress; J25, per-call positions from IL offsets, eval at tier 0, and the lazy parse's cost each wait for it. The engine's own startup JIT (about 1.2 s on the threads on the way to shown) would go with ReadyToRun images, which os.net's IL-only image model rules out there; whether the desktop build should have them is the user's decision.

**YT18, the engine's step (2026-12-23): cold load shown in 4.66–4.89 s (median 4.74 s), from 4.82–4.98 s (median 4.94 s); the app script's tier-0 IL 9 % smaller.** Measured headless at 1280×800, fresh profiles, four runs each alternated, at `8ac42dd` (before, which already had the sheets change and W46's third step) and with this change, load average 2–3 (the cold 7 s of the sheets step was at 9–14; at this load the 6 s target was met before this step). Coordinated with the Speedometer stage, whose work in `emit/` and `cache/` was committed first.

- **The image's IL emitted by token** (`SavedTokens`): at a first visit every method is also emitted into the code cache image's `PersistedAssemblyBuilder`, whose IL generator asked its module for each runtime member's handle at every instruction (testing whether it came from a type builder) and copied a method's parameters for every call's stack effect: two thirds of the emission on the thread emitting chunks ahead (its `Reflection.Emit` samples 596 → 312 to 5 s). Runtime members' tokens are now looked up once per image and emitted as operands, their calls' stack effect given through the generator's own `UpdateStackSize` (an `UnsafeAccessor`, probed once, as `BatchILGenerator` does for the live side). The image's constants are in short form too, as the live method's (long forms were 10 % of the image's IL).
- **The closure's environment read once** (`FunctionEmitter.LoadClosureEnvironment`): every access to an enclosing function's binding read `ldarg.0; ldfld ScriptFunction.Env`, 10 % of the image's IL (153 K accesses); a function whose enclosing scopes have an environment now reads it into a local at entry. `ScriptFunction.Env` is read-only, so the local is the field for the whole call.
- **String literals as constants in tier-0 methods**: an `ldstr` in a batch's method adds a user string to the batch's module through the runtime's metadata emitter, 23 % of the chunk emitter's time; strings are now among the method's constants, once each.
- **Skipped functions' names without a set each** (`LazyFunction.VisitNames`): each lazy function's identifier set was built in a hash set grown from empty and kept, the largest source of array copies on the page's thread (108 samples), then a reused set cleared per function (116 samples zeroing it); names are now visited once each through two marking dictionaries of the thread's, by visit number.
- **J25, the cross-process half** (`CachedScript.MarkFallback`): a large script whose image needed the fallback is marked so in the cache, and later processes begin the analysis on the thread pool at load (J47 did that only in the process that met it). YouTube's repeat visit whose app script hit the cache spent 0.7 s of the page's thread in that analysis (pre-parse 283, parse 170, analysis 247 ms) at the first function the image lacked; YouTube's app script differs between visits (no cookie, N3), so its warm hits are rare, and what the step changes there was not measured beyond the unit test.
- **Measured and not taken:** positions from IL offsets instead of `MarkCall` (a tier-0 frame's IL offset is the last stack-empty point, not its call: Engineering-Notes); without `MarkCall` at all the app script's IL is 8 % smaller and shown about 0.14 s sooner, an upper bound for any cheaper position store. Eval at tier 0: 3 samples of eval compiles before shown. The lazy parse ahead: 68 % of the functions the page's thread parses are children of chunks (the bundle's module functions), which cannot be told apart from the thousands never called, and parsing them all ahead would hold their trees. The page's thread's wait for the chunk being emitted ahead (235–306 samples to 4.5 s) stays: emission is under one lock per unit; the cheaper chunk emission above shortens each wait.
- **Where the page's thread is now** (to 4.5 s, profiled): 1.85–1.94 s busy: the runtime 0.82–1.01 s (tier-0 JIT of 2,000–2,300 methods 0.46–0.50 s, about 0.22 ms each), the compiler 0.46 s, Acornima's lazy parse 0.21 s, `Reflection.Emit` 0.19–0.23 s (from 0.26), and 0.24–0.30 s waiting for the chunk emitter.
- **Tests:** `CodeCacheTests.AFallbackIsMarkedForLaterLoads` (a large script's fallback marked once, a small one's not), `LoadCostTests.ASkippedFunctionsNamesHoldItsChildren` (names once each in source order).
- **Gates** (a worktree at `8ac42dd` with this change): `-t:Test` 434 of 434 (tree check passed). test262 eager, lazy, at promotion 1 and through the code cache before and after, eager and lazy: no drop but `built-ins/TypedArray/prototype/copyWithin/coerced-values-start-detached.js` timing out once in the eager pass through the cache after (its directory passed 128 of 128 three times alone right after; YT18 met the same timeout). The first gate run, without the table's string constant, failed through the cache before: 24 module tests with top-level await and a class crashed from an image (`NullReferenceException` in the image's body method); fixed before this run. `-t:Wpt`: nothing lost (`fetch` gained one subtest, not recorded: nothing here touches fetch). `-t:Sites`: GitHub shown, 0 engine errors. `-t:Bench` (JS1, five fresh processes each, after then before in one session): averages within 1 % (nbody 512.0 against 510.0 ms, splay 140.9 against 140.7, cdjs 60.9 against 61.6) but richards +3.3 % (37.7 against 36.5 ms); against Node: nbody 13.6, spectralnorm 6.5, fannkuch 4.7, mandelbrot 2.3, navier-stokes 7.1, crypto 11.4, richards 16.3, splay 8.6, hash-map 11.3, cdjs 6.4, binarytrees 4.0 times its average. YT7's path headless on a fresh profile: the consent dialog closed, the query typed, the results, the first result's watch page, no script error.

**YT2 (2026-12-18): long bodies split into chunks; YouTube's app script reaches execution in under a second.** Where the 45 s went and why splitting was chosen is in §3.1; what was built is §3.1A. Measured headless at 1280×800, fresh profiles, no stand-in, on the YT1 tree (`54d21ee`); "before" is the same build with `BNB_JS_CHUNK_CHARS=0`, alternated with "after".

- **YouTube shown in 8.5–10.3 s, from 52–54 s** (four runs after, two before). The page's 46 scripts ran in 6.7–8.2 s, from 50.3–52.0 s. Without the chunks emitted ahead (`BNB_JS_CHUNK_PREFETCH=0`) it was shown in 10.9–13.2 s.
- **The app script** (`m=late,app`, measured with a diagnostic line not committed, on the tree before YT1 with its stand-ins): its first chunk ran 0.80–0.93 s after its compile began (the pre-parse, the parse of its skeleton, the wrapper's own parse and analysis), where its body's one method took 44–48 s of JIT before anything ran. The whole script then ran in 7.0–7.1 s against 44–51 s: 1,502 chunks holding 7.4 of its 8.2 MB of IL, 2.9 s of JIT and 2.6–2.7 s of emission on the page's thread. With the chunks emitted ahead, 1.0 s of JIT was left on that thread, and the script ran in 5.5–7.4 s against 8.4–11.0 s without, on a machine loaded by other agents (load average 10–20).
- **The largest method is now an array literal's** (Tech-Debt J42): one statement holding 164 KB of numbers, a chunk of 790 KB of IL. The wrapper itself, 300 KB of IL before (one store per `var` of its 20,000), sets its vars' slots with one call per run of them (`Op.FillUndefined`).
- **The other sites, before and after** (three runs each, alternated): jsfiddle shown in 2.2–2.5 s against 2.2–6.3 s; GitHub `/dotnet/runtime` shown in 6.0–7.2 s against 6.2–7.6 s; no engine error in any.
- **Speedometer-sized scripts:** the default suites at one iteration scored 3.09 and 4.03 with the split against 3.78 and 3.69 without, within the runs' spread, with no error.
- **Tests:** `ChunkTests` (sources split at nearly every statement give what they give whole, eager and lazy, at tier 0 and optimised: bindings of every kind, the temporal dead zone, returns from nested `try` blocks, a module wrapper's `try` blocks, a script's completion value; an error's frame shows the function once; a split module keeps its exports; a split script from a code cache image; a Closure-style wrapper of 800 modules compiles in methods under 64 KB, its JIT time growing about linearly against one of 100).

- **The benchmarks** (JsBench, the JS5 stage, three fresh processes each, before then after in one session): the averages within 2 % but raytrace +10.8 %, splay −10.0 % and regexp-octane +6.5 %, which `JsBench one` alternated twice puts within noise (raytrace 62.1–63.2 against 63.3–64.0 ms; its script's top level is split, no hot function is). offline-assembler, whose largest functions are split, ran at 748–940 ms an iteration against 1,148–1,227 ms.
- **Gates** (a worktree at `f78f8ad`, the stress run at `54d21ee`, `-t:Test` and Sites again at `0c96d1d`): `-t:Test` 403 of 405, the two failures (`NoRealmOutlivesItsPageAcrossNavigations`, Tech-Debt C6, and B6's `ViewTests`) failing as well with the split off; test262 eager, lazy, at promotion 1 and through the code cache before and after, eager and lazy: no drop but timeouts of tests that run near the 10 s deadline (`S7.4_A6.js`, `S7.8.5_A2.1_T2.js`, six property-escape files) on a machine at load average 18–36, which time out there with the split off too (the JS1 subset run so). The eager stress run (`BNB_JS_CHUNK_CHARS=16`, nearly every function split) found the module export case `ChunkTests` now holds, then dropped nothing but such timeouts and two identifier tests of 5,000 statements, each its own chunk there. `-t:Sites` passed; `-t:Wpt` lost nothing to this change (`timer-nesting-not-inherited-in-microtask.html` fails as often with the split off).
- **Left:** J42 (the array literal), J43 (what is not split, the cost of a split hot function, the prefetch's lock and queue), J44 (never run on os.net).
