# Blazor Native Browser — working here

Instructions for agents and contributors. What the project is: [README.md](README.md). The plan, its stages and decisions: [Browser-Plan.md](Browser-Plan.md).

## Knowledge lives in the repository

Put what you learn where the next person will look, not in an agent's private memory:

| What | Where |
|---|---|
| A design choice, rule or decision | the section of [Browser-Plan.md](Browser-Plan.md) it belongs to; an open one in its §8 until taken |
| A spike's findings, a stage's result and measurements | the plan, beside the stage (spike findings are recorded before the stages they unblock start) |
| A defect, gap or cleanup | [Tech-Debt.md](Tech-Debt.md), under its rules |
| A gotcha, tool, debugging switch or environment fact | [Engineering-Notes.md](Engineering-Notes.md) |
| What the browser needs from Blazor Native or os.net | the plan's §4.2 and §4.3 here; the work itself is planned and recorded in that project |
| How to work here | this file |

Update the doc in the same commit as the change that taught it. A doc that has gone stale is fixed when found. Docs are cited by name and ID (`Browser-Plan JS3`, `Tech-Debt J4`), so names and IDs are stable.

The project-wide docs sit at the root (Browser-Plan §4.5); a doc about one layer goes beside it, and a plan that spans layers in `docs/`. The root holds at most 15 files, so new target-site plans (a site taken from "shows" to "works", as [Jsfiddle-Plan.md](sites/Jsfiddle-Plan.md) did) go in `sites/`. A move is a renames-only commit first, then the link fixes.

## How work is done

