# 1-javascript — the JavaScript engine

JavaScript compiled to IL: the compiler and the runtime library it emits calls into. Portable .NET, depending on nothing of this repository; the web platform (`2-web`) and the browser app (`3-browser`) build on it (layers: [Browser-Plan.md](../Browser-Plan.md) §4.5).

| Slice | Holds |
| --- | --- |
| [common/](common/) | `BlazorNative.Browser.JavaScript.Runtime`: values, objects, built-ins (§3.4); the layer's base assembly. `BlazorNative.Browser.JavaScript.RegExp`: the regular expression engine, ECMAScript patterns translated to .NET `Regex` (§3.6), plain .NET under the runtime's RegExp; `tools/ucd-tables.cs`, the generator of its Unicode tables |
| [compiler/](compiler/) | `BlazorNative.Browser.JavaScript.Compiler`: Acornima's tree to IL, one `DynamicMethod` per function (§3.2, §3.3, §4.1) |

From JS1: strict-mode ES5 with `let`/`const`, arrows, template literals and classes, compiled at each function's first call over SP1's design (a 16-byte struct value, preset object layouts with shapes and inline caches, direct calls to known callees, delegates otherwise). Their conformance is measured by `common/tests/Test262` (README.md, Building).

| Folder | Holds |
| --- | --- |
| `common/…Runtime/values/` | `JsValue`, symbols, conversions, the exception crossing .NET frames |
| `common/…Runtime/objects/` | shapes, preset layouts, ordinary and exotic objects (arrays, wrappers) |
| `common/…Runtime/functions/` | function objects: built-in, bound, compiled (`ScriptFunction`, `FunctionCode`) |
| `common/…Runtime/operations/` | what compiled code calls (`Op`: inline caches, operators, calls, classes, globals) |
| `common/…Runtime/realm/` | the realm and its intrinsics, the job queue, modules (records, the host's `IModuleLoader`, namespaces) |
| `common/…Runtime/builtins/` | the ECMAScript built-ins by area: `core/` (Object, Function, Symbol, Error, Reflect, Proxy, the globals), `indexed/` (Array; the typed arrays, their ArrayBuffer and SharedArrayBuffer, DataView, Atomics), `text/` (String, JSON, RegExp, Intl), `numbers/` (Number, BigInt, Math, Date), `collections/` (Map, Set, WeakMap, WeakSet), `control/` (iterators; from JS3 generators, Promise, async) |
| `common/…RegExp/` | `pattern/` (the pattern parser, the validator of every pattern: the tree, its sets final), `emit/` (the tree as a .NET pattern), `matching/` (`RegExpProgram`: the shared, tiered matcher; exact case-insensitive backreferences), `unicode/` (the generated tables, loaded at first use) |
| `compiler/…Compiler/api/` | `ScriptCompiler` (compile, evaluate, install on a realm), a script's compilation unit, the code cache's seam (`ICodeCache` and the engine's memory and disk caches) |
| `compiler/…Compiler/parsing/` | the lazy pre-parse over Acornima's tokenizer, skeletons |
| `compiler/…Compiler/analysis/` | scopes and bindings, captures, TDZ, the numeric-local inference |
| `compiler/…Compiler/emit/` | IL emission, one `DynamicMethod` per function (a tier-0 method first) |
| `compiler/…Compiler/cache/` | the code cache (Browser-Plan JS9): recording a script's image as it compiles, its constants' table, loading it on a repeat visit and the fallback for what it lacks |
