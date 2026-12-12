# Browser plan: a web browser on Blazor Native, with JavaScript compiled to IL

A web browser built as a Blazor Native app. It loads real pages over HTTPS, shows them with Blazor Native's engine, and runs their JavaScript **compiled to IL**, with no JavaScript VM: each JS function becomes a .NET method that the runtime's JIT compiles and optimises like any other. It is a project of its own, `blazor-native-browser`, beside Blazor Native (`../blazor-native`) and os.net (`../os.net`), and consumes Blazor Native as packages.

The plan covers the browser's own work: the JavaScript compiler and runtime library, the web APIs, the network layer, and the browser app. It names what it needs from Blazor Native (§4.2) and from os.net (§4.3), but that work is planned and done in those projects.

## 1. Starting point

### 1.1 Decisions already taken (user, 2026-12-12)

- **JavaScript is compiled to IL, not interpreted.** No separate JS VM: JS objects are .NET objects on the .NET GC, built-ins are a C# library, and compiled code is ordinary IL. Machine-level optimisation is the JIT's job (RyuJIT, with os.net's tiering and PGO); the compiler's job is to emit IL the JIT can optimise well. Interpreters (Jint's evaluator, QuickJS through wasm) were considered and rejected.
- **HTML and CSS belong to Blazor Native.** The HTML5 spec parser and web-compatible CSS are Blazor Native's work (§4.2). This plan does not schedule them.
- **Security is out of scope for now.** Same-origin policy, CORS, sandboxing, site isolation and the trust of web content are deferred (§5). Nothing here may make them impossible later.
- **The browser lives in its own project,** `blazor-native-browser`.
- **Target .NET 11 and use its latest features; prefer runtime and BCL facilities over our own** (user, 2026-12-12): net11.0 with SDK 11.0.100, C# at its newest; a runtime or BCL facility (runtime async, `SearchValues`, frozen collections, `Lock`, Reflection.Emit's newer builders) replaces code of our own where it is as fast or faster, measured where it matters (JS3's results, "Runtime async").

### 1.2 What Blazor Native gives (verified against `../blazor-native`, 2026-12-12)

- **A mutable DOM** (`1-engine/common/BlazorNative/markup`): `Document.CreateElement`, `ParentNode.AppendChild`/`InsertBefore`/`RemoveChild`, `Element.SetAttribute`, and a `MutationFeed` that the style and layout engines follow. Script can drive it directly; the DOM bindings are calls into these classes.
- **Events** (`markup/Events.cs`): `Element.AddEventListener` over a closed `UiEventType` set with capture. Web pages need event types named by string, `dispatchEvent` of synthetic events, `stopPropagation`/`preventDefault` semantics and passive listeners (§4.2).
- **Resource loading** through `IResourcePort` (`paint/ImageStore.cs`): `Load(url, documentLocation)` returns `byte[]` synchronously, and `DocumentLoader.Load` decodes images and loads fonts before it returns. A network has to load asynchronously and progressively (§4.2).
- **Nested documents** through `iframe` and a host-supplied `FrameResolver` (`view/DocumentFrames.cs`, Mirror-Plan.md N1). This is how the browser's own Razor UI can host a web page: the content area is a frame whose document the browser loads.
- **A strict markup parser** (Design.md §3.5) that rejects malformed HTML. Real pages need the spec parser (§4.2).

### 1.3 What os.net gives (verified against `../os.net`, 2026-12-12)

- **`DynamicMethod`** (OS-Plan D94): supported, but as a subset (Tech-Debt E49). The compiled code is never freed, calls to another `DynamicMethod` and `calli` are refused, and `CreateDelegate` compiles the whole method at once with no tiering. `RuntimeFeature.IsDynamicCodeSupported` stays false, so compiled `Regex` and expression trees fall back to interpreting. Assembly-, module- and type-builders are unsupported.
- **No on-stack replacement** (Tech-Debt E46). A method called once with a long loop stays at tier 0.
- **No background GC** (Tech-Debt R45, D95 wanted). Stacks are scanned conservatively and pin.
- **Network:** virtio-net and the RTL8125; IPv4, TCP, UDP, DHCP; a DNS stub resolver for A records (`OsNet.Network/DnsResolver.cs`); `HttpClient` over plain TCP; `System.Net.WebSockets`.
- **No TLS** (Status.md): System.Security.Cryptography's Unix PAL calls OpenSSL through `libSystem.Security.Cryptography.Native.OpenSsl`, which os.net does not provide.
- **Compression:** gzip, deflate and zlib in IL (`3-system/host/OsNet.Platform/CompressionNative.cs`). Brotli and Zstandard streams fail to start.
- **C to IL** (OS-Plan D91): wasi-sdk compiles C or C++ to wasm, and `wasm2il` translates it to an IL assembly at build time. Proven on Lua 5.1.5 and glslang.
- **Wall clock:** the CMOS clock, read once at boot (`1-boot/machine/time/RealTimeClock.cs`). There is no NTP. Certificate validity depends on this clock.

## 2. Goal and success criteria

- **A working browser.** A Blazor Native app with tabs, an address bar, back and forward, and reload. It loads ordinary sites over HTTPS, runs their scripts, and handles clicks, typing and form posts. It runs on os.net (QEMU and the device) and on a development machine (Linux, Wayland), from the same assemblies.
- **All JavaScript runs as IL.** Every script, including `eval`, `new Function` and inline event handlers, is compiled to IL before it runs.
- **JavaScript that conforms.** test262 pass rates are tracked per feature and per stage, the target being ES2025 minus the deferred items (§7).
  - **The scope is ES2025** (the user's decision, 2026-12-12): nothing newer is implemented, built-in or syntax, whether ES2026 has taken it or it is still a proposal (Temporal, explicit resource management, `Math.sumPrecise`, `Error.isError`, the upsert methods, `Promise.allKeyed`, JSON source text access, `Uint8Array` base64, the iterator proposals past ES2025's helpers, `Array.fromAsync`, import phases, decorators). Their test262 features are listed in `common/tests/test262-subsets/excluded-features.txt`, which every gate subset leaves out, so a later stage does not add them back unasked; moving the target is the user's call. With them left out the gate subsets stand at: JS1 7,032 of 7,212 (97.5%, unchanged), JS2 20,846 of 21,841 (95.4%), JS3 26,557 of 26,748 (99.3%); no test that passed before fails.
- **Faster than V8 where the code allows.** The benchmark set (§6) runs on Node (V8) and on the browser's engine, on the same machine. Expected to be ahead on typed numeric code, DOM-heavy code and regular expressions, and behind on polymorphic framework code. The numbers decide where the compiler's work goes.
- **Target sites as milestones** (fixed by SP0): L0 Hacker News; L1 TodoMVC ES5; L2 TodoMVC React 17 and Vue 3; L3 Speedometer's NewsSite-Next (about 1 MB of JS; its Nuxt variant is the first that needs modules); L4 a Wikipedia article; L5, a stretch checked live only, GitHub, BBC and YouTube. L1–L3 come from Speedometer 3's prebuilt copies (MIT) and are committed as fixtures, NewsSite's Unsplash images replaced; copies of real sites stay in an ignored cache.

## 3. Options and recommendations

### 3.1 How JavaScript runs

| Option | Verdict |
|---|---|
| An interpreter (Jint) | Rejected (§1.1): a separate VM, and its speed is capped by the evaluator |
| A C engine through D91 (QuickJS-ng) | Rejected (§1.1): a VM in a separate heap, a bridge to the DOM |
| **JS compiled to IL, one method per function, the JIT optimising** | **Chosen** |

### 3.2 Where compiled code lives

| Option | Verdict |
|---|---|
| **`DynamicMethod`, on every runtime** | **Recommended.** It is collectable, supported by CoreCLR and by os.net (D94), and gives one code path on the development machine and on os.net. It needs os.net's E49 work (§4.3) |
| `AssemblyBuilder` with `RunAndCollect` | Can define types (useful for JS classes, §3.5), but os.net has none and adding it is far more work than E49 |
| Generating C# and compiling with Roslyn | Roslyn runs on os.net, but compiling is seconds per script and adds nothing IL cannot express |

NativeAOT builds of Blazor Native apps cannot run dynamic code, so the browser does not target them.

### 3.3 The parser