- **By stages.** The plan's stages: spikes SP0–SP4, then B0, JS1–JS9, WP1–WP5, NET1, NET0 (done in os.net) and NET2, BR0–BR3 (Browser-Plan §7); the target-site plans' stages in `sites/`, and the memory plan's, ME0–ME18 ([Memory-Plan.md](docs/Memory-Plan.md)). Commit on `master` after each completed stage, once its gate is green, without waiting to be asked. The commit body says in full prose what was done and what was found. `.claude/` and `.tmp/` are never committed.
- **Spikes are throwaway.** A spike's code lives in `.tmp/`; what it found goes into the plan, with the decision it was run for.
- **Temporary files** go in `.tmp/` (ignored). Anything worth keeping becomes a build target or a tool in its slice.
- **The build** is `BlazorNative.Browser.proj` (targets in `common/build/`; README.md, Building): `dotnet build BlazorNative.Browser.proj -t:TARGET`. Name the file: `BlazorNative.Browser.slnx` beside it makes a bare `dotnet build` fail with MSB1011. Package versions only in `Directory.Packages.props`, each checked against the licence rule first.
- **Gates.** Before a commit:
  - always `dotnet build BlazorNative.Browser.proj -t:Test`: the build, the tree check (the docs' links, host code apart, the folder, layer and project rules), `BlazorNative.Browser.Tests`;
  - the web platform's scripting or DOM bindings (`2-web/scripting`, `2-web/common`) or the WPT runner changed: `-t:Wpt` too. It fails when a subtest that passed in a subset's stored baseline (`common/tests/Wpt/baselines/`) does not; a run that only gains is recorded with `-p:WptAccept=true` in the same commit;
  - the compiler, the runtime or the test262 runner changed: `-t:Test262` too. It fails when a directory's or feature's pass rate drops below the stored baseline (`common/tests/test262-baselines/eager/`); a run that only improves is recorded with `-p:Test262Accept=true` in the same commit;
  - the compiler or the runtime changed: also `-t:Test262 -p:Test262Lazy=true` (the lazy pre-parse pages use, against its own baselines in `common/tests/test262-baselines/lazy/`; the default pass is eager, Browser-Plan §6), `-t:Test262 -p:Test262PromoteAt=1` (the engine tiers promoting at every first call, against the same baselines) and `-t:Sites` (GitHub loaded headless, failing on any engine error the page logs as `Uncaught (browser)`; it needs the network);
  - the code cache changed (`1-javascript/compiler/…/cache/`): also `-t:Test262 -p:Test262CodeCache=before` and `=after` (every script and module through the cache, against the same baselines), each again with `-p:Test262Lazy=true` (the fallback then meets unparsed functions, as on pages: Tech-Debt J27's faults were there), and the app tests (`AppTests.TodoMvcVueAddsAndTogglesItems` runs a bundle through the disk cache in two processes);
  - a change meant to make the engine faster: `-t:Bench`, its numbers against Node in the commit body (Engineering-Notes, "Benchmarks": the machine is shared, so compare within one session).

  Conformance only moves forward: a stage's test262 and web-platform-tests pass rates are reported per feature and never allowed to drop (Browser-Plan §6).
- **Layout follows Blazor Native's** (its [Structure-Plan.md](../blazor-native/common/Structure-Plan.md) §1–§3): layers `1-javascript` → `2-web` → `3-browser` (Browser-Plan §4.5), a project referencing only its own layer and those below, within its layer only its own slice or the layer's `common/`; at most 6 subfolders and 15 files per folder, code only in leaf folders; each project in a folder named for it; host code (tools, generators, harnesses, runners) under a `tools/` or `tests/` folder, never beside shipped code, building into `build/host/`. `common/tools/tree-check.cs`, run by `Test`, enforces these. A new file goes in the slice of its feature, in the lowest layer that can hold it; unit tests in `common/tests/BlazorNative.Browser.Tests`, in a folder per layer and slice or tool.
- **Tools are C#, not Python.** A single-file tool is a file-based program with no project (`#!/usr/bin/env -S dotnet run --file`); a project only for code that spans files or is shared. Build glue is MSBuild targets and C# tasks, not shell scripts. A file-based program that emits code needs `#:property PublishAot=false` (Engineering-Notes, "Build").
- **Measured against references.** JavaScript against Node (V8) on the same machine, pages and DOM-heavy code against Chromium; the numbers decide where the compiler's work goes (Browser-Plan §2, §6).

## Direction (the user's decisions, Browser-Plan §1.1)

- **JavaScript is compiled to IL, never interpreted.** There is no JS VM: each JS function becomes a .NET method (a `DynamicMethod`), JS objects are .NET objects on the .NET GC, built-ins are a C# library. Interpreters (Jint's evaluator, QuickJS through wasm) were considered and rejected; do not propose one, nor an interpreter tier.
- **Machine-level optimisation is the JIT's job** (RyuJIT, with tiering and PGO). The compiler's job is IL the JIT can optimise well: typed where types are proven, cheap guards with a generic path where they are only likely, no deoptimisation (Browser-Plan §4.1).
- **HTML and CSS belong to Blazor Native.** The spec HTML parser, web-compatible CSS, the asynchronous resource port and the DOM surface the bindings need are Blazor Native's work, asked for in Browser-Plan §4.2 and planned there. Nothing here parses HTML, styles or lays out.
- **Security is deferred,** not dropped: same-origin policy, CORS, sandboxing, site isolation and the trust of web content are out of scope for now (Browser-Plan §5). Nothing here may make them impossible later; origins are tracked on every document, request and storage area from the start, even while nothing checks them.
- **Legacy features stay** where real pages use them, on slow paths behind guards; features are not dropped to gain speed.
- **The JavaScript target is ES2025** (Browser-Plan §2): nothing newer, built-in or syntax; test262 features beyond it are listed in `common/tests/test262-subsets/excluded-features.txt`.
- **Target .NET 11 and use its latest features; prefer runtime and BCL facilities over our own** (Browser-Plan §1.1): what the runtime or BCL provides replaces our own code where it is as fast or faster; a workaround for an older runtime goes once it is no longer needed.
- **Quality-of-life and situational items are low priority** (the user, 2026-12-13): a gap that only some pages or users meet, or that only improves comfort, is filed in Tech-Debt and not built now; a stage's work goes to what its gate and the target sites need.

## Relations to the other projects

- **Blazor Native is consumed as packages** (`../blazor-native`, its `Pack` target), never by project reference. Engine work happens there, under its own instructions; a need found here goes into Browser-Plan §4.2 and is handed over, not patched around.
- **os.net runs the browser as an app** from an image definition (os.net Build-Plan M17), like other Blazor Native apps. What the browser needs from os.net (`DynamicMethod` completed, TLS, Brotli, a correct wall clock) is listed in Browser-Plan §4.3 and planned and done in os.net. The development machine (Linux, Wayland) has all of it, so work here is not blocked on it.
- **Everything is portable .NET** (os.net OS-Plan §3.14): nothing above Blazor Native's platform layer names os.net, and the same assemblies run on the development machine and on os.net. No NativeAOT build: it cannot run dynamic code.
- **Verified on target.** Code is done only once it has run where it is meant to: from NET0 on, every stage's gate runs on the device through `osnet-remote` as well as on the development machine (Browser-Plan §6). Until then its Tech-Debt item says "never run" and what was checked instead.

## Licences

The rule is os.net's (OS-Plan §5.4): a dependency or ported code must be under an open-source licence with no further conditions. Permissive licences (MIT, BSD, Apache-2.0, zlib, Unicode, OFL for fonts) may be ported or vendored, with notices; copyleft code (MPL, LGPL) is read, never copied; GPL never. Packages that need a licence key, a registration, a revenue tier or a commercial licence beside a conditional open-source one are not used. Check a package, its build targets and any data set (test suites, Web IDL, root certificates) before adopting or even spiking it, and record the verdict in the plan.
