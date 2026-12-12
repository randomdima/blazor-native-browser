# Blazor Native Browser

A web browser built as a Blazor Native app. It loads real pages over HTTPS, shows them with Blazor Native's engine, and runs their JavaScript compiled to IL, with no JavaScript VM: each JS function becomes a .NET method that the runtime's JIT compiles and optimises like any other. It runs on a development machine (Linux, Wayland) and on os.net, from the same assemblies.

It is a project of its own beside Blazor Native (`../blazor-native`), whose engine it consumes as packages, and os.net (`../os.net`), which runs it as an app. This project holds the JavaScript compiler and runtime library, the web APIs, the network layer and the browser app; HTML and CSS are Blazor Native's.

## Docs

- [Browser-Plan.md](Browser-Plan.md): the plan, its options, decisions, stages and open questions.
- [CLAUDE.md](CLAUDE.md): how to work here (stages, gates, rules, where knowledge goes).
- [Tech-Debt.md](Tech-Debt.md): open defects, gaps and cleanups.
- [Engineering-Notes.md](Engineering-Notes.md): gotchas, tools and environment facts.

## Layout

Layers that depend only on those below them, split into feature slices (Browser-Plan §4.5):

| Folder | Holds |
|---|---|
| [1-javascript/](1-javascript/) | The JavaScript engine: the runtime library (`common/`) and the compiler (`compiler/`) |
| `2-web/` (from WP1) | The web platform: event loop, DOM bindings, web APIs, the network layer |
| `3-browser/` (from BR1) | The browser app |
| [common/](common/) | `build/` (the build's targets), `tools/` (the tree check), `tests/` (the unit tests, the test262 runner) |

The docs stay at the root. Host code (tools, tests, runners) sits under a `tools/` or `tests/` folder and builds into `build/host/`; the rest into `build/bin/`.

## Building

What it needs: the .NET 11 SDK (pinned by `global.json`) and git; `Test262` also the network once, to fetch test262.

The build's root is `BlazorNative.Browser.proj`; its targets are in `common/build/`. `BlazorNative.Browser.slnx` beside it lists the projects for the IDE and for the build, so a command names the file: a bare `dotnet build` at the root fails with MSB1011. Package versions are in `Directory.Packages.props`.

| Command | Does |
|---|---|
| `dotnet build BlazorNative.Browser.proj` | Builds every project, in Release (`-c Debug` for Debug). |
| `dotnet build BlazorNative.Browser.proj -t:Test` | Builds, then the tree check (the docs' links, host code apart, the folder, layer and project rules) and `BlazorNative.Browser.Tests`; results in `build/test-results`. |
| `dotnet build BlazorNative.Browser.proj -t:Test262` | Fetches test262 at its pinned commit into `build/deps/test262` (once), runs it through the runner `common/tests/Test262` and writes pass rates per directory and per feature to `build/test262/ENGINE.md`, a summary on stdout. `-p:Test262Filter="language/expressions built-ins/Array"` runs some directories only; `-p:Test262Engine=parse` picks the engine (`parse`, the only one yet: Acornima's parse phase). |
| `dotnet run --file common/tools/tree-check.cs -- --report` | The tree check alone, listing violations without failing. |
| `dotnet clean BlazorNative.Browser.proj` | Deletes `build/`, the fetched test262 with it. |