| Option | Verdict |
|---|---|
| **Acornima (a .NET port of acorn; Jint's parser; BSD-3)** | **Decided (user, 2026-12-12): no hand-written parser where a maintained one exists.** Spec-complete ESTree, maintained, ES2024. Lazy parsing (§4.1) is built on it, by re-parsing a function's source range when it is first called |
| Our own | Rejected. A gap Acornima cannot fill is fixed upstream or worked around, not answered with a parser of our own |

### 3.4 The runtime library (object model, built-ins)

| Option | Verdict |
|---|---|
| Reuse Jint's object model and built-ins, replacing its evaluator with compiled functions | Rejected (SP2). A compiled function enters Jint only as a built-in: it cannot be constructed, has no `prototype` and is missing from `error.stack`. Constructors, generators, `async`, environments and modules are internal or tied to the evaluator, so reuse means a fork. `JsValue` is a class: numbers outside 0–10,239 allocate 32 B |
| **Our own object model and value type, designed for the compiler; built-ins written against it** | **Decided (SP2, 2026-12-12).** On a property-update loop, a struct value with a preset layout and a shape guard ran in 14 ms with no allocation, against 90 ms and 32 B per iteration through Jint's object model. Built-ins are estimated at 35–50k lines. Ported with notices where they do not depend on the value type: Jint's Date arithmetic and parsing, URI coding, JSON structure, typed-array conversions (BSD-2). Not ported: Jint's Dtoa, which derives from MPL code; .NET's shortest round-trip formatting replaces it |
| Reuse YantraJS's runtime | Rejected (SP2): values are classes too, strict mode only, no published test262 results, one main author. Its generator lowering and argument-passing convention are references |

### 3.5 JS objects and .NET types

JS classes and constructor-shaped objects would gain most from being .NET types with fields. os.net has no `TypeBuilder`, so there are two options:

- **Preset layouts:** a family of generic object classes with N typed slots plus an overflow dictionary, chosen per allocation site. This works everywhere today.
- **Real types:** add type definition to os.net's runtime.

Decided (SP1, 2026-12-12): preset layouts, sized per allocation site (§4.1). Real types only if measurements show the slots cost a lot.

### 3.6 Regular expressions

| Option | Verdict |
|---|---|
| **Translate JS patterns to .NET `Regex`** (IL through `DynamicMethod` once compiled) | **Decided (SP4, 2026-12-12).** Our own parser of JS patterns (ES2024 with Annex B and the `u`/`v` modes) rewrites them for .NET with no `IgnoreCase` or `ECMAScript` option: case folding done in the translation, every class an explicit set, the JS meanings of `.`, `\d\w\s`, `\b`, `^`/`$`, empty backreferences, captures reset per iteration and empty iterations rejected. A wrapper gives `exec`, `lastIndex`, `replace` and `split` their JS semantics. SP4 translated 99.1% of test262's valid patterns and all 430 patterns of seven large bundles exactly (71,808 of 71,810 matches), and rejected every invalid pattern it could check. .NET's engine was within 1.7× of V8 on every pattern measured and faster on six |
| A small JS-semantics backtracking interpreter over the translator's parse tree | **The fallback,** for what .NET cannot do exactly: case-insensitive backreferences on inputs holding one of the few characters whose .NET and JS case folding differ (each input is checked once), and anything else found later |
| Our own regex compiler to IL | Rejected unless os.net cannot provide what `Regex`'s compiler needs (§4.3) |

- **Interpreted first, compiled when hot.** `RegexOptions.Compiled` costs 0.3–17 ms at first use (median about 1 ms), and the interpreter runs 1–9× slower; a pattern is compiled after repeated use, as V8 tiers its regexes.
- **`NonBacktracking` is never chosen automatically:** .NET 11 gives a wrong match for `(?:x|)\d+` on `x=1=2` (index 4 instead of 2).
- **Unicode tables** (case folding, properties, `v`-mode emoji sequences) are generated from the Unicode data at build time.
- **`split` was 6× slower than V8,** as .NET copies substrings where V8 slices them: a question for how the runtime represents strings (§8), not for the regex engine.

### 3.7 DOM and web API bindings

| Option | Verdict |
|---|---|
| **Generated from the specs' Web IDL, read as webref's parsed JSON** | **Decided (SP3, 2026-12-12).** w3c/webref's `curated` branch publishes every spec's IDL already parsed by webidl2.js, W3C's maintained parser, as JSON (`ed/idlparsed`), and HTML's element-to-interface table (`ed/elements/html.json`). The generator reads it with `System.Text.Json`: no IDL parser is written, and no maintained .NET one exists. Licences pass: webref MIT; WHATWG IDL BSD-3 in code (specs CC BY 4.0); W3C specs under the W3C Software and Document License; Touch Events to be checked again at WP2 |
| Hand-written bindings | Rejected: WP1–WP5 need about 4,100 IDL lines, 296 interfaces and mixins, 78 dictionaries and 2,706 members |

- **The generator** is a C# build tool under `2-web/` run by an MSBuild target, over a pinned webref commit and a hand-written manifest per stage naming the interfaces and members bound and the .NET type each is over. It generates everything mechanical: interface objects and prototypes, conversions, overload resolution, dictionaries, unions, enums, `[SameObject]`, `[PutForwards]`, `[LegacyUnforgeable]`, `[Unscopable]`, and reflected attributes completely (330 of the 2,706 members). Each member's behaviour is a hand-written static .NET method; a missing one fails the build. SP3's prototype bound 14 interfaces and 99 members in 1,730 generated and about 450 hand-written lines; at that ratio WP1–WP5 come to about 45k generated and 10k hand-written. Not yet handled: `[EnforceRange]`, `[Clamp]`, iterables, custom-element constructors.
- **A pair per node** (SP3): a JS wrapper, made the first time script sees a node, held in a field on the engine's `Node` that the engine never reads. Against the node itself as the JS object, the pair is 2–3× faster on every later access (`el.id` 5.1 against 10.9 ns, a `nextSibling` step 4.0 against 11.1 ns) and needs no second object path in the runtime's generic operations; the node-as-object variants win only on a node's first touch, and break even after about five accesses. Against a `ConditionalWeakTable`, the field is 4× faster on first touch, about 5× on traversal, and shortens a full GC (27 against 45 ms). It costs 8 B on every node (3.9% of the engine's 207 B), and 56 B more on each node script touches. Until the field exists (Blazor Native, Browser-Requirements), a `ConditionalWeakTable` serves behind the same API.
- **For the runtime** (SP1, JS1): polymorphic inline caches in the bindings' property access; a single-entry cache made a DOM walk 8× slower.

### 3.8 HTTP

| Option | Verdict |
|---|---|
| **`HttpClient` (`SocketsHttpHandler`), HTTP/1.1 and HTTP/2 through ALPN; HTTP/3 off** | **Recommended.** Stock .NET on every runtime. HTTP/3 needs MsQuic, which is native |
| Our own HTTP stack | No reason |

The browser's network layer (§4.4) sits above `HttpClient`: cookies, the cache, request priorities, streaming into the parser.

## 4. Key design decisions and constraints

### 4.1 The compiler

- **Pipeline:**
  1. Parse, lazily: a function's body is parsed when it is first called. This is required, not an optimisation: YouTube ships 10.7 MB of JS, V8 pre-parses its 9.6 MB bundle in 152 ms, and a full parse runs at 10–30 MB/s (SP0). The pre-parse must reach at least 50 MB/s on SP0's 8.9 MB TypeScript bundle.
  2. Resolve scopes statically.
  3. Infer types within a function, and across a script for classes and functions called directly.
  4. Lower generators, `async`, destructuring, spread, iteration, optional chaining and classes to control flow and helper calls.
  5. Emit IL, one `DynamicMethod` per function, compiled at its first call.
- **The value is a 16-byte struct** (a double and an object reference; SP1, 2026-12-12). A class value allocated for nearly every computed number: 7.4 GB an iteration on nbody, and 3–7× slower on numeric code.
- **Objects use preset layouts with shapes and inline caches** (SP1): 2–7× faster than dictionary objects. The slot count fits each allocation site (binarytrees ran in 254 ms with 2 slots, 391 with 8, 792 with 16); the prototype lives in the shape, not in each object; prototype hits are cached against a counter that any prototype change bumps; each access site keeps up to four extra entries (SP3: a single-entry cache made a DOM walk 8× slower); globals and `Math` are direct handles in compiled code. Double-typed slots come with JS6.
- **Emit typed IL where types are proven,** a struct value where not. SP1's typed numeric locals took a numeric kernel from 24.6 to 6.6 ms (Node 6.3) and mandelbrot from 186 to 89 ms. Where a type is only likely, emit a cheap guard with a generic path in the same method: a built-in prototype's epoch, an object's layout. There is no deoptimisation; the generic path is the fallback. Hot polymorphic paths are left to the JIT's PGO and guarded devirtualisation.
- **Variables:** IL locals unless captured; environment objects otherwise. A per-iteration environment for `let` in loops only when a closure captures it.
- **Features that turn off static resolution** (direct `eval`, `with`, sloppy-mode mapped `arguments`) affect only the function that uses them. That function keeps its variables in environments with lookup by name. Other functions are unaffected.
- **Calls between compiled functions** (SP1): a direct `call` when the callee is known at compile time (15–35% faster than a delegate), a delegate otherwise. `calli` gained only 10–30% over delegates and is not designed around: CoreCLR refuses `ldftn` on a `DynamicMethod`, so its entry point is reachable only through private reflection. The JIT never inlines one `DynamicMethod` into another, so the compiler inlines small known callees itself.
- **Compile tiering is the runtime's** (the user's direction: optimisation is the JIT's job). The compiler's own cost, parsing, analysis and IL emission, was 30–70 µs a function (SP1). CoreCLR always compiles a `DynamicMethod` fully optimised, 1.1–2.3 ms a function; the same IL at tier 0 costs 0.11–0.24 ms but runs 4–5× slower. So `DynamicMethod`s tier as other methods do on os.net (Browser-Platform-Plan BP1), and the compiler does not tier by itself. On the development machine pages compile slower, which correctness work tolerates.
- **Deep recursion** throws JS `RangeError` before the .NET stack overflows.
- **Source positions** are kept for error stacks and `Function.prototype.toString`. A map from IL offsets to source is kept per method.
- **A code cache:** the emitted IL per script hash, so repeat visits skip parsing and emission.
- **Legacy features stay** where real pages use them. They take slow paths, not shortcuts: the plan does not drop features to gain speed, because guards make them cost nothing where unused. Annex B leftovers nobody uses can be deferred (§7).

### 4.2 What the browser needs from Blazor Native

Handed to Blazor Native as a requirements list (as its Embedding-Requirements.md is for the mirror), planned there:

