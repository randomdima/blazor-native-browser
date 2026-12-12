// The Computer Language Benchmarks Game program, adapted by spike SP0: Copyright (c) 2004-2008 Brent Fulgham, 2005-2024
// Isaac Gouy. All rights reserved. BSD-3-Clause: the full notice is in README.md beside this file's folder.
// SP0 benchmark prelude: timing and output without host APIs beyond console.log/print.
var __benchNow = (typeof performance !== "undefined" && performance.now) ? function () { return performance.now(); } : function () { return Date.now(); };
var __benchPrint = (typeof console !== "undefined" && console.log) ? function (s) { console.log(s); } : function (s) { print(s); };
// ---- bench-src/bg/fannkuch.js
/* The Computer Language Benchmarks Game (BSD-3-Clause, see LICENSE in benchmarksgame)
   https://salsa.debian.org/benchmarksgame-team/benchmarksgame/
   contributed by Andrey Filatkin, based on Go source code by Oleg Mazurov.
   Adapted to a self-timed workload: single thread, n fixed. */

function fannkuch(n) {
    const fact = [1];
    for (let i = 1; i <= n; i++) fact[i] = fact[i - 1] * i;
    const p = [], pp = [], count = [];
    for (let i = 0; i < n; i++) { p[i] = i; pp[i] = 0; count[i] = 0; }

    let maxFlips = 0, checkSum = 0;
    const idxMax = fact[n];
    for (let idx = 0, sign = true; ; sign = !sign) {
        let first = p[0];
        if (first !== 0) {
            let flips = 1;
            if (p[first] !== 0) {
                for (let j = 1; j < n; j++) pp[j] = p[j];
                let p0 = first;
                while (true) {
                    flips++;
                    let i = 1, j = p0 - 1;
                    while (i < j) { const t = pp[i]; pp[i] = pp[j]; pp[j] = t; i++; j--; }
                    const t = pp[p0];
                    pp[p0] = p0;
                    p0 = t;
                    if (pp[p0] === 0) break;
                }
            }
            if (maxFlips < flips) maxFlips = flips;
            checkSum += sign ? flips : -flips;
        }
        if (++idx === idxMax) break;
        if (sign) {
            p[0] = p[1]; p[1] = first;
        } else {
            const t = p[1]; p[1] = p[2]; p[2] = t;
            for (let k = 2; ; k++) {
                count[k]++;
                if (count[k] <= k) break;
                count[k] = 0;
                for (let j = 0; j <= k; j++) p[j] = p[j + 1];
                p[k + 1] = first;
                first = p[0];
            }
        }
    }
    return checkSum + ":" + maxFlips;
}

class Benchmark {
    runIteration() {
        this.result = fannkuch(10);
    }
    validate() {
        if (this.result !== "73196:38") throw new Error("fannkuch: bad result " + this.result);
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
    __benchPrint("BENCH " + JSON.stringify({ name: "fannkuch", group: "numeric", iterations: iterations,
        firstMs: r(times[0]), worst4Ms: r(worst / worstN), avgMs: r(sum / rest.length), medianMs: r(rest[rest.length >> 1]),
        totalMs: r(sum + times[0]) }));
})();
