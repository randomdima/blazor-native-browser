# JavaScript benchmarks

SP0's benchmark set (Browser-Plan §6), as SP0 assembled it: each file is one self-contained, self-timed classic script that validates its own result (a wrong answer throws) and prints one line, `BENCH {"name", "group", "iterations", "firstMs", "worst4Ms", "avgMs", "medianMs", "totalMs"}`. `firstMs` is the first iteration, compile included; `avgMs` and `worst4Ms` are JetStream's metrics over the rest. A file needs only `console.log` or `print`, and `performance.now` or `Date.now`.

`JsBench/` beside them runs them through the engine and through Node (README.md, Building). Each group's `bench.json` gives a file's source, licence, size, and `minStage`: the first plan stage whose features it needs. The 11 JS1 files are nbody, spectralnorm, fannkuch, mandelbrot, navier-stokes and crypto (numeric), richards, splay, hash-map, cdjs and binarytrees (objects); the rest join at JS3, JS5, JS7 and JS8.

Test data, never shipped. Licences, checked at SP0 against OS-Plan §5.4, each file keeping its own notice:

| Files | Source | Licence |
|---|---|---|
| nbody, spectralnorm, spectralnorm-f64 (SP0's Float64Array variant), fannkuch, mandelbrot, binarytrees, regexredux | The Computer Language Benchmarks Game | BSD-3-Clause, below |
| navier-stokes, crypto, richards, splay, raytrace, earley-boyer, regexp-octane | Octane, as JetStream ships it | BSD-3-Clause (the V8 authors); navier-stokes also MIT (Oliver Hunt), crypto's jsbn MIT-style (Tom Wu), splay also BSD-2 (Apple); raytrace and earley-boyer under Octane's repository licence |
| hash-map | JetStream (a port of Apache Harmony's HashMap) | Apache-2.0 |
| cdjs | JetStream | BSD-3-Clause (Purdue University) and BSD-2-Clause (Apple) |
| air, basic | ARES-6 | BSD-2-Clause (Apple) |
| unipoker, offline-assembler | RexBench | BSD-2-Clause (Apple) |
| acorn-wtb | web-tooling-benchmark as JetStream bundles it | BSD-3-Clause; acorn MIT; payloads (jQuery, Backbone, lodash, Vue, …) MIT, one BSD-2 |

The Benchmarks Game's notice, for the files from it:

> Copyright © 2004-2008 Brent Fulgham, 2005-2024 Isaac Gouy
> All rights reserved.
>
> Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:
>
> 1. Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
> 2. Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
> 3. Neither the name "The Computer Language Benchmarks Game" nor the name "The Benchmarks Game" nor the name "The Computer Language Shootout Benchmarks" nor the names of its contributors may be used to endorse or promote products derived from this software without specific prior written permission.
>
> THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
