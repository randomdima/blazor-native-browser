// The Computer Language Benchmarks Game program, adapted by spike SP0: Copyright (c) 2004-2008 Brent Fulgham, 2005-2024
// Isaac Gouy. All rights reserved. BSD-3-Clause: the full notice is in README.md beside this file's folder.
// SP0 benchmark prelude: timing and output without host APIs beyond console.log/print.
var __benchNow = (typeof performance !== "undefined" && performance.now) ? function () { return performance.now(); } : function () { return Date.now(); };
var __benchPrint = (typeof console !== "undefined" && console.log) ? function (s) { console.log(s); } : function (s) { print(s); };
// ---- bench-src/bg/spectralnorm-f64.js
/* The Computer Language Benchmarks Game (BSD-3-Clause, see LICENSE in benchmarksgame)
   https://salsa.debian.org/benchmarksgame-team/benchmarksgame/
   contributed by Ian Osgood, modified for Node.js by Isaac Gouy.
   Adapted to a self-timed workload over Float64Array (needs typed arrays, JS8). */

function A(i, j) {
    return 1 / ((i + j) * (i + j + 1) / 2 + i + 1);
}

function Au(u, v) {
    const n = u.length;
    for (let i = 0; i < n; ++i) {
        let t = 0;
        for (let j = 0; j < n; ++j) t += A(i, j) * u[j];
        v[i] = t;
    }
}

function Atu(u, v) {
    const n = u.length;
    for (let i = 0; i < n; ++i) {
        let t = 0;
        for (let j = 0; j < n; ++j) t += A(j, i) * u[j];
        v[i] = t;
    }
}

function spectralnorm(n) {
    const u = new Float64Array(n).fill(1), v = new Float64Array(n), w = new Float64Array(n);
    for (let i = 0; i < 10; ++i) {
        Au(u, w); Atu(w, v);
        Au(v, w); Atu(w, u);
    }
    let vv = 0, vBv = 0;
    for (let i = 0; i < n; ++i) { vBv += u[i] * v[i]; vv += v[i] * v[i]; }
    return Math.sqrt(vBv / vv);
}

class Benchmark {
    runIteration() {
        this.result = spectralnorm(1000).toFixed(9);
    }
    validate() {
        if (this.result !== "1.274224148") throw new Error("spectralnorm-f64: bad result " + this.result);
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
    __benchPrint("BENCH " + JSON.stringify({ name: "spectralnorm-f64", group: "numeric", iterations: iterations,
        firstMs: r(times[0]), worst4Ms: r(worst / worstN), avgMs: r(sum / rest.length), medianMs: r(rest[rest.length >> 1]),
        totalMs: r(sum + times[0]) }));
})();
