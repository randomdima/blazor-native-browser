// The Computer Language Benchmarks Game program, adapted by spike SP0: Copyright (c) 2004-2008 Brent Fulgham, 2005-2024
// Isaac Gouy. All rights reserved. BSD-3-Clause: the full notice is in README.md beside this file's folder.
// SP0 benchmark prelude: timing and output without host APIs beyond console.log/print.
var __benchNow = (typeof performance !== "undefined" && performance.now) ? function () { return performance.now(); } : function () { return Date.now(); };
var __benchPrint = (typeof console !== "undefined" && console.log) ? function (s) { console.log(s); } : function (s) { print(s); };
// ---- bench-src/bg/binarytrees.js
/* The Computer Language Benchmarks Game (BSD-3-Clause, see LICENSE in benchmarksgame)
   https://salsa.debian.org/benchmarksgame-team/benchmarksgame/
   contributed by Andrey Filatkin (Node.js #6).
   Adapted to a self-timed workload: single thread, depth fixed. Allocation and GC bound. */

function checksum(node) {
    if (!node.left) return 1;
    return 1 + checksum(node.left) + checksum(node.right);
}

function createTree(depth) {
    return depth-- > 0
        ? { left: createTree(depth), right: createTree(depth) }
        : { left: null, right: null };
}

function binarytrees(maxDepth) {
    let out = "stretch " + checksum(createTree(maxDepth + 1));
    const longLived = createTree(maxDepth);
    for (let depth = 4; depth <= maxDepth; depth += 2) {
        const iterations = 1 << (maxDepth - depth + 4);
        let check = 0;
        for (let i = 0; i < iterations; i++) check += checksum(createTree(depth));
        out += " " + iterations + "x" + depth + "=" + check;
    }
    return out + " long " + checksum(longLived);
}

class Benchmark {
    runIteration() {
        this.result = binarytrees(16);
    }
    validate() {
        if (this.result !== "stretch 262143 65536x4=2031616 16384x6=2080768 4096x8=2093056 1024x10=2096128 256x12=2096896 64x14=2097088 16x16=2097136 long 131071") throw new Error("binarytrees: bad result " + this.result);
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
    __benchPrint("BENCH " + JSON.stringify({ name: "binarytrees", group: "objects", iterations: iterations,
        firstMs: r(times[0]), worst4Ms: r(worst / worstN), avgMs: r(sum / rest.length), medianMs: r(rest[rest.length >> 1]),
        totalMs: r(sum + times[0]) }));
})();
