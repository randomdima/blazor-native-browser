# Blazor Native Browser

A web browser built as a Blazor Native app. It loads real pages over HTTPS, shows them with Blazor Native's engine, and runs their JavaScript compiled to IL, with no JavaScript VM: each JS function becomes a .NET method that the runtime's JIT compiles and optimises like any other. It runs on a development machine (Linux, Wayland) and on os.net, from the same assemblies.

It is a project of its own beside Blazor Native (`../blazor-native`), whose engine it consumes as packages, and os.net (`../os.net`), which runs it as an app. This project holds the JavaScript compiler and runtime library, the web APIs, the network layer and the browser app; HTML and CSS are Blazor Native's.

## Docs

- [Browser-Plan.md](Browser-Plan.md): the plan, its options, decisions, stages and open questions.
- [CLAUDE.md](CLAUDE.md): how to work here (stages, gates, rules, where knowledge goes).
- [Tech-Debt.md](Tech-Debt.md): open defects, gaps and cleanups.
- [Engineering-Notes.md](Engineering-Notes.md): gotchas, tools and environment facts.

## Building

None yet: the build, its layout and its test project come with stage B0's code part (Browser-Plan §7).