- the HTML5 spec parser, with error recovery, feeding the same DOM, including `document.write` during parsing and incremental parsing as bytes arrive (met 2026-12-12 by Blazor Native's Web-Pages-Plan WE2–WE4, its Browser-Requirements WR1–WR3: the package `BlazorNative.Html`; the DOM nodes it cannot keep yet are its Tech-Debt E29);
- web-compatible CSS (floats, grid, and the rest of what real pages use) and quirks mode;
- an asynchronous resource port: bytes arrive over time, images and fonts load after the document shows, and the port reports progress and failure (met for NET1 by Blazor Native's Web-Pages-Plan WE1, 2026-12-12: Browser-Requirements WR11 and WR12, but for bodies as streams and frames inside a page, its Tech-Debt S131);
- events named by string, synthetic dispatch, the spec's propagation and default-action rules, and passive listeners;
- the DOM surface the bindings need: the full node and element API, `classList`, `dataset`, the CSSOM (`element.style`, `getComputedStyle`), geometry (`getBoundingClientRect`, offsets, scroll), ranges and selection, forms and their controls' values;
- incremental layout (Blazor Native Tech-Debt S51), as scripts change the DOM every frame;
- a frame or view hook for the browser's content area, built on `FrameResolver`, with navigation inside the frame (Browser-Requirements WR36–WR38). BR0 found today's resolver enough for a first shell, used as it is: it is synchronous, so the browser fetches a page and its linked resources before it changes the frame's `src`; a link followed in the frame reaches the resolver as its absolute URL, which the browser takes as a navigation request; the frame tells the host nothing (title, progress), which the browser reads from its own parse;
- **content frames in a view** (found at BR0; met 2026-12-12 by Blazor Native's Mirror-Plan N10, its Browser-Requirements WR44): an app started as a view of another app's page (os.net's desktop tab, Mirror-Plan N6) renders into a mirrored document the host lays out, and the host resolves its frames. The view now supplies its frames' documents through its mirror (`UiWindow.Mirror.FrameResolver`), each mirrored into the host over a lane of the view's channel, its resources sent as data, links followed in it reaching the resolver as in a window.

### 4.3 What the browser needs from os.net

Planned in os.net, each verified on the device:

1. **`DynamicMethod` completed (Tech-Debt E49):**
   - tiering through the precode like other methods, so first-call compiles are cheap;
   - collection with the last delegate;
   - calls to other `DynamicMethod`s and `calli`.
2. **Compiled `Regex`:** `Regex` checks `RuntimeFeature.IsDynamicCodeCompiled`, not `IsDynamicCodeSupported` (SP4, from dotnet/runtime's source), so os.net can turn on the one regex needs and leave System.Linq.Expressions on its interpreter. `RegexCompiler` makes three `DynamicMethod`s per pattern, whose scan calls the other two with a plain `call`: (1)'s calls between `DynamicMethod`s are what blocks it. Until then the interpreter gives the same results, slower.
3. **TLS:** dotnet/runtime's `System.Security.Cryptography.Native` shim and OpenSSL 3 (Apache-2.0), compiled to IL through D91 and bound as a native library (Native-Libraries-Plan NL1). Stock `SslStream`, `HttpClient` and X509 then work, including ALPN. Root certificates come from a store whose licence passes §5.4 (Mozilla's `certdata.txt`, MPL-2.0, accepted by the user on 2026-12-12).
4. **Brotli** (MIT) through D91, behind `System.IO.Compression.Native`'s Brotli exports. Until then the browser does not advertise `br`.
5. **A correct wall clock:** NTP, or confirmation that the CMOS clock is good enough for certificate validity.
6. Later: AAAA records and IPv6; OSR (E46) and background GC (R45), if the benchmarks show they matter.

On the development machine (Linux), all of these exist already, so browser work is not blocked by them.

### 4.4 The web platform layer

- **The event loop:** one per document (decided at WP1; how a page's frames share one is decided when they run scripts), on the UI thread through Blazor Native's dispatcher once the document is shown, and on the parser's flow before (WP1's results). It runs:
  - tasks, then the microtask queue drained after each;
  - the microtask queue is the realm's `IJobQueue` (`Realm.Jobs`, HostEnqueuePromiseJob; JS3): one queue set on every realm of a tab, its default `MicrotaskQueue` drained by `RunJobs`; HostPromiseRejectionTracker is `Realm.PromiseRejectionTracker`;
  - timers;
  - `requestAnimationFrame` before a frame the engine was going to draw anyway, so an idle page still costs nothing (Blazor Native's `UiWindow.RequestAnimationFrame`, whose callbacks run before the frame is styled and laid out: no engine change was needed).
- **Workers** are threads, each with its own realm, messages copied between them.
- **Network layer:** `fetch` and `XMLHttpRequest` over `HttpClient`, with streaming bodies; a cookie jar (RFC 6265bis; `CookieContainer` lacks SameSite); an HTTP cache honouring `Cache-Control`; a connection pool per origin; priorities between the document, scripts, styles and images.
- **Navigation:** history, `location`, forms (GET and POST, encodings), redirects, `<script>` loading (blocking, `async`, `defer`, modules), `<link>` preloads.
- **Storage:** `localStorage`, `sessionStorage` and cookies persisted per profile. IndexedDB later.
- **Every web API is portable .NET.** Nothing os.net-specific above the Blazor Native platform layer (os.net OS-Plan §3.14).

### 4.5 The project

- **Layout follows Blazor Native's:** layers that depend only on those below them, feature slices, a tree check, and host tools under `tools/`. **Decided at B0 (2026-12-12):**
  - `1-javascript/`: the runtime library in the layer's `common/` slice (`BlazorNative.Browser.JavaScript.Runtime`, the base the compiler emits calls into), the compiler in `compiler/` (`BlazorNative.Browser.JavaScript.Compiler`); a slice per later area (regex, say) as it comes;
  - `2-web/`: the web platform (§4.4): the network layer in `network/` (`BlazorNative.Browser.Web.Network`) from NET1 (decided then, 2026-12-12: a slice of its own, which the browser app and, from WP4, `fetch` use; it names nothing of Blazor Native), a page's scripts in `scripting/` (`BlazorNative.Browser.Web.Scripting`) from WP1 (decided then, 2026-12-12: the event loop, the script elements and the first bindings in one slice, which names Blazor Native's parser and DOM; it fetches through a delegate the app gives it, as a slice may not reference its sibling `network/`), the DOM bindings from WP2; `3-browser/`: the browser app (`app/`, `BlazorNative.Browser.App`, assembly `browser`), from BR0;
  - the root `common/`: `build/` (the targets of `BlazorNative.Browser.proj`), `tools/` (`tree-check.cs`), `tests/` (`BlazorNative.Browser.Tests`, one unit-test runner for every layer, the test262 runner `Test262`, from WP1 the web-platform-tests runner `Wpt` with its subsets and baselines, and the benchmarks with their runner `bench/JsBench`);
  - the project-wide docs stay at the root.

  Projects are named `BlazorNative.Browser.*`. Licences checked at B0: Acornima 1.9.3, BSD-3-Clause (its nuspec; `lib/` only, no build targets); test262, BSD-3-Clause with Ecma's note on patent claims, test data fetched into `build/` and never shipped; the test packages (xunit, its runner: Apache-2.0; Microsoft.NET.Test.Sdk: MIT), host only.
- **Licences** are os.net's rule (OS-Plan §5.4): open source with no further conditions, checked before a package is even spiked.
- **os.net runs the browser as an app** from an image definition (Build-Plan M17), like other Blazor Native apps.
- **Knowledge lives in the project:** this plan, a Tech-Debt register, Engineering-Notes, and a CLAUDE.md written at B0 on the model of Blazor Native's.

## 5. Risks and failure modes

- **Compile latency.** Pages ship megabytes of JS, and a large share of their functions run during load: of 689 on React TodoMVC 44%, of 46,133 on YouTube 18%, about 8,600 functions (SP0). At 1 ms a function that is 9 s, so lazy parsing, compiling at first call, tier 0 for new `DynamicMethod`s (§4.3) and the code cache are requirements, not optimisations. Budget: the compiler's own work at most 0.1 ms a function, measured from JS1 on everywhere; translation and the JIT's first compile together at most 0.2 ms a function on os.net once its tier 0 for `DynamicMethod`s lands (BP1). Today os.net compiles a `DynamicMethod` at 0.67–1.1 ms, CoreCLR at 1.1–2.3 ms (SP1).
- **GC pressure.** Numbers boxed by mistake, environment objects and closures allocate. The struct value and escape-free lowering limit it. os.net has no background GC yet.
- **No deoptimisation.** Code with types that change after a guard runs the generic path from then on. Recompiling a function whose guards keep failing is the remedy; whether it is needed is measured.
- **The code heap,** until E49's collection lands on os.net. Long sessions would grow it. The development machine is unaffected.
- **Spec surface.** ES and the web APIs are very large. test262 and the web-platform-tests keep progress honest; target sites keep it useful.
- **Engine dependencies.** The spec parser, web CSS and the asynchronous resource port are Blazor Native's. If they lag, the browser can only show well-formed pages.
- **Licences** of the Web IDL, the root certificates and any reused engine code: checked before use.
- **Deferred security** must stay addable. Origins are tracked on every document, request and storage area from the start, even while nothing checks them.

## 6. Test intentions

- **test262** (Ecma's conformance suite) runs on the development machine at every stage, its pass rate reported per feature and never allowed to drop. A subset runs on os.net.
- **web-platform-tests** subsets for the DOM, events, `fetch`, URL, encoding, timers and HTML parsing, once the bindings exist.
- **test262 runs in-process,** with real module semantics and `$262`, through B0's runner. Node's own harness starts a process per test (15 minutes for the suite) and runs module tests as classic scripts, so its module numbers are not a baseline. Against the ES2023 target Node passes 96.5% of 80,477 scenarios (SP0, test262 at `022c08cb`).
- **Benchmarks against Node** on the same machine, in four groups (fixed by SP0; 21 files, each self-timed and self-checking, licences recorded per file): numeric (Benchmarks Game nbody, spectralnorm and its Float64Array variant, fannkuch, mandelbrot; Octane navier-stokes and crypto), polymorphic objects (Octane richards, splay, raytrace, earley-boyer; JetStream hash-map and cdjs; ARES-6 air and basic; Benchmarks Game binarytrees; acorn from web-tooling-benchmark), regex (Octane regexp, regex-redux, RexBench UniPoker and OfflineAssembler), and DOM-heavy (js-framework-benchmark vanillajs and Speedometer 3's TodoMVC suites, against Chromium, as Node has no DOM). Steady and first-iteration times are both reported: on small workloads the first is 4–7× the steady average, which is where compile cost shows. Node's baseline is taken again on an idle machine before it gates anything.
- **Compile-time budget:** time from bytes received to first script run, on a fixed set of large bundles.
- **Target sites** (fixed in SP0): each loads, renders and responds to a scripted interaction. Checked against Chromium's screenshots, as Blazor Native's references are.
- **On os.net:** from NET0 on, every stage's gate runs on the device through `osnet-remote` as well as on the development machine.

## 7. Stages

Spikes first. Each spike is throwaway work in `.tmp/`, with its findings recorded in this plan and a decision taken before the stages it unblocks.

### Spikes

| Stage | What | Decides |
|---|---|---|
| SP0 | Target sites and benchmark set chosen; test262 and the benchmarks running on Node as the baseline | §2's milestones; §6's benchmark set. **Done 2026-12-12** |
| SP1 | A JS-to-IL translator for a strict subset (numbers, strings, functions, closures, objects, arrays, classes, `try`) over a minimal runtime, emitting `DynamicMethod`s. Run on the development machine and on os.net, against Node | The value representation; the call convention; preset object layouts (§3.5); compile cost per function. **Done 2026-12-12:** a struct value, direct calls else delegates, preset layouts with inline caches; tiering left to the runtime. All 11 JS1 benchmarks ran and passed their checks: within 1–2× of Node on fib, numeric loops and strings, 2–7× on most (richards 6.9×), over 8× on crypto, hash-map and nbody (11.6×, its fields not yet unboxed). In QEMU on os.net 10 of 11 ran, 1.2–5× slower than on CoreCLR; splay exhausted the managed heap and panicked the kernel (os.net's Browser-Platform-Plan) |
| SP2 | Jint's object model and built-ins without its evaluator, driving SP1's compiled functions; YantraJS reviewed the same way | §3.4: reuse, or our own runtime. **Done 2026-12-12:** our own |
| SP3 | One DOM interface (`Node`/`Element`/`EventTarget`) generated from Web IDL over Blazor Native's DOM, driven by compiled JS | §3.7: the generator's shape; one object or a pair per node. **Done 2026-12-12:** webref's JSON, a pair |
| SP4 | A JS regex corpus translated to .NET `Regex`, compiled and compared | §3.6: how far translation goes. **Done 2026-12-12:** translation with a small fallback |

### JavaScript

| Stage | What | Gate |
|---|---|---|
| B0 | The project: layout, build, tree check, CLAUDE.md, Tech-Debt, a test project; Blazor Native consumed as packages | Builds and tests on the development machine |
| JS1 | The compiler for strict-mode ES5 plus `let`/`const`, arrows, template literals and classes; the runtime's core objects and functions | SP0's JS1 subset of test262 (7,212 strict-mode language tests; Node 99.1%) at 90% or more, never dropping (Tech-Debt C1); the 11 benchmarks that need only JS1 run and pass their own checks, none more than 10× slower than Node unexplained; the compiler's own work at most 0.1 ms a function; the lazy pre-parse at 50 MB/s. **Done 2026-12-12:** 93.5%, the baseline stored; all 11 pass, 6 within 10× of Node and 5 at 11.5–16.8× (explained below); 85 µs a function; 57 MB/s (results below) |
| JS2 | Built-ins: Object, Function, Array, String, Number, Math, JSON, Error, Symbol, Map, Set, WeakMap, WeakSet, Date; Proxy and Reflect (Vue 3, target L2, needs them) | test262 for each built-in; the JS1 subset at 97%. **Done 2026-12-12:** the JS2 subset 94.6%, every built-in at 85–100% (table below), the baseline stored; the JS1 subset at 97.5%, reached with JS3's destructuring, spread and generators (results below) |
| JS3 | Iteration protocols, destructuring, spread, rest, generators, `async`/`await`, Promise, async generators | test262 for each. **Done 2026-12-12:** the JS3 subset 99.1% (every feature 98.2–100%), the baseline stored; benchmarks unchanged (results below) |
| JS4 | Modules: static and dynamic `import`, the module graph, top-level `await` | test262 module tests |
| JS5 | RegExp (§3.6) | test262 RegExp; SP4's corpus |
| JS6 | Type inference and typed IL; preset object layouts; guards with built-in prototype epochs | Benchmarks: the typed groups ahead of Node |
| JS7 | Sloppy mode and Annex B as pages use them: direct `eval`, `new Function`, `with`, mapped `arguments`, function-in-block, `__proto__` | test262 sloppy and Annex B tests |
| JS8 | Typed arrays, ArrayBuffer, DataView, BigInt, WeakRef, FinalizationRegistry, `Intl` (a subset over .NET globalization) | test262 for each |
| JS9 | Code cache (`PersistedAssemblyBuilder` can write compiled code as an assembly to load on a repeat visit: to weigh against keeping the emitted IL); recompiling functions whose guards keep failing, if JS6's measurements call for it | Repeat-visit compile time; polymorphic benchmarks |

**JS1's results (2026-12-12).** The runtime is `1-javascript/common/BlazorNative.Browser.JavaScript.Runtime` (values, objects, functions, the `Op` entry points compiled code calls, the realm, the built-ins), the compiler `1-javascript/compiler/BlazorNative.Browser.JavaScript.Compiler` (`ScriptCompiler`; the pre-parse, the scope analysis, the IL emission); their layout is in `1-javascript/README.md`. What JS1 decided beyond §4.1:
- **Calling convention:** a compiled function's `DynamicMethod` takes the function object, `this`, `new.target` and up to six parameters as IL arguments (an argument array beyond six, or when it uses `arguments`); calls go through per-arity virtual entry points (`Call0`–`Call3`), so no array is made, with the sealed `ScriptFunction` tested first. Direct `call`s go to function declarations never reassigned and, behind a guard on the closure's code, to the script's top-level declarations; a callee whose body is one small `return` is inlined at known call sites, its numeric arguments staying doubles.
- **Objects:** shapes hold the prototype and each property's attributes; presets of 2, 4, 8 or 16 inline slots, a literal sized by its property count and a constructor's instances by its `this.x =` assignments and fields (read when it is first constructed); dictionary mode after deletes, attribute changes or 64 properties; prototype hits cached under a global epoch that any change to a prototype bumps; a second own-slot entry inline and four polymorphic entries out of line. Errors are thrown by kind and made into objects in the realm of the code that catches them.
- **Lazy parsing** (§4.1, step 1): Acornima's tokenizer finds the plain functions (`function` declarations and expressions where the tokens cannot be a method named `function`); their bodies are cut from the skeleton Acornima parses and every identifier in them is taken as captured by them. A skipped body's early errors surface at its first call (Tech-Debt J1), so test262 parses eagerly.
- **Not in JS1, failing tests by it:** generators and `async` (about 95 subset tests), spread and destructuring (about 60), RegExp (about 40), direct `eval` seeing the caller's scope (about 40, Tech-Debt J2) and eval's statement completion values (about 50).

test262 (the compile engine, a fresh realm per test): **6,741 of the 7,212 JS1 scenarios pass, 93.5%** (Node 22: 99.1%), stored as the baseline `common/tests/test262-baselines/compile-js1.tsv` that the `Test262` target now compares against (Tech-Debt C1 closed).

Benchmarks (`-t:Bench`, median of 3 fresh processes each, Node 22.23.1 in the same session; the machine shared, load average 8–10, so Node's times are 10–30% above SP0's idle baseline), ms:

| Benchmark | Node first | Node avg | Engine first | Engine avg | Engine ÷ Node, avg | SP1's best, avg |
|---|---:|---:|---:|---:|---:|---:|
| nbody | 49.6 | 44.2 | 655 | 595 | 13.5 | 523 |
| spectralnorm | 39.0 | 32.9 | 251 | 234 | 7.1 | 185 |
| fannkuch | 144 | 141 | 867 | 751 | 5.3 | 474 |
| mandelbrot | 44.8 | 40.2 | 99.1 | 91.1 | 2.3 | 89 |
| navier-stokes | 15.5 | 1.90 | 95.9 | 21.8 | 11.5 | 11.7 |
| crypto | 8.7 | 1.73 | 309 | 21.8 | 12.6 | 15.3 |
| richards | 9.6 | 2.87 | 163 | 48.3 | 16.8 | 20.8 |
| splay | 21.6 | 23.5 | 212 | 191 | 8.1 | 160 |
| hash-map | 20.4 | 4.18 | 147 | 49.7 | 11.9 | 35.5 |
| cdjs | 42.8 | 12.4 | 377 | 72.6 | 5.9 | 49.3 |
| binarytrees | 129 | 111 | 510 | 441 | 4.0 | 388 |

All 11 pass their own checks. The five above 10×, and why (each the work of a later stage, none a defect of JS1's design):
- **nbody (13.5×)** is property arithmetic on doubles: each `b.vx` is a shape check, a 16-byte load and a number check, each store a 16-byte store with a GC barrier, where V8 keeps the fields unboxed. Typed `double` slots are JS6 (§4.1), as SP1 found (11.6× there).
- **richards (16.8×) and hash-map (11.9×)** are method calls through prototypes, polymorphic (richards' `run` sees four task shapes). A call costs a delegate invocation and a prologue (the stack check, the constants and the realm, `this` coerced in sloppy code) that V8 inlines away; the JIT never inlines one `DynamicMethod` into another, and inlining a method call needs the shape guards of JS6.
- **crypto (12.6×) and navier-stokes (11.5×)** are integer and double arithmetic over arrays in functions whose parameters and array elements are values: locals are typed only when every write is numeric, and parameters (any caller may pass anything) and elements stay `JsValue`s until JS6's typed entry points and typed arrays of numbers. Their first iteration (crypto 309 ms) also pays the JIT: every `DynamicMethod` is compiled FullOpts at its first call, 1.1–2.3 ms each on CoreCLR (SP1), until `DynamicMethod`s tier (os.net's BP1).

Against SP1's prototype (measured in another session, as loaded), JS1 is 1.1–1.6× slower on eight, about 2× on richards and navier-stokes, and equal on mandelbrot: it pays for full semantics (property attributes, getters on every prototype hit, sloppy `this`, temporal-dead-zone checks, stack checks, errors in the right realm) that SP1 skipped. What made it 1.5–3× faster than its own first runs is recorded in the commit `b6a8485` and in Engineering-Notes ("The JavaScript engine").

The compiler's own cost (`JsBench compile` over the 11 files: every function compiled, nothing run, so no JIT): **85 µs a function warm** (490 functions in 41 ms; per file 48–143 µs), of which parsing is about 40%, emission 45%, analysis 10%. Cold, the first script in a process takes about 75 ms more, the compiler's own code being JIT-compiled; JS9's code cache and an ahead-of-time compiled compiler are the answers for page loads.

The lazy pre-parse on SP0's TypeScript bundle (9.07 M characters): the tokenizer pass 116 ms and the skeleton's parse 43 ms, **57 MB/s** warm (median of 5), against Acornima's full parse at 224 ms (40 MB/s); V8's whole compile of that bundle is 58 ms (SP0).

**JS2's results (2026-12-12).** The built-ins are in `1-javascript/common/…Runtime/builtins/`, by area (`core/`, `indexed/`, `text/`, `numbers/`, `collections/`, `control/`; 1-javascript/README.md). Beyond what §3.4 decided:
- **Date** follows the specification's own day and time arithmetic on doubles (MakeDay, MakeDate, TimeClip, LocalTZA over `TimeZoneInfo.Local`), so the whole ±8.64e15 ms range works; years outside `DateTime`'s range are shifted by 400-year cycles only to find a zone offset. `Date.parse` takes the ISO format strictly, then the forms `toString` and `toUTCString` produce and V8's common legacy forms. Written anew, nothing ported.
- **Map and Set** are a `Dictionary` keyed by SameValueZero beside an insertion-ordered entry array whose deleted entries stay as holes until it compacts; a compaction or `clear()` records how positions moved, and an iterator catches up when it next reads, so iterators stay live without registering with their table. WeakMap and WeakSet are `ConditionalWeakTable`s (symbols allowed as keys). The ES2025 Set methods are in. (The upsert proposal's `getOrInsert`/`getOrInsertComputed`, `Promise.allKeyed`/`allSettledKeyed`, `Math.sumPrecise`, `Error.isError`, the `Error.prototype.stack` accessor, `JSON.rawJSON`/`isRawJSON` with the reviver's source text, and `Symbol.dispose`/`asyncDispose`, added at first because this test262 commit tests them, were taken out again under the ES2025 scope, §2.)
- **Proxy** is a sealed `ProxyObject` (and `ProxyFunction` for callable targets, so calls, `new`, `typeof` and `extends` take their usual paths) over one core holding every trap's invariant checks. Every proxy has one dictionary shape that no inline cache stores, so the hit path checks nothing new; the prototype-chain walks of `[[HasProperty]]`, `[[Get]]` and `[[Set]]` hand over to a proxy they meet. Two fast paths that skipped a trap were found and fixed with tests (Engineering-Notes, "Proxies and the fast paths").
- **Also:** `AggregateError`; the URI functions, `escape` and `unescape`; full Unicode special casing in `toLowerCase`/`toUpperCase`; `Math.f16round`; Annex B's `__defineGetter__` family and HTML string methods. `match`, `search`, `split` and `replace` with a string pattern work without RegExp (JS5): a pattern with no regex syntax is matched literally, any other throws a SyntaxError naming JS5.
- **A script's completion value** (eval's result) now follows the specification through blocks, branches, loops and `try`, and strict eval is parsed strict by the parser's flag: 78 JS1 scenarios.

test262, the JS2 subset (`common/tests/test262-subsets/js2.txt`: every test of the directories below, sloppy and strict, 22,353 scenarios; baseline `compile-js2.tsv`): **21,140 pass, 94.6%** (17,913 at its first baseline, before Proxy, the collections and the fixes):

| Built-in | Pass | Total | % | | Built-in | Pass | Total | % |
|---|---:|---:|---:|---|---|---:|---:|---:|
| Object | 6,592 | 6,802 | 96.9 | | Map | 399 | 405 | 98.5 |
| Array | 5,703 | 6,129 | 93.0 | | JSON | 316 | 332 | 95.2 |
| String | 2,138 | 2,443 | 87.5 | | Reflect | 306 | 306 | 100 |
| Date | 1,196 | 1,220 | 98.0 | | WeakMap | 281 | 281 | 100 |
| Function | 758 | 893 | 84.9 | | Symbol | 188 | 192 | 97.9 |
| Set | 718 | 764 | 94.0 | | NativeErrors | 188 | 188 | 100 |
| Number | 676 | 680 | 99.4 | | Error | 176 | 186 | 94.6 |
| Math | 652 | 654 | 99.7 | | WeakSet | 170 | 170 | 100 |
| Proxy | 582 | 607 | 95.9 | | Boolean | 101 | 101 | 100 |

What fails is nearly all later stages' work: RegExp literals and the `RegExp` global (JS5; about 440 scenarios, test262's matcher of native function source included), typed arrays and BigInt (JS8; about 260), `with` and sloppy-mode details (JS7), and the bugs filed as Tech-Debt J8–J11. The JS1 subset: **7,032 of 7,212, 97.5%** (93.5% at JS1); the gate's 97% needed JS3's destructuring, spread and generators, so JS2 and JS3 closed together.

**JS3's results (2026-12-12).** Destructuring, spread, rest and optional chaining are lowered in the emitter (`FunctionEmitter.Patterns.cs`; array patterns over the iterator protocol, with an array fast path while `@@iterator` and `next` are the built-ins'), Promise and its job queue are the runtime's (`builtins/control/`, §4.4's seam `Realm.Jobs`), and generators and async functions are state machines in IL:
- **Two `DynamicMethod`s per suspending function.** Its calls reach the first, which binds the parameters (into environments: the function scope of a generator or async function is all captured) and hands the frame to the runtime's driver; the second, the body (`js:NAME*`, a `CodeBody` delegate), runs the statements and returns at each `yield` or `await` with the point's number in the frame. Generators, async functions and async generators share one frame type, `GeneratorObject`; their drivers are GeneratorResume, the Await loop over `Promises.PerformPromiseThen`, and the async generator's request queue (AsyncGeneratorEnqueue, CompleteStep, DrainQueue, AwaitReturn).
- **Suspending saves every IL local** of the body into the frame's spill arrays and a resume restores them all, then branches to the point. IL enters a `try` block only at its first instruction, so each `try` of a body begins with a check that, when resuming, branches to a dispatch emitted at its end, which goes on inward; JavaScript `catch` blocks run after the IL handler, not in it, so they may suspend too, and the lowered `finally` already runs outside. A resume by `return()` jumps to the function's return through the `finally` blocks and `for-of` closes around the point, as a `return` statement would.
- **The IL stack must be empty at a suspension** (and where a `try` begins): an expression whose later operand suspends evaluates its earlier operands into locals first. The same spill lets an array pattern's `try` sit inside an expression. It costs nothing where nothing suspends, and reorders two rare observable steps (Tech-Debt J7).
- **`yield*` and `for await`** are loops in IL around runtime steps (`Op.YieldStar`), every await they need a suspension point of the body.

- **Runtime async, measured and kept off** (2026-12-12, .NET 11's runtime-async methods, ECMA-335's async flag): an async function's body can instead be a runtime-async method, each `await` an `AsyncHelpers.UnsafeAwaitAwaiter` on the engine's `JsAwaiter` (never complete, so the body always resumes from a promise job, in test262's order; the job that resumes the body also settles its promise when it ends, as a task continuation would run later or on another thread), the JIT keeping only what is live across it. A `DynamicMethod` cannot carry the flag in .NET 11 (dotnet/runtime#118074, milestone 12), so such bodies are `MethodBuilder` methods in a collectible assembly per emission batch, with no direct calls to the `DynamicMethod`s. Against the state machine, back to back: the JS3 subset gives the same 26,557 of 26,748 either way; an `await` costs 177 ns against 172 (a loop of a million, its promise job included: the job dominates both); a first call of an async function costs 1,970 µs against 888 (500 small async functions, each compiled at its first call: the emission 180 against 84 µs a function, the JIT about 2,000 against 1,000 µs). The state machine stays the default; runtime async is `CompileOptions.RuntimeAsync` (`BNB_JS_RUNTIME_ASYNC=1`), kept to measure again when `DynamicMethod`s may be async (.NET 12) or a whole script's async bodies are emitted in one batch. Async generators keep the state machine: their `yield` needs it, and their awaits would pay the same first-call cost.

test262, the JS3 subset (`common/tests/test262-subsets/js3.txt`: the built-ins JS3 brings and the 12,814 language tests carrying a JS3 feature or in a JS3 directory, sloppy and strict, 27,012 scenarios; baseline `compile-js3.tsv`): **26,765 pass, 99.1%**. By feature: destructuring-binding 13,201/13,201, async-iteration 9,733/9,832 (99.0%), generators 8,006/8,025 (99.8%), default-parameters 4,562/4,578 (99.7%), Symbol.iterator 3,336/3,354 (99.5%), async-functions 1,188/1,206 (98.5%), Symbol.asyncIterator 1,070/1,072, object-rest 712/712, rest-parameters 384/384, object-spread 238/238, destructuring-assignment 213/213, optional-chaining 110/112; built-ins Promise 1,446/1,458 (99.2%), GeneratorPrototype, GeneratorFunction, AsyncFunction, AsyncGeneratorPrototype, AsyncGeneratorFunction and AsyncFromSyncIteratorPrototype all 100%. What fails: `import()` (JS4), `with`, direct eval's scope and mapped `arguments` (JS7), typed arrays and BigInt (JS8), explicit resource management (`using`, `Symbol.asyncDispose`: not in the plan's ES2023 target), RegExp (JS5).

Benchmarks (`-t:Bench`, median of 3 fresh processes, Node 22.23.1; JS1's HEAD and JS3 measured back to back in one session, load average about 9): every benchmark within 2% of before (nbody 503 → 498 ms, splay 140 → 139, hash-map 40.0 → 39.6, binarytrees 322 → 321; ratios to Node unchanged: 2.2× mandelbrot to 17.1× richards). The compiler's own cost, warm, 66 → 78.5 µs a function in that session (budget 100 µs; the new patterns' and suspension's analysis, the function-wide scan for suspension points made cheaper since).

### Web platform

| Stage | What | Gate |
|---|---|---|
| WP1 | The event loop, timers, microtasks, `requestAnimationFrame`; `console`; `<script>` blocking, `async`, `defer` | A page's inline and external scripts run in spec order; WPT timers. **Done 2026-12-12:** a page of inline, external, `async`, `defer` and written scripts runs in Chromium's order; the WPT `wp1` subset at 28 of 50, every script test of the timers and the microtask queue passing but the two that need `MutationObserver`, the baseline stored (results below) |
| WP2 | DOM bindings generated from Web IDL: Node, Element, Document, events, attributes, `classList`, `dataset`, the CSSOM, geometry; inline event handlers | WPT DOM and events subsets; TodoMVC vanilla works |
| WP3 | Forms and their controls, navigation, history, `location`, form submission | Scripted navigation and a form post on a target site |
| WP4 | `fetch`, `XMLHttpRequest`, URL, encoding, Blob, FormData, AbortController, streams | WPT fetch, URL and encoding subsets |
| WP5 | Storage (cookies via the network layer, `localStorage`, `sessionStorage`); workers; `postMessage` | A framework SPA target loads and works |

**WP1's results (2026-12-12).** A page's scripts are `2-web/scripting/BlazorNative.Browser.Web.Scripting` (`2-web/README.md`), portable .NET naming Blazor Native only for its HTML parser and DOM; the browser runs them through `Native/PageScripts.cs` (`--Browser:Scripts=false` turns them off). What it does and what WP1 decided:
- **One realm and one event loop per document** (`PageScripting`), made when the parser begins it and let go at `DocumentUnloaded` (a document parsed but never shown goes with it: `PageScripts` holds it weakly).
- **Who runs the loop changes once.** While the page is parsed, off the UI thread and before it is shown, the parser's flow runs it: the parser's synchronous `ScriptReached` callback runs inline scripts where it stops (so a script `document.write` writes runs nested, inside the write, as HTML says), and wherever the parser waits, for a parser-blocking script or for the network's next piece, the loop's ready tasks run (HTML's "spin the event loop": timers fire and `async` scripts run while a blocking script loads). Between the end of the parse and the page's being shown nothing runs, as the engine reads the document off the UI thread then. At `DocumentLoaded` the loop moves to the UI thread (`EventLoopHost` over the components' synchronization context), a turn posted only when work arrives, at most 8 ms of tasks a turn before a frame may be drawn; `requestAnimationFrame` goes to `UiWindow.RequestAnimationFrame`, which runs callbacks before the frame is styled and laid out, at the display's pace (60 a second headless, nothing changing or not). The engine needed no new hook.
- **The IPageScripts seam changed:** `ScriptReachedAsync(PageScript)` gave way to `Begin(Uri, HtmlDocumentParser)`, returning the document's `PageScripting`, which `PageParser` drives (`ParseAsync`, `WhileWaitingAsync` around each network read, `FinishParsingAsync` once the input is closed).
- **Script processing** follows HTML's "prepare the script element" for parser-inserted scripts: the type from `type` or `language` (data blocks skipped, the legacy `for`/`event` check), external scripts fetched through the network layer as the page's requests (destination script) and decoded by BOM, response charset, `charset` attribute, else UTF-8; parser-blocking without `async` or `defer`, the list run at the end for `defer`, a task on arrival for `async`; `async` and `defer` ignored on inline scripts; a microtask checkpoint after each script once no script runs; `readyState` loading, interactive, complete with `readystatechange`; `DOMContentLoaded` after the deferred scripts; `load` once the page is shown and its `async` scripts ran (images do not delay it yet: Tech-Debt W4). Module scripts and import maps are skipped until JS4, and a `nomodule` classic script runs, as in a browser without modules (W3). Style sheets do not block scripts (W1); a `document.write` without an insertion point is ignored (W2).
- **Timers** (HTML §8.6): ids shared by `setTimeout` and `setInterval`, the timeout converted as WebIDL's `long`, a string handler taken at the call and compiled when it runs, extra arguments passed, ordered by due time then by setting, the 4 ms clamp past nesting level 5 (a microtask nests nothing). Exceptions out of scripts, timers, microtasks and frame callbacks are reported as `error` events at the window and `onerror`, then on the console unless cancelled; unhandled rejections fire `unhandledrejection` after the checkpoint.
- **The bindings are hand-written and deliberately small** (W6, replaced by WP2's generated ones): `window`, `self`, `top`, `parent`, `frames`, the timers, `queueMicrotask`, `requestAnimationFrame`, `cancelAnimationFrame`, `console` (the Console Standard's format specifiers, counts, timers, groups), `performance.now` and `timeOrigin`, `reportError`, `addEventListener` and its kin on the window and the document, a read-only `location` and `navigator`; `document.write`, `writeln`, `title`, `readyState`, `URL`, `getElementById` and `body`, their elements with only `id`, `tagName` and `textContent` (the same object each time, through a `ConditionalWeakTable` until WP2's wrapper field).
- **The script-order page** (`ScriptOrderTests`, through the browser's own `PageParser` over the network as the page arrives): two inline scripts with a promise and a zero timeout, a slow parser-blocking script, `defer` and `async` external scripts, an inline `document.write` of an inline and of an external script, inline scripts with `defer` and `async`, a script in the body writing a paragraph, `DOMContentLoaded` and `load` listeners. Chromium 158 (headless, `--dump-dom` with a virtual time budget, three runs alike) and the browser give the same order, `inline1 micro1 timeout0 extA written-inline after-write after-write-ext written-ext inline-after-written-ext readyState:loading inline-defer-runs-now inline-async-runs-now body-inline defer1:interactive defer2 DOMContentLoaded:interactive async1 load:complete`, and the browser drew it, written into the page by a timer after `load`, with the written paragraph where the script stood (checked headless by eye).
- **The web-platform-tests** (`-t:Wpt`, common/tests/Wpt; licence BSD-3-Clause, test data fetched at a pinned commit into `build/deps/wpt`, never shipped): the runner fetches WPT at `3d7a5a5c` (sparse: testharness.js and `html/webappapis/`), runs each subset's tests through the browser's scripting on an event loop of their own, testharness.js reporting through a completion callback served in place of `testharnessreport.js`, as the suite's own runners do, and compares with a stored baseline, failing when a subtest that passed does not. Script tests (`.any.js`, `.window.js`) run in a window global without `document` (`ShellGlobal`), where testharness.js takes its shell environment; its window environment writes results into the page and needs WP2's DOM, so the page tests fail at load for now (W6). testharness.js needs RegExp, which is JS5's: the runner gives its realms a stand-in over .NET's `Regex` (Tech-Debt C3). The `wp1` subset (timers, the microtask queue, animation frames; 33 files, the harness's status counted as a subtest): **28 of 50**: all 11 script tests of the timers (clearing from a callback, clearing across kinds, the evil spec example, missing, negative and 2³² timeouts, 0 ms before 1 ms, interval and timeout sequencing), both `queueMicrotask` script tests, and the microtask queue's window test but its two `MutationObserver` subtests; the 20 page tests wait for WP2. Three runs alike, 1.7 s each.
- **The app, headless**, on a page whose script writes a block with `document.write` and whose timer changes a paragraph's text after 300 ms and logs from the next frame callback: the block styled by the page's sheet, the paragraph changed, the frame's callback after it (`AppTests.AScriptWritesIntoThePageAndATimerChangesIt`, its frame looked at); an idle page with an interval of three ticks drew 5 frames in 3 s.
- **No realm outlives its page.** `NoRealmOutlivesItsPageAcrossNavigations` loads a page with an interval, a frame-callback loop, a pending promise and 10,000 objects 30 times, each unloaded with its timers live: every realm is collected and the heap does not grow between the 10th and the 30th. It found the engine keeping one realm alive per thread that ran script: `Op.IndexSafe`'s thread-static cache held a prototype (and through it its realm's whole heap), now a weak reference (engine change named in the commit).
- **On os.net** (os.net master `73955e0` with its uncommitted work of the time): the `browser` image builds with the browser's four new assemblies named in its `4-apps/layer.targets` (the engine's runtime and compiler, Acornima, the scripting); not booted with a scripted page yet (Tech-Debt W8).
- **Measured** (the development machine, Release, load average about 6): a page's realm with the compiler installed and the bindings 0.36–0.41 ms (23 ms for the first in a process, the runtime's own JIT). The first script of a page, a small one (a loop calling a function ten times): cold, the first in the process, 50–62 ms to compile (most of it the compiler's own JIT) and 6–10 ms to run; warm, on later pages, 0.14–0.16 ms to compile and 2.2 ms to run (the run is the JIT of its `DynamicMethod`s at full optimisation, BP1 tiers them on os.net). In the app the first script of `order.html` compiled in 62.5 ms and ran in 5.8 ms, the 14 scripts together 125 ms. The event loop's turn: a timer task (set, due, run, checkpoint) 0.9–1.3 µs over 10,000 to 100,000 zero timeouts, 4.6 µs over 1,000; a bare task queued from another thread 0.2 µs; a turn round trip between threads 1.0 µs; in the app, a zero timeout set in a frame callback reached its callback in 6 µs median (p90 10 µs) on the UI thread. Frame callbacks ran 61 times a second with nothing changing and 56 changing the page each time.

### Network

| Stage | What | Gate |
|---|---|---|
| NET1 | The network layer over `HttpClient`: an asynchronous resource port for Blazor Native, redirects, the cookie jar, the HTTP cache, a pool per origin, streaming into the parser | Pages load over HTTP and HTTPS on the development machine; cache hits measured. **Done 2026-12-12** (results below) |
| NET0 | os.net's TLS, Brotli and wall clock (§4.3, items 3–5; planned and done in os.net) | `HttpClient` fetches a real HTTPS page on the device |
| NET2 | HTTP/2 through ALPN, priorities, preloads | A target site's load time against HTTP/1.1 |

**NET1's results (2026-12-12).** The network layer is `2-web/network/BlazorNative.Browser.Web.Network` (`WebNetwork`, one per profile; `2-web/README.md`), portable .NET over `HttpClient`; the browser loads through it (`Model/NetworkPageLoader.cs`, replacing BR0's `SimplePageLoader`: Tech-Debt N1 closed) and gives the engine a page's resources through Blazor Native's new asynchronous port (`Native/PageResources.cs`, Web-Pages-Plan WE1: Tech-Debt B1 closed). What it does and what NET1 decided:
- **Requests** (`WebRequest`) carry their destination (document, frame, style, script, image, font, fetch), a cache mode (the Fetch standard's: default, no-store, reload, no-cache, force-cache), the initiator's origin, the referrer and the top-level URL, so origins are on every request (CLAUDE.md); responses (`WebResponse`) carry the final URL, the redirect chain, status, headers, media type and charset, where the cache put them, and the body as a stream read as it arrives. `file:` and `data:` answer from the layer too; `about:` stays the app's.
- **HTTP**: one `SocketsHttpHandler`, HTTP/1.1 (HTTP/2 is NET2), cookies and redirects off in the handler and done here, gzip and deflate always and Brotli when a probe at start decodes it (true on the development machine; os.net has none yet, §4.3 item 4), a 15 s connect and 30 s header timeout and none on the body, `User-Agent`, `Accept` by destination, `Accept-Language` from the UI culture, `Referer` by `strict-origin-when-cross-origin`, `Origin` on unsafe methods. HTTPS through the system's roots, or roots a profile names (`NetworkOptions.TrustedRoots`, a custom trust store, which the tests use with a CA they make; nothing turns verification off).
- **A pool per origin**: the handler's, at most six connections an origin, idle ones kept 90 s. Measured against Kestrel: five requests in a row take one connection; twelve at once open six and the seventh waits for one.
- **Redirects**: followed here (at most 20), each hop's `Set-Cookie` stored before the next is asked for, the chain reported (`WebResponse.Redirects`, and the browser shows the final URL); 303, and 301 or 302 after a POST, become a GET without the body; a fragment carries over; a stored 301 or 308 is followed from the cache.
- **The cookie jar** (`CookieJar`, RFC 6265bis; not `CookieContainer`, which has no `SameSite`): host-only and domain cookies, default paths, `Max-Age` before `Expires` (the cookie-date algorithm), 400 days at most, `Secure` only over `https` and no insecure shadowing of a Secure cookie, the `__Secure-` and `__Host-` prefixes, `SameSite` (a missing one taken as `Lax`; `None` only with `Secure`; Strict and Lax kept off cross-site subresources, Lax sent on a top-level navigation by a safe method; a cross-site response cannot set them), 50 cookies a domain. Sites are approximated without the Public Suffix List (Tech-Debt N2).
- **The HTTP cache** (`HttpCache`, RFC 9111, private, in memory, 64 MiB): `GET` responses by URL and `Vary`; fresh by `max-age`, `Expires` or 10% of the age since `Last-Modified` for the statuses cacheable by default; `no-store`, `no-cache` and `must-revalidate` honoured; stale ones revalidated with `If-None-Match` and `If-Modified-Since`, a 304's headers merged; an unsafe method's success invalidating the URL; least recently used out first. The browser loads a page with the default mode, Reload with no-cache (the page revalidated), Back with force-cache (what was shown, however stale). Bodies are stored as they stream past, once read to their end.
- **Streaming into the parser** stops at the parser: the layer streams, but the page is read whole for the strict parser and the engine's port takes whole bodies (Tech-Debt N4, waiting for Browser-Requirements WR1 and WR2). Since 2026-12-12 the page's body goes into Blazor Native's HTML parser as it arrives (N4 closed; BR0's results, "The HTML parser"); its resources' bodies still arrive whole.
- **Pages show before their images.** In a window the page's view is made off the UI thread by `DocumentLoader.LoadAsync` once its head's sheets, their imports and their fonts arrived; images, backgrounds and sheets a change adds arrive afterwards without blocking, each laid out at the next frame, and a page's fetches end when it is no longer shown. Two paths keep BR0's synchronous reads, now as their own items: a page's own iframes (Tech-Debt B4) and the page as a desktop tab, whose mirror reads synchronously (Tech-Debt B5).
- **Tests** (all on loopback): `NetworkTests` (14, Kestrel; HTTPS through a test-made CA and a refused chain, redirects, cookies across hops and per site, `SameSite`, cache hits, revalidation, the cache modes, `Vary` and invalidation, the pool, a body streaming before it ends, gzip, the headers, `data:` and `file:`), `CookieJarTests` (12), and in the app (`AppTests`): a page shown in 207–228 ms while its image takes 1.5 s, the image and a background only paint asks for drawn afterwards, and Back served from the cache with its sheet not asked for again (`browser: shown … (cache: Hit)`). `-t:Test`: 119 tests passing, the tree check clean (run in a worktree at `HEAD` with these changes, as another stage's uncommitted work did not build in the main tree).
- **Cache hits measured** (`NetworkTests.MeasuresWhatTheCacheSaves`: 30 resources of 20 KB behind a server that answers after 20 ms, six at a time, the development machine; three runs alike): cold 145–147 ms and 30 requests; again 43 ms and 10 requests, 20 fresh hits and 10 revalidations by 304, 585 KiB from the cache; Reload 103–104 ms and 30 requests, the 10 with validators answered by 304 (195 KiB not sent again). In the app a page served from the cache was ready in 263 ms against 207 ms from the network on its first load: most of a load here is the engine's work and the JIT, not the network.
- **On os.net** (QEMU, os.net `a277b98` with its image naming the new assembly, Blazor Native `2fbeb48`): in the `browser` image, full screen, a page from the development machine showed in 87 ms with its sheet from the cache and its background, its 2-s image arriving after (the frames read through VNC about 1 s and 4 s after Enter), the visit's cookie sent with the requests after it, Back from the cache in 2 ms and Reload fetching again. In the `desktop` image's tab (a view) the same page took 2,037 ms, the prefetch waiting for the image (Tech-Debt B5), and its background was not drawn, as the host reads it on its UI thread before the guest sent it (Blazor Native's S130); the next page by a link took 12 ms with its sheet from the cache, Back 1 ms from the cache with no request, and a `file:` copy on `/disk` showed in 7 ms. `https:` was not tried there: os.net has no TLS until NET0.
- **Real sites by hand** (the network layer alone, twice each): `https://example.com/` 200, then revalidated by 304; `http://info.cern.ch/` stored, then a fresh hit in 0 ms; `https://www.w3.org/` not storable (no validator or lifetime), a `SameSite=None; Secure` cookie for `w3.org` from a domain attribute; `https://httpbin.org/cookies/set?…` its 302 reported and its cookie stored on the redirect's hop, host-only; `https://lite.cnn.com/` (257 KB) and `https://en.wikipedia.org/wiki/HTTP` (612 KB) loaded, Wikipedia revalidated on the second visit, domain cookies for `cnn.com` and `wikipedia.org`; `https://danluu.com/` revalidated; `https://text.npr.org/` a 403 page; `http://neverssl.com/` no answer in 30 s. Brotli was decoded where offered. In the app, headless: `http://info.cern.ch/` and `https://www.w3.org/` now show (the first pages from the internet to pass the strict parser; W3C's with its sheets and images, laid out unlike Chromium: its grid ignored, link targets printed after the links), while `example.com` (an unquoted attribute) and `danluu.com` (a second root element) are refused, as at BR0.

### The browser app

| Stage | What | Gate |
|---|---|---|
| BR0 | The UI shell, to integrate the JS engine into: the app in Razor on Blazor Native with its toolbar (back, reload, the address, a settings menu), a content frame showing the document at the URL through the engine's `FrameResolver`, the history, the page's title, an error page with the strict parser's diagnostics; `file:`, `http:` and `https:` through a temporary loader behind `IPageLoader` (NET1 replaces it); the JS seam (`IPageScripts`) with a no-op; runs in a window and headless; a package of the published app (`-t:Pack`) and, in os.net, an image definition (`browser`) and a desktop tile | Unit tests of the address, history, loader, navigation and error page against local files and a local HTTP server; the app headless, its frames looked at; on os.net in QEMU and on the device. **Done 2026-12-12** (results below) |
| BR1 | Real sites over the full network layer: the content area on NET1's asynchronous port and Blazor Native's content-area hook (WR36–WR38), forward; a desktop tab on os.net that shows pages (done early, 2026-12-12: BR0's results) | Static target sites load on the development machine and in QEMU |
| BR2 | Tabs, each with its own event loop and realm, released when closed; the downloads, history and settings pages | Ten tabs open and closed without growth on the development machine; on os.net once E49's collection lands |
| BR3 | All target sites on the device through `osnet-remote`, with the benchmarks | §2's criteria on the device |

**BR0's results (2026-12-12).** `3-browser/app/BlazorNative.Browser.App` (assembly `browser`): `Components/` (`BrowserPage.razor`, the whole document: the toolbar, a 2 px progress bar, the content frame, the settings menu over a scrim, the error panel) and `Model/` (`Browser`, the navigation; `BrowserHistory`; `Address`, the address bar's text to a URL; `SimplePageLoader`; `MediaTypes`) name nothing of Blazor Native; `Native/` holds the startup and `NativeContentArea`, the content frame on the engine. Icons are SVG files in `wwwroot` drawn as `img`s (the engine parses inline `svg` but does not draw it); no icon font.
- **How a page shows:** the loader fetches it off the UI thread; plain text and PNG or SVG images are wrapped in a document; `NativeContentArea.PrepareAsync` parses it with the strict parser off the UI thread (a refusal gives the error page with its located errors) and fetches its linked sheets (their `@import`s and `@font-face` sources) and images into the page's `PageResources`; on the UI thread `Show` loads it with the engine's `DocumentLoader` through that port, tells `IPageScripts`, and gives the frame a new `src` (`browser-page:N`) that its resolver maps to the view. The engine's port is synchronous: a resource found only later (a background image, an image added by a change) blocks for one request (Tech-Debt B1).
- **Navigation:** Enter in the address navigates; a link followed in the frame reaches the resolver as its absolute URL and becomes a navigation; a fragment of the same document scrolls there. The history gains an entry when a navigation ends, shown or failed; Back and Reload move or keep the entry (nothing is cached: each loads again); a navigation supersedes one still loading. An HTTP error with a page shows the page; with none, an error page.
- **The JS seam** (`Native/IPageScripts.cs`): `DocumentLoaded(PageDocument)` before the document is first styled and laid out, and `DocumentUnloaded(PageDocument)` when it is no longer shown, on the UI thread; `PageDocument` is the URL after redirects, the engine's `Document`, its `script` elements in document order and its `DocumentView`. BR0 registers `NoPageScripts`; WP1 registers the engine's, a realm per document (WP1's results).
- **Blazor Native consumed as packages** (`BlazorNative.Components` at `BlazorNativeVersion`, `NuGet.config` naming `../blazor-native/build/packages`; Tech-Debt C2 closed). Licences: Blazor Native's own (MIT, its fonts OFL-1.1); nothing else added.
- **Measured** (the development machine, headless at 1280×800): the first frame 414 ms after the process started; a local page with a sheet and an SVG image from the network to ready to show in 250–280 ms on its first load (most of it the first use of `HttpClient` and the parser, JIT included), a built-in page again in 1 ms.
- **On os.net** (master `b4ef4e4`): the app is packed as `BlazorNative.Browser.Apps` (`3-browser/BlazorNative.Browser.Apps.csproj`, the `Pack` target: published framework-dependent into `apps/browser/`), which os.net takes as it takes Blazor Native's samples (its `4-apps/ui/browser`: `browser.dll`, its static web assets, a tile; the engine's assemblies are the copies every UI app shares). The image `browser` (`common/images/browser.json`) boots into it under Venus: in QEMU it showed its home page, an `http:` page from the development machine with its sheet and image, the error page of a link to a malformed page, and Back (frames read through VNC, as `/screen` cannot read a Venus scanout). On the device (its golden image of 2026-12-11, at 200 %, the files put on its `/disk` and started from the shell in place of the desktop, which was started again after): a `file:` page with its sheet, the error page by a link, Back, and `http://example.com/` fetched through the device's DNS and `HttpClient` and refused by the parser as on the development machine. From the desktop's home screen it opens as a tab (a view, since an app with no view cannot start beside the desktop, os.net Tech-Debt S150): its toolbar works, and its content area says it cannot show pages there (Tech-Debt B2). Once in four boots the browser hung after its first render at boot (os.net Tech-Debt S181, cause unknown).
- **Found:** a real site (`https://example.com/`) is refused by the strict parser (`the value of 'lang' must be quoted`), as expected until WR1; the browser as an os.net desktop tab cannot show pages (§4.2, "content frames in a view"; Tech-Debt B2). A configuration key `Home` read the environment's `HOME` (Engineering-Notes).
- **Pages in a desktop tab (2026-12-12, Tech-Debt B2 closed).** With Blazor Native's Mirror-Plan N10, `NativeContentArea` as a view parses the page itself (the host styles and lays it out, so `PageDocument.View` is null there) and gives it to the view's mirror (`UiWindow.Mirror.FrameResolver`) with the page's `PageResources`; the same `Pick` serves the window's resolver, so a link followed in the page reaches the browser either way. In a window nothing changed. `ViewTests` runs the browser as a view of a host page in-process: the page shows in the content frame with its sheet and image, a link in it navigates, and Back returns. In os.net's `desktop` image in QEMU the Browser tile's tab showed about:home, an `http:` page from the development machine with its sheet and image, the next page by a link in it, and Back; on the device (reloaded with `desktop-device`, at 200 %) the same with a `file:` page on its `/disk`.
- **The HTML parser (2026-12-12; part of BR1).** With Blazor Native's Web-Pages-Plan WE2–WE4 (its package `BlazorNative.Html`, MIT, lib only), the content area parses every page with the spec HTML parser: nothing is refused any more, and the error page is left for what cannot be fetched or shown (a network failure, an HTTP error with no body, a media type the browser does not show).
  - **Incremental from the network** (Tech-Debt N4 closed): `IPageLoader.OpenAsync` returns an HTML response as soon as its head is in, its body still arriving (`PageResponse.Content`; any other body, and an unsuccessful one, whole as before), and `IContentArea.PrepareAsync(PageResponse)` hands it to `Native/PageParser.cs`, which appends each 16 KB piece to the engine's `HtmlDocumentParser` as the network gives it, off the UI thread, the encoding sniffed from the bytes (the response's charset, a BOM, the prescan, a `meta`). A page whose `meta` declares an encoding the parser could not change to on the fly is parsed again in it from the bytes kept, as a browser loads it again. The view is still made once the page is parsed (Tech-Debt N6). A page's own iframes are parsed by the same parser (through the port's blocking reads, Tech-Debt B4).
  - **Script points** (WR3): `IPageScripts.RunsScripts` (false by default, so `noscript` shows while no script runs) turns scripting on for the parser, which then stops at each script's end tag and awaits `IPageScripts.ScriptReachedAsync(PageScript)`, the document parsed up to the script and `PageScript.Write` its `document.write`, parsed at the insertion point there and then (the engine's `BeginScript` and `EndScript` around the script's run). `NoPageScripts` keeps both defaults; WP1 fills them. `DocumentLoaded` still lists the document's scripts. (WP1 replaced `ScriptReachedAsync` with `IPageScripts.Begin`, the parser's synchronous callback with it: WP1's results.)
  - **Real sites, headless at 1280×800** (the development machine): `https://example.com/`, `https://danluu.com/`, `http://info.cern.ch/`, `https://www.w3.org/`, `https://news.ycombinator.com/`, `https://lite.cnn.com/` and `https://en.wikipedia.org/wiki/HTML` all show (example.com and danluu.com were refused before); looked at in their frames: Hacker News, lite.cnn.com and danluu.com laid out as in Chromium at a glance, Wikipedia's article readable with its header, search box, tabs, notices and infobox (its sidebar and some icons placed unlike Chromium's), example.com without its `light-dark()` background, w3.org as at NET1 (its grid ignored, link targets printed after the links). Times from the address to shown: 210–360 ms, Hacker News 2.7 s on one run.
  - **Tests:** `ContentAreaTests.MalformedMarkupIsRecoveredAsBrowsersDo` (example.com's unquoted attribute and danluu.com's second root element, which the strict parser refused) replaces the refused page's test; `BrowserTests.AMalformedPageIsShownAsBrowsersShowIt` and `APageIsReadInTheEncodingItDeclares` (windows-1251 bytes with a `meta`, served without a charset, through the streamed path); `AppTests.EnterNavigatesAMalformedPageShowsAndBackReturns` and `TheErrorPageIsDrawn` (now for a ZIP file) follow.

Order:
- SP0–SP4 first, in parallel where they do not depend on each other.
- Then B0, then JS1–JS3 together with WP1–WP2 and NET1.
- BR0 beside JS1: the shell the engine is integrated into, so WP1 starts in a running browser.
- BR1 as soon as WP1 and NET1 allow.
- os.net's E49 and NET0 run in parallel in os.net, ahead of the first gates on the device.
- JS6 (typed IL) once JS1–JS3 give a correct baseline to measure against.

## 8. Open decisions

- How the runtime represents strings: .NET `string`, or a representation that slices without copying (SP4's `split`) and concatenates without copying (ropes).
- Regex details (SP4): follow the spec where V8 reports matches inside a surrogate pair in `u` mode, or V8; whether to support ES2025's inline modifiers and duplicate named groups, which Node 22 rejects.
- ~~The licence of the root certificates (§4.3)~~: Mozilla's store (MPL-2.0) is accepted as data. The Public Suffix List (MPL-2.0) is accepted on the same basis (the user, 2026-12-12; Tech-Debt N2).
- WPT before JS5 (Tech-Debt C3): the test-only RegExp stand-in stays. Low priority for the user (2026-12-12).
- How much type inference crosses function and script boundaries (JS6), against compile time.
- When security comes back: same-origin policy, CORS, mixed content, isolation of tabs (deferred by the user, 2026-12-12).
