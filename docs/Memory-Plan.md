# Memory plan: what the browser keeps, and how to keep less

A plan beside [Browser-Plan.md](../Browser-Plan.md), from a review of the browser's own memory on 2026-12-23 at `e33d9bf` (headless at 1280×800, Release, the desktop). It lives in `docs/`, for the plans that span layers: most of what it changes is the engine's, but its stages also touch `2-web/` and `3-browser/`. Blazor Native's style, layout, text and images are that project's to review; this plan names only what the browser keeps alive there. Strings stay .NET `string` (the user's decision; ropes rejected).

## 1. Where it stands

This section is the review of 2026-12-23, before any stage. Where the browser stands after ME1 to ME25 is §9, "The second round together".

### 1.1 How it was measured

- **The browser:** `browser.dll` built from `HEAD` in a worktree under `.tmp/`, run headless with a fresh `--Browser:Profile` per page (cold: code cache empty), and again on the same profile (warm). A throwaway file-based program (`.tmp/memrev/mem.cs`, not committed; Engineering-Notes, "What keeps a page left", for the technique) took `smaps_rollup` every 2 s and a heap dump (`DiagnosticsClient.WriteDump`, `WithHeap`) at set times, then read each dump with ClrMD: objects by type and generation, reachable and not; every reachable object charged to its first non-`System` ancestor on its shortest path from a root ("owner"); the AST by the state of the function holding it; shapes by kind and size; the CLR's native heaps by kind with their resident share from `/proc/PID/smaps`; and the bytes freed when references into a set of types, or along an edge between two type families, are not followed. `dotnet-gcdump`, `-counters` and `-trace` are not installed; these give the same and more.
- **GC experiments:** a startup hook (`DOTNET_STARTUP_HOOKS`, `.tmp/memrev/hook`) that runs `GC.Collect` at set times and logs `GC.GetGCMemoryInfo` and the working set.
- **Chromium 159:** `--headless=new` over the DevTools protocol (`.tmp/memrev/chr.mjs`): `Performance.getMetrics` (JS heap used) and the PSS of every Chromium process after the same wait.
- **Numbers are MiB.** "Live" is the GC heap reachable from roots; "PSS" and "RSS" the whole process. The machine was shared (load average 2–4 during the runs).

### 1.2 Per page

| Page (time) | Browser PSS / RSS | GC committed / live | Chromium PSS (JS heap) |
|---|---|---|---|
| example.com (12 s) | 109 / 153 | small | 437 (0.8) |
| jsfiddle.net cold (30 s) | 757 / 864 | 550 / 449 | 558 (23) |
| jsfiddle.net warm | 525 / 614 | 308 / 258 | |
| jsfiddle.net, tiers and code cache off (os.net's setting) | 710 / 759 | 448 / 376 | |
| youtube.com cold (30 s) | 1,290 / 1,381 | 982 / 768 | 624 (44) |
| youtube.com warm | 1,233 / 1,324 | 916 / 699 | |
| youtube.com, tiers and code cache off | 902 / 949 | 624 / 497 | |
| youtube.com watch page (35 s) | 1,270 / 1,361 | 916 / 753 | 747 (58) |
| github.com cold (25 s) | 910 / 1,000 | 706 / 413 | 649 (20) |
| Speedometer 3.1 running (45 s) | 2,248 / 2,337 | 1,726 / 1,290 | 1,064 (58) |
| Speedometer 3.1 running (110 s) | 5,292 / 5,395 | 4,847 / 3,467 | 644 (done) |

The browser starts far lighter than Chromium (109 MiB PSS on example.com against 437) and loses that lead on the first script-heavy page: jsfiddle adds about 650 MiB where Chromium adds about 120, YouTube 1,180 against about 190. Chromium's JS heaps are 20–60 MiB; the browser's JavaScript side alone (engine objects, the compiler's state, the AST) is 300–550 MiB of the live heaps above.

### 1.3 One session, several pages

jsfiddle → github → youtube → example.com → jsfiddle → example.com, 22 s apart, one process:

| After | RSS | GC committed | live | realms |
|---|---|---|---|---|
| jsfiddle | 849 | | | |
| github | 1,742 | 1,355 | 430 | 1 |
| youtube | 2,712 | 2,201 | 828 | 8 |
| example.com | 2,711 | 2,201 | 123 | 1 |
| jsfiddle, then example.com | 2,753 | 2,113 | 122 | 1 |

**Nothing leaks across these navigations:** the pages left are collectable (one realm, 122 MiB live on example.com). **But the memory is never given back:** an idle page allocates too little to start a gen2 collection, so the 2 GiB of garbage stays committed. In a second run of the same session the startup hook forced a collection on example.com: a blocking compacting one (`GCCollectionMode.Forced`) left the working set at 1,591 MiB, an aggressive one (`GCCollectionMode.Aggressive`, 134 ms) took it from 1,578 to 618 MiB, the heap 118 MiB committed. What then remains is about 300 MiB of the runtime's native code and type heaps (§1.4, the code cache's kept images) and the rest of the process.

Speedometer does leak: 101 realms are reachable at 110 s, through Blazor Native's host image store (Browser-Plan §4.2, "A nested frame's images forgotten by the host's store"), each path ending in an engine `Element` whose host slot holds its wrapper, or a `Document` whose `DocumentState` holds JS objects (§1.4, item 9).

### 1.4 What the bytes are

Owner-charged MiB of the live heap (approximate: an object shared by two owners counts for the one on its shortest root path):

| Category | jsfiddle cold | jsfiddle warm | jsfiddle off | YouTube cold | YouTube off | GitHub | Speedometer 110 s |
|---|---|---|---|---|---|---|---|
| Acornima AST | 119 | 56 | 119 | 138 | 99 | 85 | 140 |
| Compiler analysis (`FunctionInfo`, `Scope`, `Binding`, …) | 41 | 23 | 40 | 48 | 33 | 26 | 68 |
| Pre-parse records (`LazyFunction`, `LazyNames`) | 8 | 3 | 8 | 55 | 39 | 13 | ~0 |
| Skeleton texts | 11 | 5 | 11 | 18 | 14 | 8 | 42 |
| Code cache recording (`TeeILGenerator`) | 50 | 3 | 0 | 70 | 0 | 41 | 56 |
| Code cache images in memory (`MemoryCodeCache`) | 12 | 12 | 0 | 22 | 0 | 10 | 20 |
| Emit residue (Reflection.Emit builders) | 32 | 3 | 13 | 39 | 17 | 20 | 36 |
| Shapes | 35 | 35 | 35 | 66 | 50 | 16 | 270 |
| Inline caches (`PropertySite`) | 14 | 16 | 11 | 29 | 18 | 12 | 139 |
| Module sources kept by `ModuleScripts` | 9 | 9 | 9 | 0 | 0 | 11 | 75 |
| HTTP cache | 6 | 6 | 7 | 13 | 9 | 10 | 15 |

1. **The AST lives as long as its script** (`compiler/…/analysis/Scopes.cs`, `FunctionInfo.Node`; `api/CompilationUnit.cs`). Every `FunctionCode` not yet compiled keeps its `FunctionInfo` in `Pending`, and `FunctionInfo` links parent and children both ways, so one uncompiled function keeps the whole unit's analysis and every node of its parse. By the state of the function holding the nodes: jsfiddle warm 35 MiB in functions never called, 13 in functions compiled optimised, 5 in top levels, 2 in promotable tier-0 functions; with the tiers off, 68 never called, 39 compiled optimised (which nothing will emit again), 12 top level; YouTube cold 100 in promotable tier-0 functions, 16 compiled optimised, 23 never called; GitHub 42 never called, 28 tier-0, 12 optimised. Functions "never called" have a full AST because the pre-parse skips only plain `function`s (`parsing/PreParser.cs`): arrows, methods and class members inside a parsed region are parsed with it.
2. **What the pre-parse and the parse leave behind:** a `LazyFunction`'s `Names` and `Assigned` hash sets are made at its parent's analysis and kept (YouTube 30 MiB of `HashSet<string>`); `LazyNames` keeps each script's identifiers as a `List<string>` and a `List<bool>` (YouTube 17 MiB); `Skeleton.Text`, the source with lazy bodies cut, is read only by the parse (`CompilationUnit` parse calls, `ParseLazy`) but kept with the skeleton (jsfiddle 10, YouTube 18 MiB), beside the script's `Source`, which `Function.prototype.toString` and lazy parses need.
3. **Shapes grow with the square of an object's size** (`common/…Runtime/objects/Shape.cs`, `With`, `BuildIndex`): every shape of a transition chain copies its predecessor's key and flag arrays, and every shape past 8 properties builds its own `Dictionary<object, int>` index. YouTube: 97,000 shapes, 47,000 with an index; the indexes 42 MiB, the key arrays 13 MiB, of 66 MiB. jsfiddle: 24,600 indexed shapes, about 27 of 35 MiB.
4. **Inline caches:** each `PropertySite` (`operations/Sites.cs`) carries the read entry, the write entry, the add transition and the string-primitive entry, about 156 B, whatever the site does: 186,000 sites, 29 MiB on YouTube.
5. **The code cache's recording** (`cache/CodeRecorder.cs`, `TeeILGenerator.cs`, `CodeCaching.PersistIdle`): a script's `PersistedAssemblyBuilder` keeps every method's IL, locals and labels until the image is saved, which waits for the whole process to be quiet for `CodeCacheDelay` (3 s) or the unit for ten times that. A page that keeps compiling (ads, timers, Speedometer) keeps its recordings: 40–70 MiB at 25–35 s into each cold load, 56 MiB in Speedometer at 110 s.
6. **The code cache's memory beside the disk:** `MemoryCodeCache` keeps up to 64 MiB of image bytes the disk cache also holds (`api/CodeCache.cs`), and `CodeImage.Keep` (W46's second step) keeps the 64 images opened last loaded with their JIT-compiled code. After the four-page session the runtime's code and type heaps were 124 (`LoaderCodeHeap`) + 59 (high frequency) + 50 (low frequency) + 34 (`HostCodeHeap`) + 22 MiB resident with one small page alive, against 10 + 60 + 30 + 18 for a single YouTube load with the tiers and the cache off.
7. **Emit residue:** a tier-0 function's `FunctionInfo.Method` stays its `MethodBuilder` after its batch's type is made, keeping the builder's IL stream, fixups and labels, and the module builder's type table (YouTube about 10,800 method builders and generators); with the code cache recording, its `ILGeneratorImpl`s, `LocalBuilderImpl`s and blob builders add the item 5 bytes.
8. **The web layer keeps what a page has used up:** `ModuleScripts._fetches` (`2-web/scripting/…/scripts/ModuleScripts.cs`) keeps every module's source as a finished `Task<string>` for the page's life (jsfiddle 9, GitHub 11 MiB, Speedometer's leaked realms 75); `PageScripting` keeps its `HtmlDocumentParser` and the tokenizer's buffers after the parse (YouTube watch 9 MiB, Speedometer 45 s 50 MiB).
9. **A page left is cut off only through its connected tree:** `DomRealm.Detach` (`2-web/common/…Web.Dom/host/DomRealm.cs`) clears the host slots of the document's connected nodes, not of shadow trees, template contents or removed subtrees, and a `Document`'s `DocumentState` (a `ConditionalWeakTable` value) holds JS objects. Anything in the engine that keeps such a node (the image store's SVG scenes in Speedometer) keeps the realm. Not following the edges from Blazor Native's DOM types into the bindings' frees 1.18 GiB of Speedometer's 3.4 GiB at 110 s; 41 of the 101 realms stay reachable by other paths, not traced yet (traced at ME6, §9: the bindings' tables keyed by engine nodes, which that analysis followed).
10. **Smaller, bounded or by design:** the HTTP cache (64 MiB cap, N3); the RegExp program cache (8,192 programs, about 3 MiB after the session); about 1 MiB per realm for the built-ins and interfaces (4,000 native functions; Tech-Debt W9's lazy interfaces would cut it, which matters for framed pages); per closure environments (`ScriptFunction.Env`, YouTube watch 13 MiB) and other JS objects, whose sizing the Speedometer allocation work owns (§4); numbers are never boxed (`JsValue` is 16 bytes) and dictionary-mode objects are rare (300–440 per page). Tier 0 and its promotions duplicate code: YouTube's native code heaps hold about 154 MiB with the tiers, 118 without; a batch's promoted methods (about a quarter) cannot be freed alone from their collectible assembly.
11. **Blazor Native, noted for its reviewer:** its style engine keeps every CSS diagnostic it reported (YouTube 6–8 MiB of strings, mostly repeated `-webkit-` warnings), and the host image store keeps frames' SVG scenes (item 9).

### 1.5 os.net

os.net runs with the tiers off (`RuntimeTiersDynamicMethods`, Tech-Debt J38) and no code cache (J26). There every emitted type costs 16–17 KB of the kernel's heap against CoreCLR's 7.5 (os.net Tech-Debt E56, Browser-Platform-Plan §9: jsfiddle 612 and 565 MB live without the tiers, 680 and 660 with). The desktop's tiers-off rows above are its closest model: the AST is the largest single item there (jsfiddle 119 MiB, of which 51 belong to functions that will never be emitted again), and items 3, 4, 8 and 9 are the same. The GC after navigation (ME1) matters most there, where memory is the device's.

## 2. Goal and success criteria

1. **What a navigation leaves is given back:** after leaving a heavy page, the process returns within seconds to the base plus the caches' budgets (§4), not to its peak; measured by the session of §1.3 (target: under 700 MiB RSS on example.com after it, from 2.7 GiB).
2. **A page left is unreachable even when something in the engine keeps one of its nodes:** a realm's heap is not held through a host slot or a document's state after `PageScripting.Dispose`.
3. **The JavaScript side of a loaded page shrinks by half:** jsfiddle's, YouTube's and GitHub's live heaps at 30 s cold drop by at least 40 % (jsfiddle 449 → under 270, YouTube 768 → under 460), and with the tiers and the cache off (os.net's setting) by at least 35 %.
4. **No loss elsewhere:** conformance at its baselines (test262 eager, lazy, promote-at-1, code cache before and after; the WPT subsets); load times and Speedometer's score within noise of before, measured alternated in one session.

## 3. Options considered

### 3.1 The AST and the compiler's state

- **A. Keep everything (today).** Simplest; promotion, OSR, eval and the cache's fallback find the tree they need. Costs 56–140 MiB a page.
- **B. Drop a function's own nodes once nothing will emit it again (recommended first).** After a function is emitted optimised, or at tier 0 with no promoter and no OSR, its `FunctionInfo` lets go of its node, and the unit of a top level that ran lets go of the top level's. Children keep their own subtrees (Acornima nodes have no parent links). Cheap and safe; frees 13–40 MiB on the desktop and 51–81 on os.net's setting.
- **C. Parse less: the pre-parse also skips arrows, methods, accessors and class members (recommended).** V8's pre-parser skips every function kind. Never-called functions then cost a `LazyFunction`, not a tree, and the load parses less too. Frees what B cannot: 35–68 MiB on jsfiddle, 42 on GitHub. Harder: an arrow is known only at `=>` (its parameters already passed, which is fine: only the body is skipped), a method's head has to be told from other `name(` forms, and class bodies have private names and `super`, which the lazy parse already handles for functions.
- **D. Re-parse at promotion.** A promotable tier-0 function drops its nodes after emission too, and its promotion parses its range again and re-analyses it as `ParseLazy` does for skipped functions, mapping the new parse's nested functions to the existing children by position. Frees YouTube's 71–100 MiB with the tiers on; costs a parse per promotion, on the promotion thread already. Only after B and C, measured against J47's fallback promotions.
- **E. Demote analysed, uncalled children to lazy functions after their parent's emission** (drop the node and the child's own scopes; a first call re-parses). An alternative to C that needs no pre-parse change but pays the parse at load; kept as the fallback if C's arrow and method detection proves too costly.

### 3.2 Shapes and inline caches

- **Shared descriptor arrays (recommended):** a transition chain shares one append-only key and flag array (a shape is its prefix of length `Count`) and one index, as V8 shares descriptor arrays; a branch copies once at the fork. The index is built lazily on the first lookup past the linear-scan threshold. Frees most of the 27–55 MiB of item 3, and changes nothing for the inline caches, which compare shapes by reference.
- **Index only, lazily:** smaller change, frees the index (about two thirds) but not the key arrays.
- **Sites by kind:** a read site, a write site and a rarer side object for adds and string reads, or the read site's polymorphic and string parts moved out of line; about 40 % of the sites' bytes. Has to keep the inlined fast path's fields where the emitted code reads them (Engineering-Notes, "What costs in emitted code").

### 3.3 The code cache

- **Persist a recording when its unit is quiet, not the process (recommended):** the unit's own `LastActivity` against `CodeCacheDelay`, so one busy script does not hold every recording. A recording's bytes are otherwise intrinsic to `PersistedAssemblyBuilder`, which serializes only at `Save` and cannot save twice (J25); cutting them further means recording later from the emitted IL, which is Tech-Debt J40.
- **No in-memory copy beside a disk cache (recommended):** with `DiskCodeCache` behind it, the operating system's page cache already keeps recent files; `MemoryCodeCache` keeps bytes only when there is no disk (a folder that cannot be made, tests).
- **Kept images by their native cost:** `CodeImage.Keep`'s budget counted in what a loaded image costs the runtime (its JIT-compiled code and types, several times its file), and released after a time without use or when the process is idle with a small page. This trades with W46's second step, which kept images for Speedometer's next iterations; the budget is that agent's to set with it (§4).

### 3.4 Giving memory back

- **An aggressive collection once a page left is gone (recommended):** when a navigation's old realms are no longer alive (or a few seconds after it, the new page shown), one `GCCollectionMode.Aggressive` collection, which compacts and decommits. Measured 1,578 → 618 MiB in 134 ms on an idle page. A policy, not a leak fix; it must not run during a load or an animation.
- **GC settings** (`GCConserveMemory`, a hard limit): process-wide, untested here; a candidate for os.net, where the device's memory is fixed. Open decision.
- **Nothing:** the runtime collects when allocation demands it, so the memory is reusable inside the process but not by anything else.

### 3.5 A page's leftovers in the web layer

Release at the point of last use: the module source map's entries once the module record exists (keeping failures for the module map's error semantics), the HTML parser at the parse's end, the skeleton's text after its parse, the pre-parse's name sets once the parent's analysis has read them. Each is a local change. For item 9, `Detach` clears every host slot the realm ever filled, which needs the bindings to know their wrapped nodes (a list the realm keeps as `Host.Make` wraps, cleared at dispose), and drops the document's state; a wrapper left alive then keeps no realm.

## 4. Key design decisions and constraints

- **Measured, not guessed:** every stage records its before and after on the pages of §1.2 with the same tool, in one session, alternated (the machine is shared).
- **No interpreter, no new tier:** an AST dropped and parsed again is still compiled to IL (CLAUDE.md, Direction). Re-parsing must reproduce the original analysis exactly (binding slots, captures), since emitted code and closures already depend on it.
- **Strings stay .NET strings;** sources stay complete (`Function.prototype.toString`, lazy parses, error stacks), but the engine's own copy may be narrower than a string (ME17, Speedometer-Plan §4).
- **The trusted path pays nothing:** no extra checks on property access or calls; shape sharing keeps reference identity of shapes for the caches.
- **Coordination with the Speedometer allocation work** (uncommitted in `emit/`, `cache/`, `functions/`, `operations/`, `realm/` at the time of this review: closures at learnt shapes, four-to-six-argument calls, arguments objects, JSON strings, image methods compiled ahead, the fallback's analysis begun ahead): that work owns allocation churn and the JS objects' sizes (environments, closures, argument arrays), and `CodeImage.Keep` and `CachedScript.AnalyzeAhead`. This plan owns what stays: the AST and analysis, shapes, sites, recordings, the web layer's leftovers and the GC policy. Where they meet (ME5 against the fallback's analysis, ME8 against `CodeImage.Keep`) the later change is measured against the earlier one, and the fallback's whole-script analysis (J47) is expected to hold an AST of its own on warm loads (jsfiddle warm: 13 MiB of nodes in functions taken from the image).
- **os.net:** every stage runs there before its item closes (CLAUDE.md, "Verified on target"); the tiers-off rows are the desktop's stand-in until then.

## 5. Risks and failure modes

- **A dropped node still needed:** OSR loops (`FunctionInfo.OsrLoops`), direct eval sites (`EvalSites` keys are nodes), class field initializers, error-stack positions, the code cache's fallback. B must skip functions with a dynamic scope or OSR and be proven by test262's promote-at-1 and code-cache passes, which exercise every re-emission path.
- **Re-parse divergence (C, D, E):** a skipped body whose early errors change (J1's semantics stay), a method whose `super` or private names resolve differently alone, Annex B block functions. The lazy test262 pass is the guard.
- **Shape sharing bugs** show as wrong properties, not crashes: the append-only array must never be written below a shape's `Count`, and prototype shapes (copied, not shared) keep their own.
- **Aggressive GC at the wrong time** stalls a frame: it runs only when no load or animation is in progress, and its time is logged.
- **Clearing host slots** of nodes a live page still uses: only at the realm's dispose, never during the page's life.
- **Savings overlap:** the stages' numbers are not additive (B and D both free tier-0 trees; C shrinks what B and E would free); each stage is measured on the tree as it is.

## 6. Test intentions

- **A memory check per stage:** the page set of §1.2 and the session of §1.3 headless, the live heap and RSS recorded before and after (a host tool replacing `.tmp/memrev`, ME0); a unit test where a mechanism allows one (a shape chain's bytes, a dropped node, a released recording).
- **Retention tests:** a realm whose page held a shadow tree, a removed subtree and a template is collected after dispose although a test keeps one of those nodes (`NoRealmOutlivesItsPageAcrossNavigations` extended); a module's source is not reachable once its record exists.
- **Conformance:** `-t:Test262` eager, lazy, promote-at-1, code cache before and after (each lazy too), `-t:Wpt`, `-t:Sites`; `-t:Bench` against Node for ME4 to ME7.
- **Performance unchanged:** jsfiddle, YouTube and GitHub load times and Speedometer's score, alternated in one session.
- **os.net:** jsfiddle and YouTube on the device with the image's settings, live heap after a full collection against Browser-Platform-Plan §9's figures.

## 7. Stages

| Stage | What | Where | Estimated saving (measured basis) | Gate |
|---|---|---|---|---|
| ME0 | The measurement as a tool: the dump analyser and the RSS sampler as a host program, the page set and session as one command, Chromium's reference beside it | `common/tests/` (host code) | — | It reproduces §1.2's live heaps within 5 % |
| ME1 | Memory given back after a navigation: one aggressive collection when the old page's realms are gone and the new page is idle (Tech-Debt B10) | `3-browser/app/` | Session RSS on example.com 2.7 GiB → ~0.6 GiB (measured with a startup hook) | §2 criterion 1; no frame stall in a load |
| ME2 | A page's leftovers released: module sources after their record, the HTML parser after the parse, skeleton texts after their parse, the pre-parse's name sets after their parent's analysis, `LazyNames` compacted (Tech-Debt W54, J48 part) | `2-web/scripting/`, `1-javascript/compiler/parsing`, `api/` | jsfiddle ~25, YouTube ~60, GitHub ~30 MiB | Retention test; test262 lazy |
| ME3 | Nodes of functions nothing will emit again dropped (§3.1 B), the empty per-function dictionaries made on demand (Tech-Debt J48) | `1-javascript/compiler/api/`, `analysis/` | Desktop 13–40, tiers off 51–81 MiB | test262 all passes; Sites |
| ME4 | Shapes share key, flag and index storage along transition chains (§3.2; Tech-Debt J49) | `1-javascript/common/…Runtime/objects/` | jsfiddle ~25, YouTube ~50 MiB | test262; Bench within noise |
| ME5 | The code cache's memory: recordings persisted per unit, no in-memory copy beside the disk, kept images by native cost (§3.3; Tech-Debt J50, J51), with the Speedometer work's owner | `1-javascript/compiler/cache/`, `api/CodeCache.cs` | Recordings 40–70 MiB sooner; 10–45 MiB of image bytes; up to ~250 MiB native after a session | Code cache gates; Speedometer's later iterations within noise |
| ME6 | A page left is cut off: every host slot the realm filled and the document's state cleared at dispose (Tech-Debt W53) | `2-web/common/…Web.Dom/host/` | Speedometer at 110 s ≥1.2 GiB while Blazor Native's store leaks | Retention test; Speedometer's realms alive at 110 s |
| ME7 | Never-called functions get no tree: the pre-parse skips arrows, methods, accessors and class members (§3.1 C; E as fallback; Tech-Debt J48) | `1-javascript/compiler/parsing/`, `api/` | jsfiddle 35–68, GitHub ~42, Speedometer 21–45 MiB | test262 lazy; load times |
| ME8 | Per-site and per-function overhead: sites by kind, one compiler delegate per unit, emit builders released once a batch's type is made | `1-javascript/common/…Runtime/operations/`, `compiler/emit/`, `api/` | YouTube ~20–30 MiB | Bench within noise |
| ME9 | Tier-0 trees parsed again at promotion (§3.1 D), only if ME3 and ME7 leave the tier-0 share large; tried in part and not kept (§9, ME14) | `1-javascript/compiler/api/` | YouTube up to 70–100 MiB with the tiers on | test262 promote-at-1; Speedometer |
| ME10 | The emit graph let go once a function's delegates are made, and a recording saved when its own script is quiet (§9; Tech-Debt J50) | `1-javascript/compiler/api/`, `cache/` | jsfiddle 75, YouTube 113, GitHub 57 MiB (by cut) | test262 all passes, code cache too |
| ME11 | Queued promotions hold no realm (§9) | `1-javascript/compiler/api/`, `cache/` | Speedometer 365–415 MiB at 45 s (by cut) | Retention test; test262; Speedometer |
| ME12 | The browser's threads and timers end with it (§9) | `1-javascript/compiler/api/`, `2-web/common/`, `3-browser/app/` | An exited browser on os.net, about 440 MiB | No thread of the engine's at exit |
| ME13 | glibc's freed memory given back once pages are idle (§9) | `3-browser/app/` | 25–60 MiB a page, 121–138 after a session | The trim's time |
| ME14 | No tree for code that runs once, ME9's first step (§9) | `1-javascript/compiler/analysis/`, `api/` | YouTube 68, jsfiddle 21 MiB | test262 all passes; Speedometer |
| ME15 | The collector runs more often on the desktop, under a cap on what lives, and only once where no collection is concurrent (§8, §9; Tech-Debt B11) | `3-browser/app/` | 65 MiB after a heavy page's load, 60–70 at a light page after a session | The pauses |
| ME16 | The caches' budgets (ME5's rest, §8, §9; Tech-Debt J51) | `1-javascript/compiler/api/`, `2-web/network/`, `3-browser/app/` | 10–22 MiB a page, 35–39 after a session | Code cache gates; YouTube cold and warm |
| ME17 | A script's source kept a byte a character (§4, §9) | `1-javascript/common/…Runtime/functions/`, `compiler/` | YouTube 14.5, jsfiddle and GitHub 5–6 MiB | test262 all passes, code cache too; Speedometer |
| ME18 | Server GC on the desktop, for speed (§8, §9) | `3-browser/app/` | None: it costs 3–23 % at a page's end | Speedometer against RSS |
| ME19 | Blazor Native's retired textures of SVG and canvas images released (§10; its own plan's stage) | Blazor Native's `UiRenderer` | Speedometer's end 141 MiB managed, about 185 MiB of video memory | Its Test and UiReferenceCheck; Speedometer's end RSS |
| ME20 | `LeftPageCollector` again after the code cache has saved its recordings, its cap set for server GC's pauses, more collections after a heavy page left (§8, §9) | `3-browser/app/` | YouTube up to 400, jsfiddle 170, GitHub 140 MiB settled; about 700 on a light page after YouTube | Pauses within ME15's; Speedometer within noise |
| ME21 | A quiet page allocates little: no LINQ on the event loop's per-turn path and in `getOwnPropertyNames`, Blazor Native's grid layout without per-pass lists (§10) | `2-web/scripting/`, `1-javascript/…Runtime/builtins/`; Blazor Native's `GridLayout` | 200–280 MiB of regrowth on YouTube and jsfiddle | Allocation rate of an idle page; Test, test262 |
| ME22 | A never-called function's records slimmed: stub nodes, empty lists and `keyCounts` made on demand (§10) | `1-javascript/compiler/analysis/`, `api/` | YouTube about 20, jsfiddle 10, GitHub 4 MiB | test262 all passes; Sites |
| ME23 | A `DynamicMethod`'s emit state let go once its delegate is made (§10; ME8's rest) | `1-javascript/compiler/emit/`, `api/` | YouTube 8–10, jsfiddle 5–6, GitHub 4 MiB | test262; Bench within noise |
| ME24 | Closures carry less: `prototype` made on first use, constructor-only fields moved out of every function object (§10) | `1-javascript/common/…Runtime/functions/` | YouTube 10–14 MiB | test262 all passes; Bench, Speedometer within noise |
| ME25 | The reflection caches and `ErrorStacks` tables bounded and released with a page (§10) | `1-javascript/`, `2-web/` | YouTube 6–7, jsfiddle 5, GitHub 3 MiB | Retention test |
| ME26 | A page left open and idle collected again each time it has allocated about 150 MiB (§8, §9) | `3-browser/app/`, the last input in `2-web/` | YouTube 200–250 MiB of regrowth | Pauses within ME20's, none in a page in use; Speedometer and load times within noise |
| ME27 | Kept code images released after a quiet while (§8, §9; closes Tech-Debt J51) | `1-javascript/compiler/cache/`, `3-browser/app/` | About 80 MiB after a session | Code cache gates; Speedometer within noise; a page loaded again after it |

ME1 and ME6 first (they bound what any page can hold), then ME2 to ME5 in any order, then ME7, ME8 and ME9. Together ME2 to ME8 cover criterion 3's 40 % on jsfiddle and YouTube by the estimates; the results decide whether ME9 is needed.

ME19 to ME25 come from the second profile (§10): ME19 and ME20 first, as they hold the most and are small; then ME21; then ME22 to ME25 in any order.

## 8. Decisions

- **The GC policy is the browser app's** (the user, 2026-12-24): when the browser collects, trims and what its process's GC is configured to be are decided in `3-browser/app` (`LeftPageCollector`, `NativeHeap`, the project file) and nowhere else: not in the engine or the web layer, nor in Blazor Native's host or its Sdk (its Memory-Plan ME2 is closed so). os.net has one GC configuration of its own, the system's, which no app's settings reach (its OS-Plan D100); the app reads what the GC does through .NET's API and adapts.
- **The caches' budgets** (ME5; the user, 2026-12-24), each its own:
  - **No code image in memory that the disk holds.** Without a profile folder images stay in memory, 64 MiB at most, as before.
  - **64 kept images** (`CodeImage.Keep`) stay: Speedometer's later iterations need them, and the review found little to gain with 8. Since ME27 only for as long as they are used (below).
  - **The HTTP cache holds 32 MiB,** half of before, a body at most 8: one YouTube load stores 13, the review's session of five sites 27–30, so a session still fits.
  - **A page's own copies of its images hold 16 MiB** (`PageImages`), least recently asked for out first; they had no limit. The reference pages' are far below it, so it bounds a page scrolled for long. An image asked for again after that comes from the HTTP cache or the network.
- Taken: **C, not E** (ME7, by measurement, §9): the pre-parse tells arrows and methods apart for a scan 10–20 % longer on YouTube's app script, which has none, and builds no tree for an arrow or method never called; to keep their early errors at load the skeleton of before is parsed too, beside it. **The second parse stays** (the user, 2026-12-24): ES2025 wants early errors at load. Dropping it would have halved Monaco's load parse, at the price of early errors in arrows and methods reported at their first call, as plain functions' are (Tech-Debt J1), and 1,544 scenarios of test262's lazy pass.
- **How often the browser collects** (the user, 2026-12-24): on the desktop also for less than half the heap, and after a tab's first load, both only while at most 300 MiB live, as the aggressive collection pauses about 1 ms for each (603 ms on YouTube without a cap). Above the cap ME1's rule stays: after a page left, when as much is free as lives. Where the GC has no concurrent collection, each page left is worth one full collection and nothing more. Which GC it is, is asked of .NET (os.net's OS-Plan D100), not of the system's name. Since ME20 the cap is 700 MiB with the server GC, for the same pause of about 0.3 s, and stays 300 with the workstation GC; a second round follows once the code cache has saved a load's images.
- **Server GC on the desktop** (the user left it to the measurement, 2026-12-24): on, as Speedometer gains about 15 % for a moderate cost in memory (ME18). Blazor Native's Sdk goes on turning it off for other apps, and os.net keeps its own configuration.
- **A page left open is collected again** (the user, 2026-12-27; ME26): what an idle page allocates stayed until something else collected it, up to the server GC's gen0 budget (200–250 MiB on YouTube). Another round, by the rules of one after a load, now follows once the process has allocated 150 MiB since the last, 30 s after it at the soonest, and never while a page loads, animates, works or is being used. Media that plays counts as use, as a pause then is worse than the memory; nothing plays any yet, and what does must hold the collections back (Tech-Debt W28).
- **Kept code images go after a minute without use** (ME27; that they go, the user, 2026-12-27; the minute, the stage): the budget of 64 stays, but an image no page has used for a minute is let go, each by its own last use. A page's images count as used while it is open, so the minute starts once it is left and collected. A minute is some twelve of Speedometer's iterations, and covers a page left and soon returned to; past it a load reads the image from the disk and compiles again what it calls. When they go is the browser app's decision, like the rest of the GC policy (`KeptCodeImages`), and frees memory without a pause.
- **This plan moved to `docs/`** (the user, 2026-12-24), the folder for plans that span layers, as the root holds its 15 files; a doc about one layer still sits beside it.

## 9. Results

The review's measurements are §1. Each stage's before and after go here.

### ME6: a page left cut off (2026-12-23)

`DomRealm.Detach` (`2-web/common/…Web.Dom/host/DomRealm.cs`, called by `PageScripting.Dispose`) now reaches every tree that holds the page's document or a node the realm made a wrapper for: the realm keeps a weak handle to each node it wraps (`WrappedNodes`, `WeakGCHandle<Node>`, the dead pruned as the list grows), and at dispose walks the tree of each one's root (removed subtrees, other documents' nodes) with its shadow trees and template contents, once. Every node there, unless its document is another live page's (a node adopted into it keeps its wrapper and state, and so the realm that made them, as long as that page holds it), lets go of its wrapper, whichever realm made it, and of the bindings' per-node state that can reach a realm: a custom element's definition, attribute nodes, an image's decode promises, a canvas's context, a form's planned submission, a shadow root's adopted sheets, mutation observer registrations (transient ones sit on nodes script never touched) and a document's selection. The realm's `DocumentState`s let go of `history.state`, the only script value they hold, and stay (a document kept still has its URL): the first try cleared their table, and `ConditionalWeakTable.Clear` swaps in a new container whose predecessor's dependent handles keep their values until it is finalized, which still showed 18 realms reachable in Speedometer's dump; removing them key by key (the second try) lost a kept document's URL, which made two history subtests on removed frames pass for the wrong reason. A removed frame's keepalive fetch (`fetch/api/abort/keepalive.html`) no longer times out with the final version: its harness is OK and its subtest a FAIL, recorded in the fetch baseline. `ScriptOrderTests.ARealmIsCollectedThoughTheEngineKeepsNodesOfItsPageLeft` keeps, as the image store did, a shadow tree's, a template's, a removed subtree's and a custom element's nodes, a canvas and the document of a page after its dispose; it fails without the fix, and without any one of its three parts (the wrapped nodes' trees, the per-node state, the documents' state). A first version let go only of the realm's own wrappers and of every node's state but those of a live page's document; WPT's `dom/events/event-listener-not-fully-active-adopted-node.html` dropped two subtests with it: a node made in a frame's realm and adopted into the page lost its listeners when the frame went, and a node of the page adopted into the frame kept the page's listeners, which must not run once its node document is not fully active (the old `Detach` dropped every wrapper in the frame's tree, which gave that).

Measured headless, before and after in one session, on Blazor Native's packages from before its image store fix (other agents' runs beside, load average 2–14), with the review's dump analysis plus a count of the realms left when the walk does not enter Blazor Native's `ImageStore`:

| | before | after |
|---|---|---|
| Speedometer 3.1 at 110 s: RSS | 5,457 | 3,381 |
| live heap | 3,472 | 1,376 |
| realms reachable | 101 | 1 (the page shown) |
| not entering the image store: live, realms | 285, 3 | 252, 1 |
| §1.3's session at its six points: realms | 9, 1, 8, 1, 8, 1 | 9, 1, 8, 1, 8, 1 |
| live | 443, 421, 746, 118, 369, 118 | 447, 422, 782, 118, 372, 118 |

The session leaked no realm before either (its 8 and 9 are YouTube's and jsfiddle's frames while shown). In Speedometer what was still live beyond the page shown was the image store's own (1.1 GiB of the 1.4: the frames' documents and SVG scenes it kept), no longer the realms. Blazor Native fixed the store meanwhile (its `8ceab5f`, Browser-Plan §4.2); with its packages, again at 110 s: before 3 realms (2 through the store), live 281 MiB, RSS 1,138; after 1 realm, live 252 MiB, RSS 1,015. The review's "41 realms held by other paths" (§1.4, item 9) were the bindings' tables keyed by engine nodes: its analysis left out the edges from the engine's DOM into the bindings but followed the tables' dependent handles.

On os.net (2026-12-23, the device, os.net's Browser-Platform-Plan §9, "The browser at its ME1 on the device"): a 300 s session through six sites with `--Browser:MeasureTabs=true` had 2 realms alive after every light page and 7–8 while jsfiddle's frames were shown, the same before ME6 (os.net's J38 measurement): os.net's stale stack words keep one page more (its Tech-Debt C31), not the engine.

Cost: one weak handle per wrapper. A loop that makes, appends and removes 200,000 elements with a text child (400,000 wrappers, a throwaway program over `PageScripting`) took 82–92 ms a round after against 59–93 before, about 45 ns a wrapper; that page's dispose 10 ms against 1.2. Speedometer's score, alternated: 9.37 and 8.39 before, 9.55 and 7.67 after (the last at a load average of 13, the others 4–5): within the machine's noise.

### ME1: memory given back after a navigation (2026-12-23)

`LeftPageCollector` (`3-browser/app/…/Native/LeftPageCollector.cs`) is told by the content area when a tab's page is unloaded (`NativeContentArea.Unload`: a navigation, a closed tab; a frame's document leaving starts nothing, or Speedometer would collect after every suite). It then waits until every page is idle: no tab loading (`Tabs.Loading`), every shown page past its `load` and asking for no animation frame (`PageScripts.AnyBusy`, over `EventLoop.Animating`; a page still busy 30 s after the navigation no longer holds it back), and no press or key in a page (`PageScripting.LastActivation`) for 2 s, which must also have passed since the page was left. Then it runs, each as work posted to the UI thread and each only while the pages are still idle, two background full collections 1 s apart and one aggressive collection (`GCCollectionMode.Aggressive`: blocking, compacting, decommitting), and logs the last (`browser: memory given back after a navigation, …`). `--Browser:CollectLeftPages=false` turns it off. No GC setting changed (§8).

Two findings shaped it. The first full collection after a page is left frees none of it: jsfiddle left for example.com kept 433 MiB of heap through a first collection whether blocking, forced or aggressive, and the next one took it to 40 MiB, so the page's objects are still reachable from objects waiting for their finalizers when the first runs (the review's measurement, §1.3, had run long after the navigation). Both background collections cost no pause. And the aggressive collection's pause is about 1 ms per MiB still live (57 ms for 40 MiB, 289 ms for GitHub's 482, 717 ms for YouTube's 738 in a first version), whatever it gives back: it now runs only when the background collections left at least as much of the committed heap free as live, and otherwise the browser logs that it kept the memory, which the page shown reuses as it allocates (YouTube after GitHub, jsfiddle after example.com).

The §1.3 session headless (RSS in MiB at each point, the collections on and off in one build and session, Blazor Native's packages with its image store fix):

| After | off | on | the collection |
|---|---|---|---|
| jsfiddle | 831 | 827 | |
| GitHub | 1,769 | 772 | 289 ms, working set 1,645 → 785 |
| YouTube | 2,616 | 1,665 | kept: 749 MiB live of 1,255 committed |
| example.com | 2,623 | 494 | 67 ms, 1,669 → 507 |
| jsfiddle | 2,691 | 896 | kept: 373 of 428 |
| example.com | 2,691 | 581 | 31 ms, 899 → 582 |

§2's first criterion is met: example.com after the session at 581 MiB RSS (494 after YouTube), against 2.7 GiB. Each collection logged no realm of a page left alive; the dump at the end found one realm and 109 MiB live (118 MiB with the collections off: the same page, before its garbage was collected). An earlier version with one background collection before the aggressive one and no free-against-live rule gave 513 and 575 MiB at the two example.com points, with the 717 ms pause on YouTube. Speedometer makes no top-level navigation, so it runs none there. On os.net the GC heap is never decommitted (Tech-Debt B11): there the collections compact and free the shared heap for the other apps but give the device nothing back.

### ME3: nodes of functions emitted for good dropped (2026-12-23)

`CompilationUnit.DropNodesIfFinal` runs for each function a batch made once its delegates exist (`Flush`): a function compiled optimised, or at tier 0 with no promoter and no loop entries (a script's or module's top level, a method past the JIT's MinOpts size), lets go of its node, of its scopes' nodes (a block scope's node is its whole block, which its children's definition scopes reached), of the writes and references its bindings recorded for the numeric inference, of its hoisted declarations, and of the node of each class it holds (a class's `ClassInfo.Node`, kept by its constructor, held every method's nodes: 19 MiB of jsfiddle's with the tiers off before that was found). Its scopes and bindings stay, as its children's code and later lazy analyses resolve names through them. Kept are units with a direct eval or `with` (eval code is analysed against its callers' nodes), a promoted function whose tier-0 frames may still ask for loop entries (`FunctionCode.OnHotLoop`), and a small callee the inliner may read whole (one `return`); a chunk's call position, read when its caller is emitted again, is taken from its code's source start, not its node, and `HasLoops` keeps its answer. The empty `EvalSites` dictionary each function had is made at its first direct eval (Tech-Debt J48's part). `CompileOptions.DropNodes` (`BNB_JS_DROP_NODES=0` off) keeps every node, for measuring; `CompilerStatistics.NodesDropped` counts the functions.

Measured headless with the review's dump analysis (§1.1), cold, at 30 s (GitHub 25 s), MiB, `HEAD` before against the change, one session at a load average of 2–14 (other agents' builds and runs beside):

| Page | live before | after | AST before | after |
|---|---|---|---|---|
| jsfiddle | 443 | 436 | 119 | 116 |
| YouTube | 705 | 691 | 138 | 128 |
| GitHub | 403 | 382 | 85 | 76 |
| jsfiddle, tiers and code cache off | 369 | 311 | 119 | 68 |
| YouTube, tiers and code cache off | 564 | 464 | 120 | 27 |

With the tiers on most functions are promotable tier-0 ones, which keep their trees for their promotion (YouTube 100 MiB, ME9's), so the saving is the top levels' and the optimised functions'; with the tiers off, os.net's setting, every function called is compiled optimised and drops its nodes, and what is left is the never-called functions' (jsfiddle 66 of the 68 MiB: ME7's).

Time, alternated with the commit before in one session (load average 4–10): YouTube's cold shown time 5,271, 6,463 and 5,094 ms before, 6,576, 6,086 and 4,809 after (its experiments change the page from run to run); jsfiddle's 1,785, 1,723 and 3,131 ms before, 1,693, 1,896 and 1,693 after; Speedometer 3.1's score 9.68 and 9.91 before, 9.57 and 10.3 after, gen1 collections 516 and 519 against 510 and 513: all within the runs' spread. The engine benchmarks (nbody, crypto, richards, splay, hash-map, cdjs) within theirs over five alternated rounds.

### ME4: shapes share their keys, flags and index along a chain (2026-12-23)

A shape's keys and flags live in a `ShapeStorage` (`common/…Runtime/objects/Shape.cs`) shared by its transition chain, as V8 shares descriptor arrays: a shape is the prefix of its `Count` slots, so `With` at the chain's tip appends in place (the arrays grow by half), and at a fork copies its prefix into storage of its own. A slot below the storage's count is never written again, which is the invariant every shape's view rests on. The index past 8 properties is one per storage, made at a lookup and replaced, never changed, whenever a lookup's shape is more than 8 slots past it, the rest scanned; a lookup finding a slot past its own shape's count answers -1. Appends are locked (null-prototype roots are every realm's, and background emission reads shapes) and publish a slot's key and flags before the count, so a reader on another thread sees a consistent prefix. A prototype's own shape shares its storage the same way (`AsPrototype`, `WithProto`, `WithoutLast` give the same storage with another count); only `WithFlags` on a prototype copies. Tests: `ShapeTests` (every shape of a chain forked twice sees exactly its keys; objects, a prototype and a fork of one chain through script; a 64-property chain allocates under 16 KB where it took about 120 KB).

| Page (live MiB, shapes' owned MiB) | before | after |
|---|---|---|
| jsfiddle | 443, 35 | 419, 9 |
| YouTube | 705, 66 | 651, 15 |
| GitHub | 403, 16 | 379, 4 |
| jsfiddle, tiers and code cache off | 369, 35 | 344, 9 |
| YouTube, tiers and code cache off | 564, 63 | 519, 14 |

Measured as ME3 was (§9, ME3), each against the commit before ME3 in the same session. The shapes' bytes are what the analysis charges to `Shape` and `ShapeStorage`. What survives gen1 shrinks with them: Speedometer 3.1's default run, alternated with the commit before (the collections counted by a startup hook listening to the runtime's GC events), made 480 and 486 gen1 collections against 516 and 519, their summed time 5.6 and 4.8 s against 5.6 and 5.8 s, at scores of 9.23 and 10.6 against 9.68 and 9.91 (load average 3–7, falling through the session): within the score's spread, the gen1 count about 7 % lower, its pause not measurably. YouTube's cold shown time 6,529, 6,172 and 4,799 ms against 5,271, 6,463 and 5,094 before, jsfiddle's 1,684 and 2,061 ms (and one run at 4,717) against 1,785, 1,723 and 3,131: within the spread. `-t:Bench` against Node: nbody 13.3, spectralnorm 6.5, fannkuch 4.7, mandelbrot 2.2, navier-stokes 7.2, crypto 11.5, richards 15.8, splay 7.9, hash-map 13.6, cdjs 6.3, binarytrees 3.8 times Node at a load average of 6–14; hash-map, splay, richards and cdjs alternated engine-only with the commit before, three and four rounds, within their spread (hash-map 61.6, 48.4, 49.3 and 54.6 ms before, 62.3, 49.3, 49.3 and 50.9 after).

### ME2: a page's leftovers released (2026-12-23)

- **The pre-parse's name record compacted** (`LazyNames.Compact`, `parsing/PreParser.cs`): a script's record (every identifier inside a skipped function, in order, with its assignment mark) lives as long as any function it covers is unparsed, which for a bundle is the page's life. Its two lists (a reference and a `bool` per entry, grown by doubling) become, at the scan's end, an index per entry into the record's distinct names and a bit per mark. The tokenizer gives one string per distinct identifier text, so names are told apart by reference. YouTube's record 20 → 9.5 MiB, jsfiddle's 3.5 → 1.9; the scan of YouTube's 9.6 MB app script took the same time (124–155 ms against 129–133 before, three runs each alternated at a load average of about 3).
- **A skeleton's text and its lazy functions by position released after its parse** (`Skeleton.Parsed`): the text with the skipped bodies cut, which only the parse reads, and the map from a body's position to its lazy function, which only the analysis reads; positions need only the cuts. The unit's parser is no longer a field, as a parser kept with the unit kept the last text it parsed. YouTube's skeletons 18 → 2.4 MiB, jsfiddle's 11 → 0, GitHub's 8 → 0.
- **A module's source entry dropped once its record exists** (`ModuleScripts.Fetch`; a failed fetch stays, for the module map's error): the 9 MiB the review charged to `ModuleScripts` on jsfiddle and 11 on GitHub are not freed by it, as the module's compiled code holds the same string (`FunctionCode.Source`, which `Function.prototype.toString` and lazy parses read); the analysis now charges them there. What it frees is the entry, and the string once the module's code is gone.
- **The HTML parser after the parse** needed no change here: Blazor Native's parser releases its buffers at the parse's end since its Memory-Plan ME4 (Tech-Debt W54, closed).

| Page (MiB, cold, at 30 s; GitHub 25 s) | live before | after |
|---|---|---|
| jsfiddle | 443 | 430 |
| YouTube | 705 | 676 |
| GitHub | 403 | 378 |
| jsfiddle, tiers and code cache off | 369 | 356 |

Measured against the commit before ME3, in the session of ME3's and ME4's measurements. YouTube with the tiers off is left out: its runs reached different points of the page by 30 s (shown at 17–19 s), which moved its live heap by more than this stage's saving.

Time, alternated with the commit before ME3 in ME3's session: YouTube's cold shown time 5,555, 5,379 and 4,846 ms against 5,271, 6,463 and 5,094; jsfiddle's 1,761, 1,726 and 1,696 ms against 1,785, 1,723 and 3,131. Speedometer is measured with ME7 and ME8 against the commit before ME3 (below).

### ME7: never-called functions get no tree (2026-12-23)

**C, not E, by measurement.** The pre-parse's scan with arrows and methods (C's cost, at every script's load, off the page's thread) against the scan before, on YouTube's 9.6 MB app script (ES5: no arrow or method to skip, so pure cost) and on jsfiddle's 2.7 MB Monaco bundle (its module syntax cut for a script parse), `JsBench preparse`, three runs each, alternated, at load averages of 20–30 (other agents and two stages' gates): YouTube's scan 201–212 → 230–256 ms, its skeleton parse 0.1 ms in both (its functions all sit in one skipped wrapper); Monaco's scan 54–66 → 67–75 ms, its skeleton's parse 161–175 → 39–81 ms, the two together 215–241 → 107–156 ms. E (demoting analysed, uncalled children after their parent's emission) keeps today's scan and parse, builds every tree at load before letting go of it, pays the parse of every arrow and method a second time at its first call, and needs the same parses of an arrow or method alone that C does; C builds no tree for them at all, so C is taken (§8). The load's parse saving did not survive conformance, though: test262's lazy pass lost 1,544 scenarios with C alone (`parsed; expected SyntaxError at parse`: early errors in a skipped arrow's or method's body), so the skeleton that cuts only plain functions, what the load parsed before, is parsed too and dropped, on the thread pool beside the real parse and analysis (`CompilationUnit.StartValidation`), and its error is the script's. The load's parse is then about what it was in time and a little more in work; what C keeps is the memory.

**The scan** (`PreParser.Scan`) skips three kinds of body (`LazyKind`): plain functions as before; arrows with a block body, from their parameters (or `async`) once `=>` and `{` follow; and methods, getters and setters, from their modifiers and name (`static` apart), where a name follows `{`, `,`, `;`, `}` or `static` and its parameters and `{` are on one line, which in a valid script nothing but a method is, a statement's head (`if`, `for`, `while`, `switch`, `catch`, `with`) apart; a method named `constructor` is left to the parse. An arrow's or method's parameters are known as such only at their end, so a function in them is skipped as its enclosing function's child and parsed whole with the arrow or method later. Every identifier is now recorded, at any depth, and inside arrow bodies `this` and `super` too (an arrow's parameters' text is searched for them when it is found), and `new.target` everywhere: what an arrow takes from its enclosing function, whose layout comes before the arrow's parse. The analysis captures those for a skipped arrow (`Analyzer.CaptureFromLazy`): the enclosing function's `this`, its `new.target` (for `super` too), its `arguments` object when no binding of that name is on the way, made as `Resolve` would.

**The parse alone** (`CompilationUnit.ParseLazy`): an arrow with a parser that allows `super` and `new.target` outside a method (they are its enclosing function's, checked there, as for eval code); a method as the one member of an object literal (`({ … })`) or, for a class's (marked by its class's analysis, `LazyFunction.InClass`), of a class (`(class{ … })`), whose position the skeleton maps back by its origin. A skipped method's code range starts at its parameters, as a method parsed with its parent's does (`Function.prototype.toString`, Tech-Debt J8; the code cache's keys), not at its name.

| Page (MiB, cold, at 30 s; GitHub 25 s) | live before | after | tree before | after |
|---|---|---|---|---|
| jsfiddle | 399 | 323 | 116 | 61 |
| YouTube | 602 | 602 | 128 | 128 |
| GitHub | 342 | 311 | 75 | 45 |
| jsfiddle, tiers and code cache off | 270 | 199 | 68 | 15 |

Measured against ME2's commit, both on Blazor Native's packages of 18:34 (§9's earlier rows used the packages before; within each table the packages are the same). YouTube's app script is ES5, with nothing more to skip. Time, alternated with ME2's commit: YouTube's cold shown time 4,912, 5,041, 5,085, 4,903 and 6,095 ms against 4,935, 5,072, 4,921, 5,023 and 5,752; jsfiddle's 1,821, 1,811, 1,778 and 1,823 against 1,915, 1,805, 1,793 and 1,857; Speedometer 3.1 9.60 and 9.66 against 9.45 and 9.73 (and 9.60 and 9.81 before ME3), 485 and 488 gen1 collections against 481 and 476 (510 and 532 before ME3), their summed time 5.0 and 4.8 s against 5.6 and 5.5 s before ME3. All within the spread.

### ME8: per-site and per-function overhead (2026-12-23)

- **A site's string-primitive entry made on demand** (`PropertySite.Strings`, `Op.GetPrimitiveNamed`): the epoch, value and realm of a property found on `String.prototype` were three fields of every site, which most sites never fill; they are now an object made at a site's first read of a string's property, one indirection on that path (not inlined into compiled code). A site is 144 B where it was 160.
- **One compiler and promoter delegate per unit** (`CompilationUnit`, `CachedScript`): every `FunctionCode` had a delegate of its own for `Compiler`, and every tier-0 one for `Promoter`, made from the same method group of the same unit; one each now serves the unit (an image's script likewise).
- **Not done:** sites by kind (read sites without the write and add entries, 32 B each: the inlined write paths would need a write site type of their own, Tech-Debt J49); and the emit builders: a made batch's `MethodBuilder`s stay reachable through their module builder whatever `FunctionInfo` holds, so dropping its reference freed nothing (measured on YouTube: 10,900 method builders before and after; Engineering-Notes).

| Page (MiB, cold, at 30 s) | live before | after | sites before | after | compiler delegates before | after |
|---|---|---|---|---|---|---|
| jsfiddle | 321 | 318 | 13.4 | 12.1 | 1.5 | 0 |
| YouTube | 602 | 596 | 29.1 | 26.2 | 2.8 | 0 |

Measured against ME7's commit, both on Blazor Native's packages of 18:34.

### ME2 to ME8 together (2026-12-23)

The commit before ME3 against ME8's, both on Blazor Native's packages of 18:34, cold, MiB, in one session (load average 5–13):

| Page | live before | after | RSS before | after |
|---|---|---|---|---|
| jsfiddle (30 s) | 442 | 321 | 844 | 727 |
| YouTube (30 s) | 698 | 596 | 1,256 | 1,185 |
| GitHub (25 s) | 403 | 298 | 1,001 | 899 |
| jsfiddle, tiers and code cache off (30 s) | 368 | 191 | 751 | 587 |
| YouTube, tiers and code cache off (45 s: shown at 19 s) | 609 | 399 | 1,110 | 965 |
| Speedometer 3.1 running (45 s) | 601 | 543 | 1,119 | 1,054 |

§2's third criterion (40 % less on jsfiddle and YouTube with the tiers on) is met on neither: jsfiddle 27 %, GitHub 26 %, YouTube 15 %, whose app script has no arrow or method for ME7 to skip and whose largest item left is the trees of its promotable tier-0 functions (100 MiB, ME9's). With the tiers off (os.net's setting; its 35 % target) jsfiddle is 48 % lower and YouTube 34 %. Speedometer's default run, alternated: 9.15 and 9.40 against 8.69 and 8.82, gen1 collections 485 and 477 against 513 and 503, their summed time 5.0 and 5.0 s against 6.1 and 5.9 s, all pauses 8.1 and 8.0 s against 9.3 and 9.1 s. YouTube's and jsfiddle's cold shown times stayed within their spread through each stage (above).

### ME10: the emit graph let go after a function is made (2026-12-24)

A second review of the engine's memory (by cut: the bytes a dump loses when named fields are not followed) found that a code cache recording did not go once it was saved. Emission leaves an `ILGenerator`'s local in `Binding.Local`, `Binding.AccumulatorLocal` and `Scope.EnvironmentLocal`; with a recording each is a `TeeLocal`, whose saved half leads to its method builder, its module and so the whole `PersistedAssemblyBuilder`, and the live half likewise to the realm's batch assembly. No `CodeRecorder` was reachable at 30 s, yet 23 of jsfiddle's saved module builders were. ME8 had dropped `FunctionInfo.Method` alone and seen nothing freed, which is right: either kind of reference holds the graph.

`CompilationUnit.ReleaseBuilders` now runs for every function a `Flush` made, and after a loop entry's emission: its locals go, a tier-0 function's `Method` becomes the created `RuntimeMethod`, and `BodyMethod` goes. An optimised function keeps its `DynamicMethod`, which later direct calls name. No emission reads another function's locals (an outer environment is reached through the closure's). `CodeCacheTests.ASavedRecordingIsReleasedWhileItsScriptLives` fails without it.

A recording is now saved once its own script has been quiet for three delays (9 s), not ten (Tech-Debt J50). The delay was chosen by what the next visit's image lacks, a cold visit and two warm ones each: GitHub's fallbacks 19 and 19 at ten delays, 19 and 20 at three, 45 and 46 at one; all 63 images were stored each time. So a script waits for its page's quiet moment as before, and one kept waiting by the others holds its recording a third as long.

| Page (MiB, cold, at 30 s; GitHub 25, Speedometer 45) | live before | after | emit graph before (by cut) | after |
|---|---|---|---|---|
| jsfiddle | 319 | 246 | 75 | 0 |
| YouTube | 598 | 484 | 114 | 0 |
| GitHub | 266 | 208 | 56 | 0 |
| Speedometer 3.1 running | 124 | 107 | 1 | 0 |

Measured against ME8's commit in one session at a load average of 9–31, on Blazor Native's packages of 18:34 the day before, without the change of delay. Speedometer's figures say little, as its run was slowed by the load (ME11). RSS did not follow (jsfiddle 706 and 712, YouTube 1,173 and 1,151): the memory is given back at the next full collection, which an open page does not start (Tech-Debt B11's rule and Memory-Plan §8 are open).

**os.net's own part.** There `DynamicMethods` keeps each method's generator (`State.Generator`: 36 MB on jsfiddle, about 78 on YouTube) for the `DynamicMethod`'s life. It is not this graph: the generator hangs off the method itself, which the browser must keep, and os.net's IL locals do not lead to it. Only os.net can let it go, once `Define` has run.

### ME11: queued promotions let go of a page left (2026-12-24)

`BackgroundPromotions` runs its queue on one thread, and what is queued held its unit or its script's code, so its realm: in Speedometer the queue ran thousands of promotions behind (2,400 to 6,500 waiting at 45 s, nearly all of them cached functions waiting for the JIT to compile their image's optimised method), and the frames of suites already over stayed with it, 30 realms in the review's dump. ME6 had counted one realm because it looked once the run was over and the queue empty.

A queued promotion, loop entry or cached swap now holds its unit, function and code weakly. A cached function's image method is still compiled when its realm has gone, as every later load of the image runs the same method: the review's first version skipped it and Speedometer lost score. `BackgroundPromotionTests.ARealmLeftWithQueuedPromotionsIsCollected` holds the queue up and finds the realm collected, for emitted and for cached functions; each half fails without its part.

Speedometer 3.1's default run, ME8's commit against this one with ME10, ME12 and ME13, in four rounds alternated in one session:

| | round 1 | 2 | 3 | 4 |
|---|---|---|---|---|
| Load average | 5–8 | 6–8 | 6–8 | 12–15 |
| Score before | 7.84 | 7.82 | 7.90 | 6.76 |
| after | 7.80 | 7.90 | 7.16 | 6.66 |
| Peak RSS before (MiB) | 2,622 | 2,662 | 2,101 | 2,659 |
| after | 816 | 832 | 811 | 806 |
| Mean RSS before | 1,065 | 1,066 | 892 | 1,071 |
| after | 570 | 571 | 574 | 567 |

The scores are equal within each run's own spread (±1.0 to 1.4); a change of a few per cent would not show. Collections: gen1 518–548 before, 574–593 after; gen2 49–63 before, 115–120 after; the pauses' sum the same (8.7–8.8 s in the quiet runs of both). At 45 s the live heap was 325 MiB before and 103 after. Other pages gain nothing in one load, as their queue is empty by 30 s.

### ME12: nothing of the browser runs after it (2026-12-24)

Where apps share a process, as on os.net, a thread or timer an app leaves behind keeps the app loaded: an exited browser kept about 440 MiB of os.net's heap (os.net's review of its memory), its `ChunkPrefetch` threads waiting for ever. On the desktop the process's end hides it. `ScriptCompiler.StopBackgroundWork`, called once the host has shut down (`Program.cs`), ends the engine's eight threads and the code cache's timer for good: what is queued is dropped, what is running waited for, a second at most for each group. The threads are one class now, `BackgroundThreads<T>`.

What else could outlive a page or the app was looked for (every `Thread`, `Timer`, blocking wait and static queue), and four more ended:

- a worker blocked in `Atomics.wait` never saw `terminate()`, so its thread stayed: `Realm.RequestInterrupt` now wakes it;
- `AbortSignal.timeout`'s timer kept its realm until it fell due, up to 24 days: a page or worker left ends its timers (`DomRealm.EndTimers`);
- `Atomics.waitAsync`'s promises stayed in a static list with their realm, for ever without a timeout: dropped with it;
- the pages unloaded at shutdown started `LeftPageCollector`'s timer again: it is disposed with the host.

`StorageAndMessagingTests.APageLeftEndsItsBlockedWorkersAndTimers` fails without either of the first two. Measured on the desktop with a startup hook listing the process's threads at `ProcessExit`, after 15 s of jsfiddle: three `JavaScript chunks` and five `JavaScript promotions` threads before, none after. On os.net's device every browser unloads after its exit and none of its threads is left ("On os.net's device", below).

### ME13: the C library's freed memory given back (2026-12-24)

glibc keeps what a process frees in arenas, one for every few threads, and the JIT and Reflection.Emit free a lot of it while a page's scripts compile. `NativeHeap.Trim` calls `malloc_trim(0)`, found at run time (Linux, `libc.so.6` with `gnu_get_libc_version` and `malloc_trim`); with another C library, or on os.net, it does nothing. `LeftPageCollector` calls it on the thread pool at the end of each of its rounds, whether the aggressive collection ran or not, and once a page shown in a tab that left none is loaded and idle. That second case trims only: it collects nothing, so the collector's rule is as it was (§8, Tech-Debt B11).

| Page loaded cold | working set before the trim | after | the trim |
|---|---|---|---|
| jsfiddle (5 runs) | 655–672 | 599–606 | 2.9–3.6 ms |
| YouTube (4) | 1,014–1,099 | 970–1,045 | 2.0–3.1 ms |
| GitHub (3) | 584–591 | 534–547 | 2.3–3.3 ms |
| Speedometer's page while its suites load (2) | 244–251 | 240–241 | 0.4–0.7 ms |

It runs off the UI thread; an arena is locked while it is walked, so an allocation there can wait those few milliseconds at most.

The review's session of ten pages, 19 s each, twice through the same five in one process, RSS in MiB, ME8's commit against ME10 to ME13 (one run each):

| | jsfiddle | GitHub | YouTube | Wikipedia | home | jsfiddle | GitHub | YouTube | Wikipedia | home | peak |
|---|---|---|---|---|---|---|---|---|---|---|---|
| before | 714 | 668 | 1,455 | 564 | 579 | 830 | 1,010 | 1,138 | 679 | 676 | 1,500 |
| after | 666 | 599 | 1,346 | 478 | 546 | 779 | 903 | 1,119 | 574 | 566 | 1,454 |

What the home page keeps at the end is the caches' (ME5) and the memory the collector's rule leaves (§8).

### ME14: code that runs once keeps no tree (2026-12-24)

ME9 planned to parse a tier-0 function again at its promotion and so keep no tree for it. A first form was built and measured: once a script is quiet, the trees of its functions called at most once go, and one promoted later is parsed and analysed again, emitted only if every environment is laid out as before. It saved 9 MiB on YouTube, 5 on jsfiddle and 3 on GitHub, not the 68, 21 and 22 the review expected, because 85 % of those trees (by their source's length, on YouTube; two thirds on jsfiddle) are chunks', which are not parsed alone. It was not kept.

Those chunks need no second parse. They are pieces of a bundle's wrapper: a script's or module's top level, or a function called where it is written (`(function () { … })()`, `.call(this)`), which run once. A function so called outside any loop is marked by the analysis (`FunctionInfo.CalledInPlace`), and if the code it stands in runs once and its own method has no loop, it and its chunks get no promoter (`CompilationUnit.NeverHot`), so ME3's rule lets their trees go as soon as they are compiled. Such code never reached the promotion heat, so nothing is compiled differently; one with a loop keeps its promoter for on-stack replacement.

| Page (live MiB, cold, at 30 s; GitHub 25) | ME8 | with ME10 to ME13 | with ME14 |
|---|---|---|---|
| jsfiddle | 322 | 246 | 222 |
| YouTube | 597 | 483 | 412 |
| GitHub | 265 | 208 | 207 |

Tier-0 trees left: YouTube 35 MiB of 103, jsfiddle 22 of 35, GitHub 33 of 34. GitHub's scripts are small modules whose functions are called more than once.

Speedometer 3.1's default run, ME13 against ME14, four rounds alternated at load averages of 6–10: scores 7.98, 7.10, 7.17 and 8.05 before, 7.39, 7.13, 7.34 and 8.09 after; peak RSS 797–840 and 785–865 MiB. YouTube's cold shown time, fifteen loads of each, alternated: median 5.8 s before and 5.9 after, both falling in the same three groups (2–2.6, 5.7–6.2 and 7.4–7.8 s: its experiments), the process's CPU time 34.4 and 34.6 s.

### ME15: collected more often, under a cap (2026-12-25)

`LeftPageCollector`'s decisions are now these (§8), over `IGarbageCollector`, which the tests stand in for:

- **The aggressive collection** runs when at least 48 MiB of the committed heap is free and at most 300 MiB live; after a page left also above that, when as much is free as lives (ME1's rule).
- **After a tab's first load** one background collection, then the aggressive one by the first half of that rule. One is enough, as what a load leaves is mostly plain buffers.
- **Without concurrent collection** (`GCSettings.LatencyMode` is `Batch`, or `GC.GetConfigurationVariables()` says `ConcurrentGC` is false) one full collection after a page left, none after a load, no aggressive one. On the desktop `DOTNET_gcConcurrent=0` gives that, and a run so logged `no concurrent collection` after its one collection. On os.net's device it does the same ("On os.net's device", below).

Measured headless, ME14 against ME15, alternated, two loads of each, cold, at load averages of 5–9 (working set in MiB after the collector's round and its trim; RSS at the run's end, 10–20 s later):

| Page | after the round, before | now | at the end, before | now | the pause |
|---|---|---|---|---|---|
| GitHub | 552, 544 | 487, 478 | 561, 564 | 548, 539 | 170, 180 ms |
| jsfiddle | 591, 599 | 534, 530 | 632, 649 | 612, 614 | 249, 260 ms |
| YouTube | 983, 942 | 946, 979 | 1,104, 1,083 | 1,031, 1,053 | none: 487–491 live |

A page that keeps allocating takes most of it back within seconds. Shown times are outside the change, as it runs once a page is idle.

The review's session (five sites twice, 19 s each, in one process, one run each), RSS in MiB as each page was left:

| | jsfiddle | GitHub | YouTube | Wikipedia | home | jsfiddle | GitHub | YouTube | Wikipedia | home |
|---|---|---|---|---|---|---|---|---|---|---|
| before | 637 | 599 | 1,305 | 451 | 435 | 783 | 872 | 1,097 | 566 | 560 |
| now | 635 | 589 | 1,323 | 462 | 376 | 774 | 873 | 1,071 | 563 | 492 |

The gain is where a light page follows a heavy one: 59 and 68 MiB at the home page, for pauses of 28 and 21 ms. The longest pause of the session was 249 ms (GitHub, which ME1's rule already took: 234 ms before); YouTube was collected in neither.

### ME16: the caches' budgets (2026-12-25)

The budgets are §8's. `BrowserCodeCache` is the disk cache itself when there is a profile folder, `MemoryCodeCache` only without one, and it no longer takes a cache behind it. A miss on disk asks whether the file exists first: an exception for each script never seen, and for each image with no fallback mark, was the price of the simpler code.

YouTube headless, three cold loads and three warm ones of each, alternated, at load averages of 7–9; live is the managed heap after two forced full collections at 32 s (warm 27 s):

| | live before (MiB) | after | shown before (s) | after | images loaded, before | after |
|---|---|---|---|---|---|---|
| cold | 413, 411, 411 | 390, 390, 389 | 6.5, 6.1, 6.1 | 6.3, 6.4, 6.3 | | |
| warm | 380, 368, 367 | 384, 356, 345 | 5.9, 5.7, 5.8 | 5.8, 6.0, 5.6 | 69, 99, 87 ms | 28, 74, 86 ms |

Cold, 22 MiB less live, the size of the images the load stored. Warm, the first run after the change is not comparable: it met two scripts more than its cold visit had and compiled them (9 misses against 7). Neither load is slower. RSS does not show it (1,036–1,041 MiB before the collections, 1,042–1,057 before the change), as an open YouTube is above ME15's cap. Speedometer, whose later iterations load every image again, was measured with ME17 (below).

### ME17: a script's source kept a byte a character (2026-12-25)

A script's text lived as a .NET `string` for as long as any of its functions: 29 MiB on YouTube. `ScriptSource` (`common/…Runtime/functions/`) keeps it as Latin-1 bytes once the parse is done. A few characters past Latin-1 are common in a large bundle, so the text is taken in segments of 4,096 characters and only those holding one stay UTF-16; a text with half its segments wide, or under 4,096 characters, stays the string it was. An inline script's text stays shared with its text node (`CompileOptions.SourceShared`), as a second copy would only add to it.

`Function.prototype.toString`, a lazy parse and the code cache's fallback decode the range they need into an ordinary string. Positions are the text's, in UTF-16 units, so error stacks and the code cache's keys are as before. There are no source maps in the browser to keep right. `ScriptSourceTests` compares every read with the string's, with wide characters at a segment's ends and a surrogate pair across two, and runs a script that reads its source back from a first visit and from its image.

YouTube headless, in ME16's session and by its measure:

| | live before (ME16, MiB) | after | shown before (s) | after |
|---|---|---|---|---|
| cold | 390, 390, 389 | 376, 375, 373 | 6.3, 6.4, 6.3 | 6.0, 7.5, 7.2 |
| warm | 384, 356, 345 | 362, 357, 332 | 5.8, 6.0, 5.6 | 2.1, 3.8, 6.1 |

Cold, 14–16 MiB less, as the review estimated. The warm loads differ in how many functions they compiled past their images, so say little. The shown times fall in the groups YouTube's experiments give it (ME14's fifteen loads: 2–2.6, 5.7–6.2 and 7.4–7.8 s).

Speedometer 3.1's default run, ME15 against ME16 and ME17 together, four rounds alternated at load averages of 5–15: scores 7.54, 7.81, 7.72 and 7.42 before, 7.42, 8.02, 7.22 and 7.37 after, each run's own spread ±1.1–1.2; peak RSS 798–806 MiB before and 757–806 after, mean 548–563 and 531–541.

### ME18: server GC on the desktop (2026-12-25)

`ServerGarbageCollection` is set in the app's project. The runtime adapts the number of heaps to the program (its default since .NET 9), so a page does not pay for one per core. Measured on the ReadyToRun build with `DOTNET_gcServer` 0 and 1, headless, alternated, at load averages of 5–17.

Speedometer 3.1's default run:

| | round 1 | 2 | 3 | 4 | mean |
|---|---|---|---|---|---|
| Score, workstation | 7.62 | 7.88 | 7.58 | 7.49 | 7.64 |
| server | 8.34 | 9.11 | 8.91 | 8.95 | 8.83 |
| Peak RSS (MiB), workstation | 791 | 803 | 784 | 778 | 789 |
| server | 1,013 | 1,047 | 1,010 | 1,003 | 1,018 |
| Mean RSS, workstation | 557 | 556 | 543 | 563 | 555 |
| server | 642 | 650 | 670 | 643 | 651 |

One page in a fresh process, cold, three runs each (RSS in MiB):

| Page | at the end, workstation | server | peak, workstation | server | the aggressive collection, workstation | server |
|---|---|---|---|---|---|---|
| YouTube (40 s) | 1,038, 1,062, 1,059 | 1,149, 1,147, 1,229 | the same | 1,149, 1,156, 1,229 | none | none |
| GitHub (35 s) | 544, 554, 550 | 570, 577, 556 | 593, 577, 584 | 685, 677, 672 | 171–186 ms | 53–83 ms |
| jsfiddle (35 s) | 632, 634, 624 | 831, 852, 638 | 672, 657, 638 | 877, 886, 714 | 239–262 ms | 46–79 ms |

The session of ME15 ended at 513 MiB against 474, its peak 1,436 against 1,407, and its longest collection took 82 ms against 248. Shown times and startup do not differ. The process has about 20 threads more (55 against 34).

**Kept on.** The gain shows in every pair, 9 to 19 %. The cost at a page's end is 12 % on YouTube, 3 % on GitHub and 23 % on jsfiddle, and the collector still brings a light page back to about where it was. It takes back part of what ME10 to ME17 saved: a machine short of memory can run with `DOTNET_gcServer=0`.

### On os.net's device (2026-12-26)

The first run of ME10 to ME18 on os.net, and of ME2 to ME8, which had not been measured there either (Tech-Debt J52 and B11, closed): the browser packed at `556418e`, Blazor Native at `71857d3`, os.net at `be5f536`, on the Ryzen mini PC. The full record, with the cold boot, is os.net's Browser-Platform-Plan §9, "The memory stages on the device".

| GC heap live after a full collection (MiB) | before (`0.1.0-r23`, ME1) | now |
|---|---|---|
| jsfiddle.net shown | 571 | 385 |
| youtube.com shown | 822 | 567 |
| youtube.com, browser exited | 177 | 171 |

- **The pages draw** (YouTube, GitHub, jsfiddle), shown as fast as before, and jsfiddle's input is unchanged within the rounds' spread. Of the syntax trees little is left: `Identifier` and `MemberExpression` nodes were 54 MiB on YouTube, now 9.
- **ME12:** every browser unloaded after its exit, and `ps` showed no thread of it.
- **ME13:** no trim ran, as meant.
- **ME15:** the collector saw that no collection is concurrent and ran one full collection for each page left, none after a load and no aggressive one: 19 for 19 navigations in a 300 s session of six sites. Each paused 70 to 320 ms (median 150) and freed 101 to 127 MiB when jsfiddle or GitHub was left, and mostly under 25 after the lighter pages. The pauses sum to 11.1 s, against 8.9 s with `--Browser:CollectLeftPages=false`; with ME1's collections it was 17.8–23.1 s against 12.1–12.8. For the 2 s more the system's live heap, as its last collection left it, is 307 MiB on average instead of 405, and at most 491 instead of 599.
- **ME18's setting is ignored there,** as meant: os.net's GC says `ServerGC = False`. The package carries IL only.
- **Not exercised:** ME11's promotions held weakly, as os.net runs with the engine's tiers off, and ME16's code cache budget, as the cache stores nothing there (os.net's Tech-Debt E59).

### ME19: the textures of svgs and canvases go with them (2026-12-27)

Blazor Native's `8d1fdfa`, its own plan's ME18. The renderer retired a live image's texture only once its source was no longer `Registered`, which only the registry of `bn-live:` images ever says; an inline svg's scene and a canvas have none, so their textures and pixels stayed until the document was replaced. Now they release their ids as other images do, and the renderer retires what it has under a released id once no frame in flight reads it.

Speedometer 3.1's default run, headless, the two engines alternated twice, by that stage: RSS at the end 1,024 and 1,004 MiB before, 751 and 787 after; video memory 201 MiB before, 21 after; live managed memory 211 and 68 MiB (one dump each); the score 10.2 and 9.66 against 10.2 and 10.4, on a loaded machine. Never run on os.net's device (Blazor Native's Tech-Debt S194).

### ME20: a second round once the code cache has saved, and a cap for server GC (2026-12-27)

`LeftPageCollector`'s decisions, changed in three places (§8):

- **Another round after the code cache's saves.** A script's image is saved 3 to 9 s after its last compile, later than the first round, and what it is made from is garbage only then. If images are still to be saved when a round ends (`ScriptCompiler.CodeCachePending`), a second one follows once they are, by the rules of a first load: one background collection, then the aggressive one if it pays. One round, waiting for the saves, was measured first and gives the same settled memory, but the saves then run on top of all the load left (peak 688–720 MiB on GitHub against 604–615 before), and a page left before them would leave everything to the next one.
- **The cap by the GC.** 700 MiB live with the server GC, 300 with the workstation GC: the most each collects in about 0.3 s, at the worst rate measured.
- **More background collections after a page left,** at most five, while a realm of a page left lives or the last collection freed 48 MiB. After YouTube two were sometimes too few: 600, 447, 117, then 94 MiB live, one collection after another, as 13,500 finalizers of its compiled methods ran between them.

Headless, 1280×800, a fresh profile, `ce1ad69` against this stage, alternated, Blazor Native at `3059804`, load averages of 1–3 (three runs before, the first at a load of 6–10, and two after; the RSS in MiB at 45 s, YouTube 60):

| Page | settled before | after | peak before | after | the two pauses (ms) |
|---|---|---|---|---|---|
| YouTube | 1,184, 1,121, 1,272 | 944, 954 | 1,184, 1,121, 1,272 | 1,135, 1,093 | 93–94, 73–74 |
| jsfiddle | 608, 653, 646 | 680, 507 | 716, 788, 735 | 738, 790 | 69–99, 44–70 |
| GitHub | 556, 553, 559 | 425, 426 | 615, 607, 604 | 659, 669 | 63–72, 40–44 |
| Wikipedia | 269, 267, 271 | 258, 239 | 336, 318, 341 | 334, 331 | 23, none |

- **YouTube** is at 715 MiB after its second round and grows back by about 6 MiB/s, as it goes on allocating into the server GC's gen0 budget: hence 950 at 60 s (ME21, and §8's open decision).
- **jsfiddle** has two states (§10). Quiet, it stays at 507. In the other something lays out all the time, 9.6 MiB/s, and its 486 after the second round were 680 again 25 s later.
- **A heavy page left for a light one,** YouTube to Wikipedia at 25 s (one navigation): 384 and 424 before, 370 and 354 after. The profile's case (1,200 kept with Wikipedia open) came of three pages in a row, and it did not come again in two runs of a like session, before or after, so it is not shown fixed. What the session gains is under the heavy pages themselves. RSS as each page was left, 19 s each, two runs before and two after, the latter with ME21:

| | jsfiddle | GitHub | YouTube | Wikipedia | home | peak |
|---|---|---|---|---|---|---|
| before | 667, 726 | 1,044, 1,043 | 1,349, 1,490 | 454, 468 | 358, 390 | 1,466, 1,541 |
| after | 551, 513 | 519, 500 | 1,076, 1,082 | 420, 414 | 345, 351 | 1,582, 1,647 |

  The peak is YouTube's load on what GitHub left, and not lower.
- **The longest pause** in any run was 145 ms (YouTube's first round, 480 MiB live), 0.3 ms a MiB.
- **os.net:** nothing changes there. No collection is concurrent, so each page left still costs one full collection, and the code cache stores nothing. Not run on the device.

Speedometer was measured with ME21.

### ME21: a quiet page allocates less (2026-12-27)

The browser's part; `GridLayout`'s lists are Blazor Native's. Allocation of a page nobody touches, by `GCAllocationTick` events over 25 s from the 30th (sampled every 100 KB or so, with stacks):

- **The event loop turned over nothing.** YouTube's idle turns were thousands a second. A .NET timer waits whole milliseconds and drops the fraction, so a wake-up set for 0.7 ms before a script's timer was due came at once, found nothing due and set itself again, until the time came. `EventLoop.ArmWake` now rounds the wait up; a timer runs at most about a millisecond later than before, and never early.
- **A turn allocates nothing of its own.** The loops on a host and the agent's loops (`OnSameHost`, the checkpoint's copy) are arrays kept until a loop joins, leaves or is shown; the posted turn is one delegate a loop; a timer's task is made only once it is due.
- **`Object.getOwnPropertyNames` and `getOwnPropertySymbols`** fill their array directly, and `OwnPropertyKeys` builds one list, of the right size, where it built four; the lists of indices and symbols are made only when there are any. `Reflect.ownKeys`, `Object.assign` and the others that list keys gain by the same.

| YouTube, idle | before | after |
|---|---|---|
| Allocated (MiB/s), three runs | 5.00, 5.06, 5.44 | 3.69, 3.69, 3.69 |
| CPU (of a core) | 12–16 % | 2–3 % |
| RSS at 60 s (MiB), ME20 against ME21 | 944, 954 | 886, 860 |

What is left on YouTube is its own script's, 97 % of it under one animation frame callback: iterator results, closures, strings and arrays. A quiet jsfiddle allocates 0.25–0.31 MiB/s instead of 0.38; its busy state is unchanged at 9.4–9.6, mostly layout's (§10). GitHub and Wikipedia allocate next to nothing.

Speedometer 3.1's default run, `ce1ad69` against ME20 and ME21 together, two rounds alternated at load averages of about 2: scores 13.6 and 14.0 before, 13.6 and 13.8 after (each run's own spread ±2.5–2.6); RSS at the end 1,012 and 1,052 MiB before, 998 and 1,043 after.

**Blazor Native's part** (`ae63dc4`, its own plan's ME19): grid layout works on scratch kept across passes instead of new lists for each grid and measurement; an update that finds nothing to do no longer joins the texts of `style` elements or makes an empty list; a long `style` attribute's tokens start at a chunk of 16 instead of taking one of 2,048. By that stage's measurement the engine's own allocation on an idle YouTube fell from 0.28–0.29 MiB/s to 0.00, and on a quiet jsfiddle from 0.28–0.29 to 0.07–0.10. jsfiddle's busy state did not occur in its runs; a page of 60 grids in a grid, laid out each frame, went from 37.1 to 0.35 MiB/s.

### ME22: a never-called function's records slimmed (2026-12-26)

YouTube makes 38,000 functions it never calls. Each keeps what its closure and its later parse need (a `FunctionInfo`, a `FunctionCode`, a `LazyFunction`), and kept more:

- **The skeleton's stub of it.** `FunctionInfo.Node` held the node its parent's parse gave (its header, and its body cut to `{}`). The first call parses the function again and replaces it, and what the analysis reads of the stub (its range, `length`, kind) is read when the function is found. `Analyzer.Function` lets it go there. A parent whose own tree is kept holds the stub anyway, so GitHub gains nothing by this one.
- **Lists that stay empty** (`FunctionInfo`'s parameters, children and scopes, `LazyFunction`'s children, a scope's bindings and hoisted functions, a skeleton's cuts) are now `OnDemandList`s, a struct whose list is made at its first item; a scope's names and a skeleton's functions by position are null while there are none, and so are a function's loops when it has none.
- **`CompilationUnit.keyCounts`,** the rank of each code among those of its range, kind and name, is dropped once the unit's recording is saved or given up. A unit that compiles what a cached script's image lacks keeps it, as every function it finds is matched by rank.

| By count in the dump (MiB) | YouTube | jsfiddle | GitHub |
|---|---|---|---|
| Stub nodes (by cut) | 10.7 → 0 | 4.5 → 0 | 0 |
| Empty lists and dictionaries of the compiler's | 7.9 → 0 | 4.1 → 0 | 2.7 → 0 |
| `keyCounts` (by cut) | 2.7 → 0 | 1.7 → 0 | 1.2 → 0 |

The live heap, settled (YouTube 60 s, the others 45 s), cold, one run each, on Blazor Native's packages of 2026-12-26 19:57: YouTube 370 → 349 MiB, jsfiddle 202 → 193, GitHub 181 → 181. GitHub's page had 2.2 MiB more of decoded images in the later run (155 against 124), which hides most of its 3.9. RSS does not follow before a collection gives the memory back (ME20).

test262's two files at their 10 s limit (Tech-Debt J15) timed out in whole runs at a load average of 9 to 24. On a quieter machine (4 to 6) the same subset is at its baselines, eager, promote-at-1 and through the code cache; alone the regular expression one takes 9.5 s a scenario, before and after.

### ME23: an optimised method's emit state let go (2026-12-27)

ME10 let go of what our own compiler kept of an emission (locals and builders); nothing of ours held more of an optimised method. The rest was CoreCLR's, for the `DynamicMethod`'s life: 16 MiB on YouTube for 2,700 methods, by reading the runtime's source and a dump:

- **The generator** (`DynamicMethod._ilGenerator`: the IL buffer at up to twice its length, labels, fix-ups, the local signature) is read only when the method's descriptor is made, which its first `CreateDelegate` does. `DynamicTokens.MakeDelegate` makes the delegate and then clears the field.
- **The token list** (`DynamicScope.m_tokens`) got an entry at every call, field access and type operand: 92,000 boxed method handles and 55,000 field entries for those methods. It cannot go, as the JIT reads it at the method's first call and a callee's `DynamicMethod` lives through it. An optimised method is now emitted as a tier-0 one already was, by tokens looked up once (`BatchILGenerator` over `DynamicTokens`): one entry for each member a method names, the entry itself shared by every method of the process, and the list trimmed.
- **What stays** is the IL, the local signature and the exception clauses that the method's resolver copied for the JIT (2 MiB on YouTube). Nothing says when a method has been compiled, unless it was compiled ahead, so they are left.

| `DynamicMethod`s and all they hold (MiB) | YouTube | jsfiddle | GitHub |
|---|---|---|---|
| before | 16.1 | 8.8 | 7.3 |
| after | 4.6 | 3.1 | 2.4 |
| of it generators | 5.0 → 0.1 | 2.7 → 0.1 | 2.2 → 0.1 |
| of it tokens | 7.8 → 1.1 | 3.9 → 0.7 | 3.5 → 0.6 |

The generators left are .NET's own compiled regular expressions'. The live heap, with ME22's part (settled, one run each, MiB):

| | before ME22 | with ME22 | with both |
|---|---|---|---|
| YouTube | 370 | 349 | 338 |
| jsfiddle | 202 | 193 | 188 |
| GitHub | 181 | 181 | 177 |

**Time.** `-t:Bench`, the build before ME22 against both stages, alternated (two rounds of three processes): sixteen averages between 2.2 % faster and 3.1 % slower (splay, whose own rounds differ by 4 %), the compiler's cost per function unchanged within its rounds (112 to 152 µs warm). unipoker's first iteration takes about 250 or about 350 ms, with and without the change (ten runs each: 250 twice before, once with ME22, never with both), so its medians of three jumped from 254 to 345 there without meaning anything.

**os.net** keeps its emit state its own way and lets go of the generator itself since its `5cde66d`; it has none of these private fields, so there the runtime's generator is used as before (Tech-Debt J55, never run).

### ME24: closures carry less (2026-12-27)

A closure's own properties (`length`, `name`, a sloppy function's `arguments` and `caller`, and `prototype` with its object) are made when something first needs them, not with the closure. Until then the function has a shape of a kind of its own (`ShapeKind.Closure`, one per realm and prototype), no slots and no `prototype` object; `ScriptFunction.Settle` makes them all at once, in the order the specification's steps give them, under the ordinary shape they lead to. What only constructors use (the class's elements, the instances' capacity and shape, the cached `prototype` slot) moved to a record made at the first `new`, which takes the place of the object's `Extras`; `HomeObject` and `Outer` share one field. A `ScriptFunction` is 72 bytes, 128 before.

The laziness is not observable: every way to add, change, delete or list a function's properties, to change its prototype or to make it one settles it first. A read of `length` or `name` is answered without settling where no cache is filled, and `f.call`, `f.apply`, `f.bind` and an absent property are cached on the closure shape as on any other. A store, or a read of one of the five keys at an inline cache or in the shape's lookups, settles first, so no cache holds what the closure shape says of them. The trusted path pays nothing: no check was added to a cached access or to a call.

A heap dump in the settled page (MiB; one run each, cold, the engine at `ce1ad69` with and without this change, before ME22 and ME23, alternated in one session at a load average of about 9):

| | YouTube (60 s) before | after | jsfiddle (45 s) before | after | GitHub (45 s) before | after |
|---|---|---|---|---|---|---|
| Closures alive | 103,535 | 103,558 | 37,978 | 37,963 | 23,869 | 23,868 |
| their objects | 12.6 | 7.1 | 4.6 | 2.6 | 2.9 | 1.6 |
| their property arrays | 9.3 | 1.4 | 3.1 | 0.7 | 1.8 | 0.2 |
| their `prototype` objects | 6.8 | 0.5 | 0.4 | 0.0 | 0.6 | 0.1 |
| All of it, with the constructors' records | **28.7** | **9.2** | **8.2** | **3.4** | **5.3** | **2.0** |
| Live heap | 370 | 350 | 208 | 198 | 186 | 181 |

88 % of YouTube's closures, 85 % of jsfiddle's and 91 % of GitHub's never needed a property of their own. That is more than §10's estimate (10–14 MiB on YouTube), which left the arrays as they were.

Speed, a micro-benchmark in ns per operation, three alternated runs:

| | before | after |
|---|---|---|
| a sloppy, strict or arrow function made | 30, 28, 22 | 16, 14, 16 |
| an object literal with two methods; with a getter | 84; 79 | 59; 50 |
| a function made and called once | 32 | 14 |
| a call through a variable; through `.call` | 10.4; 21 | 10.1; 19 |
| `new` of a function; of a derived class; `instanceof` | 27; 62; 36 | 27; 61; 35 |
| a function made and constructed once | 165 | 157 |
| a function made and its `prototype` written | 36 | 37 |
| a function made and a property added; an arrow function made and its `length` read | 53; 21 | 60; 28 |
| a missing property read of a new function | 47 | 11 |
| `.call` at a site where half the functions have made their properties | 36 | 43–50 |

The slower rows are what laziness costs: a closure that does need its properties makes them in a second step, and a site then meets two shapes where it met one.

**Speedometer 3.1's default run,** ME24 and ME25 together against neither, four alternated runs each on a quiet machine: 14.0, 13.9, 13.7 and 13.9 against 13.7, 13.5, 13.8 and 13.5, and a peak RSS of 992, 978, 997 and 1,022 MiB against 1,059, 1,046, 1,024 and 1,025. An earlier pair of pairs at a load average of 9–11 gave 8.85 twice against 9.09 and 9.05, which the quiet runs did not repeat. `-t:Bench`, the machine to itself: every benchmark within 2 % (richards 38.1 → 38.1 ms, splay 129 → 128, cdjs 62.9 → 61.7, binarytrees 318 → 321).

**Gates** (ME24 and ME25 in one worktree, rebased on ME23): test262 at 8 threads, eager, lazy and promote-at-1, at their baselines; `-t:Test` 536 of 536; `-t:Sites` GitHub with 0 engine errors. The web layer is untouched, so no `-t:Wpt`. Never run on os.net (Tech-Debt J56).

### ME25: the reflection caches and the error stacks' tables (2026-12-27)

What grew with a page was two things, both one per tier-0 batch's emitted type, of which YouTube makes 8,300 and nearly all hold one method:

- **`CompilationUnit.Flush` listed each type's methods** (`Type.GetMethods`), and the runtime's cache of a type keeps a `RuntimeMethodInfo` for every method listed, `object`'s seven too, for the type's life. A batch of up to 16 functions now asks for each method by its name, which caches that one alone; a larger one still lists them.
- **`ErrorStacks` kept a `Dictionary` per type** to name a frame's function. The first method's entry is in fields now, and a dictionary is made only for a type's second.

MiB in the same dumps as ME24's, with ME24 in both:

| | YouTube before | after | jsfiddle before | after | GitHub before | after |
|---|---|---|---|---|---|---|
| `RuntimeMethodInfo` objects | 74,977 | 8,942 | 58,393 | 7,629 | 35,828 | 4,761 |
| Reflection (methods, their lists, the types' caches) | 10.0 | 3.3 | 7.8 | 2.6 | 4.8 | 1.6 |
| `ErrorStacks`' tables | 3.0 | 1.2 | 2.1 | 0.9 | 1.4 | 0.6 |
| Live heap | 350 | 343 | 198 | 193 | 181 | 180 |

**Neither outlives its page.** The caches hang on the emitted types and the tables hold them weakly, so both go when the realm's collectible assemblies do; `ErrorStackTests.TheMethodsOfARealmLeftAreCollected` holds that for a tier-0 type, a promoted function's `DynamicMethod` and a generator, after an error's stack was read. The code images kept for later loads (§8) keep theirs, one table each. The web layer has no reflection cache that grows with a page: its bindings are generated.

Speed and gates are ME24's, run on both stages together.

### The second round together (2026-12-27)

ME19 to ME25 in one build for the first time: the browser at `065ccfd` on Blazor Native at `ae63dc4`, against §10's build (`ce1ad69` on `3059804`). §10's method: headless, 1280×800, server GC, a fresh profile per run, `/proc` sampled twice a second, a dump at each page's end read with ClrMD; two rounds, the order turned in the second, the machine to itself (load average 1–2.5). MiB, settled at 45 s, YouTube at 60:

| Page | Settled RSS before | after | Peak RSS before | after | GC live before | after | GC committed before | after |
|---|---|---|---|---|---|---|---|---|
| Wikipedia | 266, 273 | 238, 250 | 336, 340 | 320, 329 | 61, 66 | 58, 58 | 88, 87 | 61, 76 |
| GitHub | 548, 554 | 409, 416 | 648, 617 | 604, 673 | 185, 184 | 169, 169 | 314, 313 | 177, 178 |
| jsfiddle | 618, 840 | 456, 475 | 765, 881 | 715, 674 | 203, 205 | 176, 177 | 339, 425 | 184, 184 |
| YouTube | 1,117, 1,190 | 787, 803 | 1,128, 1,190 | 1,059, 1,052 | 370, 370 | 310, 311 | 714, 802 | 445, 462 |
| YouTube, then Wikipedia at 25 s (at 75 s) | 366, 386 | 348, 354 | 1,203, 1,197 | 1,152, 1,127 | | | | |
| Speedometer 3.1, at its end | 915, 1,001 | 722, 680 | 999, 1,002 | 780, 708 | | | | |

| | before | after |
|---|---|---|
| Speedometer 3.1's score (each run's own spread ±2.4–2.8) | 13.6, 13.8 | 14.4, 14.0 |
| Video memory at its end (MiB) | 201, 201 | 20, 20 |
| Allocated by an idle YouTube, 35 to 55 s (MiB/s) | 5.2, 5.2 | 3.5, 3.5 |

RSS as each page of a session was left, 19 s each:

| | jsfiddle | GitHub | YouTube | Wikipedia | home | peak |
|---|---|---|---|---|---|---|
| before | 641, 669 | 651, 658 | 1,088, 1,118 | 427, 433 | 418, 425 | 1,524, 1,584 |
| after | 494, 517 | 485, 500 | 919, 1,042 | 405, 434 | 405, 434 | 1,502, 1,388 |

- **The stages add up.** The before column repeats §10. A settled page is about 30 % lower on YouTube, 25 % on GitHub, 25 to 45 % on jsfiddle and 10 % on Wikipedia, and Speedometer ends about 27 % lower (ME19's doing), with no loss of score.
- **The live heap** is 60 MiB lower on YouTube, 27 on jsfiddle and 15 on GitHub, mostly by ME22 to ME25.
- **What did not move:** the peaks of GitHub, of Wikipedia and of the session are within their spread, as a load's peak comes before any collection. The session's end at a light page is the same as before.
- **jsfiddle's busy state** (§10) came once in the two rounds before (9.6 MiB/s, the 840) and not after; a pass thrown out below had it once after (3.9 MiB/s, 589 settled). It is not shown gone.
- **A light page that keeps a heavy one's memory** (§10; not reproduced by ME20) came once in three runs of YouTube to Wikipedia before: 427 MiB counted live, the collection refused, 1,129 at 75 s. In four runs after it did not come.
- **The longest pause** of an aggressive collection after is 119 ms (YouTube's first round, 454 MiB live).

A first pass of two rounds was thrown out for its before half's navigations: that build's toolbar had lost its style sheet (Engineering-Notes, "Measuring memory"), so the clicks missed the address field and no page was left. Its single pages and Speedometer agree with the tables (Speedometer's end 1,029 and 1,055 before, 713 and 713 after; scores 13.9 and 13.9, 14.3 and 14.2).

**Gates,** in a clean worktree of `065ccfd` with the packages of `ae63dc4`: `-t:Test` 541 of 541; `-t:Test262` at 8 threads eager, lazy, promote-at-1, and through the code cache before and after, each eager and lazy: no pass rate dropped in any of the seven; `-t:Sites` GitHub with 0 engine errors; `-t:Wpt` dropped one subtest of its 26 subsets, Tech-Debt W55's, which passes alone in 23 of 25 runs here and in 23 of 25 at `ce1ad69`. `-t:Bench`: every average within 3 % of ME24's where that stage gives one (richards 37.2 ms, splay 126, cdjs 61.0, binarytrees 327). Not every stage had run the code cache passes, though the emitter and `cache/` had changed; they found nothing. Not run on os.net's device (Tech-Debt J55, J56).

### ME26: a page left open is collected again (2026-12-27)

`LeftPageCollector` goes on after its last round (§8's decision). What the process has allocated since (`GC.GetTotalAllocatedBytes`) is looked at every 5 s off the UI thread; at 150 MiB, and at least 30 s after the last round, another starts by the rules of one after a load: one background collection, the aggressive one if at least 48 MiB is free under the cap, and the native heap's trim. `… after a page left open allocated` in the log is this round.

- **When a page counts as idle** is stricter here than after a navigation, as the person may be at it. A page still loading or asking for animation frames holds it back however long, not 30 s. So does, within the last 2 s, any input (a pointer's move and the wheel, which are no activation: the web layer now keeps the last input's time, `PageScripting.LastInput`), more than 30 frames drawn (scrolling, a CSS animation) or more than 40 MiB allocated (a script at work between its frames, as Speedometer's, at hundreds of MiB/s; an idle YouTube allocates 17 MiB in one go every 5 s and draws nothing).
- **Which collection:** each kind was forced on an idle YouTube, one run each. The aggressive one took RSS from 778 to 653 MiB in 41 ms. A background one paused about 2 ms and freed as much, but gave nothing back: 803 before, 797 after, then up to 851 in 15 s. A gen0 or gen1 collection paused 2 to 4 ms and gave nothing back either. So the round stays as it was, and the background collection in it tells what the aggressive one would free.
- **Media:** nothing plays yet (Tech-Debt W28), so there is no playing video to measure. One is to hold the round back even if it draws no frames of the window's.
- **os.net:** no collection is concurrent there, so nothing changes. Not run on the device.

`2a77f39` against this stage, headless, 1280×800, server GC, a fresh profile a run, two runs each, alternated, the machine's heavy jobs held off by the lock but others' work on it (load averages of 1–2 in YouTube's first round, 5–15 after); RSS in MiB:

| YouTube left open | at 60 s | at 90 s | at 180 s | mean, 60 to 180 s | highest, 60 to 180 s |
|---|---|---|---|---|---|
| before | 800, 799 | 953, 949 | 1,043, 1,055 | 985, 993 | 1,043, 1,055 |
| after | 794, 787 | 722, 730 | 688, 688 | 730, 741 | 882, 869 |

| | before | after |
|---|---|---|
| jsfiddle at 90 s | 484, 681 (its busy state) | 479, 469 |
| GitHub at 45 s | 408, 465 | 421, 428 |
| Speedometer 3.1's score (each run's own spread ±1.9–2.1) | 9.81, 10.6 | 9.88, 10.7 |
| Speedometer's RSS at its end | 718, 740 | 797, 684 |
| GitHub drawn, four more runs each (s) | 5.24, 4.50, 4.63, 4.53 | 4.51, 4.45, 4.49, 4.52 |

- **YouTube** is collected about every 48 s, at 71, 119 and 167 s, for pauses of 43 to 62 ms. The longest pause of a run is still the first round's after the load (96–105 ms, the same before). At 60 s nothing has changed yet, as the 150 MiB are not reached.
- **In use it waits:** with the wheel turned about twice a second from 40 to 100 s no round ran, RSS reaching 1,018 MiB; one followed within 4 s of the last turn, to 704 in 67 ms. A test page with a CSS animation and a timer allocating 8 MiB/s got none in its 60 s of animation and one 3 s after it.
- **Speedometer** got none, so its scores differ by nothing of this stage's; they are lower than those of "The second round together" for the load on the machine, both sides alike.
- **A quiet jsfiddle** allocates 0.1 MiB/s and is never due. Its busy state (§10), here once in a run before, draws 53 frames a second and allocates 4 MiB/s: it animates, so it is left alone, and what it regrows (about 200 MiB) stays. What makes it draw is still not known.

**Gates.** On `2a77f39`: `-t:Test` 546 of 546; `-t:Test262` at 8 threads, eager and lazy, at their baselines; `-t:Sites` GitHub with 0 engine errors; `-t:Wpt`, as the web layer's input changed, dropped one subtest of its 26 subsets, `module/evaluation-error-3.html`'s, which passes in a run of its subset and in five alone (Tech-Debt C8); `-t:Bench`, slower than ME27's run of `2a77f39` by up to 16 % with Node up to 17 % slower in the same run: the engine's sources are the same, so that is the machine's load. With ME27 beneath it, `-t:Test` passed 550 of 550 in one of four whole runs; the other three failed on Tech-Debt C6's test, two of them on B6's too, both older and passing alone. Tech-Debt B12 was found on the way.

### ME27: kept code images released after a quiet while (2026-12-27)

`CodeImage` remembers, weakly, the realms that loaded each kept image, and `ReleaseUnused` stops keeping those no living realm has used for a given time; the budget (64 images, 64 MiB) and the lookup of an image still loaded are as before. `KeptCodeImages` (`3-browser/app/…/Native/`) asks for it every 15 s with a minute (§8), on the thread pool, and when any went runs three background full collections a second apart and the C library's trim. It has a loop of its own, not `LeftPageCollector`'s: its collections pause nothing, so they need no idle page to wait for. Where the GC has no concurrent collection the images go with the next one. `--Browser:CollectLeftPages=false` turns it off too; it ends with the browser.

**What a release frees.** Each image is a collectible `AssemblyLoadContext`. Nothing but `CodeImage.Keep` held them once their pages were gone, so letting go of them is enough and nothing calls `Unload`. A session with a warm profile, all 64 images let go by a startup hook 32 s into the home page, one background collection a second (RSS in MiB; "code" is what is resident of `/memfd:doublemapper`, the JIT's code and the loader heaps):

| | before | 1st | 2nd | 3rd | 4th, 5th | code before | code after |
|---|---|---|---|---|---|---|---|
| let go | 437 | 411 | 411 | 394 | 394, 396 | 82 | 47 |
| collected only | 479 | 477 | 477 | 477 | 477, 478 | 122 | 122 |

The memory really goes back to the system, in the first and third collections. What stays, 47 MiB, is not the images': a session with a fresh profile, which loads none, ends at 54 to 58. That also answers Tech-Debt J51, whose heaps "of images no longer kept" are not there any more; its item is closed.

**The five-site session,** jsfiddle, GitHub, YouTube, Wikipedia and home, 19 s each and then left at home, the profile warm (with a fresh one each page opened once only records images and loads none), `2a77f39` against this stage, the order turned in the second round, at load averages of 4–7 from other work on the machine. MiB:

| | RSS at 95 s | 115 | 155 | 215 | code at 95 s | at 215 |
|---|---|---|---|---|---|---|
| before | 386, 458 | 388, 460 | 388, 460 | 388, 461 | 83, 129 | 84, 129 |
| after | 391, 389 | 369, 368 | 358, 354 | 360, 354 | 72, 72 | 47, 47 |

- **28 and 107 MiB less** at the end. The two runs before differ by 73 MiB, 45 of it code, so how much a session keeps varies; after, both end at the same 47 MiB of code. By the code heaps alone the gain is 37 and 82 MiB, about the profile's 80 at the most.
- The images went in three steps in both runs: 45 at 93 s, 13 at 111 and 6 at 144, each site's a minute after its page was collected.

**A page loaded again,** jsfiddle, home for 110 s, jsfiddle, home for 10 s, jsfiddle, one run each: after the minute its 21 images were let go (286 → 235 MiB) and the page loaded from the disk's, 64 hits and no load failure in the run, shown in 1,396 ms against 848 with them kept and 954 at the process's start. Within the minute it is shown as fast as before (604 ms against 660).

**Speedometer 3.1's default run,** two rounds alternated on the same busy machine: 11.3 and 9.28 before, 11.3 and 10.1 after (each run's own spread ±1.7–2.2); RSS at the end 756 and 727 before, 728 and 820 after. No image was let go in either run after, as an iteration takes about 4 s.

Tests: `CodeCacheTests.AKeptImageIsReleasedOnceNoRealmUsesIt` (kept while a realm lives past the time, unloaded after, loaded again) and `KeptCodeImagesTests`. On os.net nothing changes, as the code cache stores nothing there; not run on the device.

**Gates,** the machine shared throughout: `-t:Test` 545 of 545 in the third whole run; the first two failed on Tech-Debt B6, on C6 ("the heap grew 21215 KiB"), and on a storage test that heard another test's `localStorage` keys (now it listens to its own only), all passing three runs alone. `-t:Test262` lazy, and lazy through the code cache before and after: no pass rate dropped. Eager, promote-at-1, and eager through the cache before and after: only Tech-Debt J15's two files timed out at 10 s (`S7.8.5_A2.1_T2.js` in all four, `S7.4_A6.js` in promote-at-1 and after); alone they pass 2 or 3 of their 4 scenarios at `2a77f39` as with this stage. The cache reported no load or store failure. `-t:Sites`: GitHub with 0 engine errors. `-t:Bench` against `2a77f39` run just before it: averages from 3 % faster to 8 % slower, Node's own moving by up to 12 %.

## 10. The second profile (2026-12-26)

A whole-process profile at `ce1ad69` with Blazor Native at `3059804`, after ME1 to ME18 and the speed work since: headless, Release, server GC, a fresh profile per page, `/proc` sampled each second, a heap dump per settled point read with ClrMD, the load average 1–3. The savings below come from forcing the operation in a running process or from counts in a dump; nothing was prototyped.

| Page | Peak RSS | Settled RSS | GC live / committed |
|---|---|---|---|
| about:blank | 137 | 137 | 7 / 10 |
| Wikipedia (`/wiki/HTML`) | 334–345 | 265–268 | 61 / 87 |
| GitHub (`/dotnet/runtime`) | 619–672 | 538–559 | 184 / 313 |
| jsfiddle | 777–883 | 640–852 | 206 / 338 |
| YouTube | 1,189–1,241 | 1,185–1,241 | 370 / 881 |
| Speedometer 3.1, at its end | 1,006–1,059 | 1,004–1,058 | 212 / 430 |

- **Against §9:** the live heaps are at or below the last results, and RSS matches ME18's. A ten-page session peaked at 1,683 MiB against 1,436 (one run, not explained) and ended at 477 against 513.
- **A page left:** YouTube to about:blank 1,189 → 335 MiB with no realm left; `--Browser:TabCycles` back to one realm after every cycle.
- **The GC's settings:** workstation GC saves about 25 % of Speedometer's peak for about 19 % of its score (11.0–11.3 against 13.4–13.9), so server GC stays; a fixed `GCHeapCount` turns off the GC's own adaptation and costs 45–75 % more RSS; conserve-memory, a gen0 cap, an affinity mask and the target TCP moved little.
- **The leads,** as ME19 to ME25 (§7): Blazor Native's `UiRenderer.RetireLive` waits for `Registered == false`, which SVG and canvas images never set, so 5,633 released images were held at Speedometer's end (ME19); `LeftPageCollector` runs before the code cache saves its recordings, and its 300 MiB cap was set for the workstation GC: one forced collection and trim gave back YouTube 400, jsfiddle 170, GitHub 140 MiB, and a light page after YouTube kept about 1,200 (ME20); a quiet YouTube allocates about 5 MiB/s and jsfiddle up to 10, regrowing 200–280 MiB, from LINQ on `EventLoop.OnSameHost` and `getOwnPropertyNames` and from `GridLayout`'s per-pass lists (ME21); never-called functions' records, `DynamicMethod` emit state, closures' fields and the reflection and `ErrorStacks` tables (ME22 to ME25).
- **Not taken now:** the HTTP cache compressed (about 19 MiB after a session), ME9's tier-0 trees (up to 34 MiB on YouTube), and kept code images released after a quiet while (about 80 MiB after a session; taken since, ME27).
