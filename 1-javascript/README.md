# 1-javascript — the JavaScript engine

JavaScript compiled to IL: the compiler and the runtime library it emits calls into. Portable .NET, depending on nothing of this repository; the web platform (`2-web`) and the browser app (`3-browser`) build on it (layers: [Browser-Plan.md](../Browser-Plan.md) §4.5).

| Slice | Holds |
| --- | --- |
| [common/](common/) | `BlazorNative.Browser.JavaScript.Runtime`: values, objects, built-ins (§3.4); the layer's base assembly |
| [compiler/](compiler/) | `BlazorNative.Browser.JavaScript.Compiler`: Acornima's tree to IL, one `DynamicMethod` per function (§3.2, §3.3, §4.1) |

Both are empty until spike SP1 decides the value representation, the call convention and the object layouts (Browser-Plan §7, §8). Their conformance is measured by `common/tests/Test262` (README.md, Building).
