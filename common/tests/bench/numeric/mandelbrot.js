// The Computer Language Benchmarks Game program, adapted by spike SP0: Copyright (c) 2004-2008 Brent Fulgham, 2005-2024
// Isaac Gouy. All rights reserved. BSD-3-Clause: the full notice is in README.md beside this file's folder.
// SP0 benchmark prelude: timing and output without host APIs beyond console.log/print.
var __benchNow = (typeof performance !== "undefined" && performance.now) ? function () { return performance.now(); } : function () { return Date.now(); };
var __benchPrint = (typeof console !== "undefined" && console.log) ? function (s) { console.log(s); } : function (s) { print(s); };
// ---- bench-src/bg/mandelbrot.js
/* The Computer Language Benchmarks Game (BSD-3-Clause, see LICENSE in benchmarksgame)
   https://salsa.debian.org/benchmarksgame-team/benchmarksgame/
   Greg Buchholz's simple C #2 program transliterated by Isaac Gouy.
   Adapted to a self-timed workload: the bitmap is hashed instead of written. */

function mandelbrot(h) {
    const w = h, iter = 50, limit2 = 4.0;
    let bits = 0, bit = 0, hash = 0;
    for (let y = 0; y < h; ++y) {
        for (let x = 0; x < w; ++x) {
            let zr = 0, zi = 0, tr = 0, ti = 0;
            const cr = 2 * x / w - 1.5, ci = 2 * y / h - 1;
            for (let i = 0; i < iter && (tr + ti <= limit2); ++i) {
                zi = 2 * zr * zi + ci;
                zr = tr - ti + cr;
                tr = zr * zr;
                ti = zi * zi;
            }
            bits = (bits << 1) | (tr + ti <= limit2 ? 1 : 0);
            if (++bit === 8 || x === w - 1) {
                if (bit !== 8) bits <<= 8 - w % 8;
                hash = (Math.imul(hash, 31) + (bits & 0xff)) | 0;
                bits = 0; bit = 0;
            }
        }
    }
    return hash;
}

class Benchmark {
    runIteration() {
        this.result = mandelbrot(1000);
    }
    validate() {
        if (this.result !== -590198215) throw new Error("mandelbrot: bad hash " + this.result);
    }
}

// SP0 benchmark driver: first iteration (includes compile) apart, then JetStream-style worst-4 and average.
(function () {
    var iterations = 20;
    var bench = new Benchmark();
    var times = [];
    for (var i = 0; i < iterations; i++) {
        if (Math.random.__resetSeed) Math.random.__resetSeed();
        var t0 = __benchNow();
        bench.runIteration();
        times.push(__benchNow() - t0);
    }
    if (typeof bench.validate === "function") bench.validate(iterations);
    var rest = times.slice(1).sort(function (a, b) { return b - a; });
    var sum = 0;
    for (var j = 0; j < rest.length; j++) sum += rest[j];
    var worst = 0, worstN = Math.min(4, rest.length);
    for (var k = 0; k < worstN; k++) worst += rest[k];
    function r(x) { return Math.round(x * 100) / 100; }
    __benchPrint("BENCH " + JSON.stringify({ name: "mandelbrot", group: "numeric", iterations: iterations,
        firstMs: r(times[0]), worst4Ms: r(worst / worstN), avgMs: r(sum / rest.length), medianMs: r(rest[rest.length >> 1]),
        totalMs: r(sum + times[0]) }));
})();
