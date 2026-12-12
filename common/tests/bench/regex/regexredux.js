// The Computer Language Benchmarks Game program, adapted by spike SP0: Copyright (c) 2004-2008 Brent Fulgham, 2005-2024
// Isaac Gouy. All rights reserved. BSD-3-Clause: the full notice is in README.md beside this file's folder.
// SP0 benchmark prelude: timing and output without host APIs beyond console.log/print.
var __benchNow = (typeof performance !== "undefined" && performance.now) ? function () { return performance.now(); } : function () { return Date.now(); };
var __benchPrint = (typeof console !== "undefined" && console.log) ? function (s) { console.log(s); } : function (s) { print(s); };
// ---- bench-src/bg/regexredux.js
/* The Computer Language Benchmarks Game (BSD-3-Clause, see LICENSE in benchmarksgame)
   https://salsa.debian.org/benchmarksgame-team/benchmarksgame/
   regex-redux: contributed by Jesse Millikan, Matthew Wilson, Roman Pletnev, Josh Goldfoot, Andrey Filatkin.
   fasta (input generator): contributed by Ian Osgood.
   Adapted to a self-timed workload: input generated in memory (fasta n=250000), single thread. */

function makeFasta(n) {
    let last = 42;
    const A = 3877, C = 29573, M = 139968;
    const rand = () => (last = (last * A + C) % M) / M;
    const ALU =
        "GGCCGGGCGCGGTGGCTCACGCCTGTAATCCCAGCACTTTGG" +
        "GAGGCCGAGGCGGGCGGATCACCTGAGGTCAGGAGTTCGAGA" +
        "CCAGCCTGGCCAACATGGTGAAACCCCGTCTCTACTAAAAAT" +
        "ACAAAAATTAGCCGGGCGTGGTGGCGCGCGCCTGTAATCCCA" +
        "GCTACTCGGGAGGCTGAGGCAGGAGAATCGCTTGAACCCGGG" +
        "AGGCGGAGGTTGCAGTGAGCCGAGATCGCGCCACTGCACTCC" +
        "AGCCTGGGCGACAGAGCGAGACTCCGTCTCAAAAA";
    const IUB = [["a", 0.27], ["c", 0.12], ["g", 0.12], ["t", 0.27], ["B", 0.02], ["D", 0.02], ["H", 0.02],
        ["K", 0.02], ["M", 0.02], ["N", 0.02], ["R", 0.02], ["S", 0.02], ["V", 0.02], ["W", 0.02], ["Y", 0.02]];
    const HomoSap = [["a", 0.3029549426680], ["c", 0.1979883004921], ["g", 0.1975473066391], ["t", 0.3015094502008]];
    const out = [];
    function repeat(n, seq) {
        let seqi = 0, len = 60;
        while (n > 0) {
            if (n < len) len = n;
            if (seqi + len < seq.length) { out.push(seq.substring(seqi, seqi + len)); seqi += len; }
            else { const s = seq.substring(seqi); seqi = len - s.length; out.push(s + seq.substring(0, seqi)); }
            n -= len;
        }
    }
    function random(n, table) {
        let acc = 0;
        const cum = table.map(([c, p]) => [c, acc += p]);
        while (n > 0) {
            const len = n < 60 ? n : 60;
            let line = "";
            for (let i = 0; i < len; i++) {
                const r = rand();
                for (let k = 0; k < cum.length; k++) if (r < cum[k][1]) { line += cum[k][0]; break; }
            }
            out.push(line);
            n -= len;
        }
    }
    out.push(">ONE Homo sapiens alu"); repeat(2 * n, ALU);
    out.push(">TWO IUB ambiguity codes"); random(3 * n, IUB);
    out.push(">THREE Homo sapiens frequency"); random(5 * n, HomoSap);
    return out.join("\n") + "\n";
}

const REGEXREDUX_INPUT = makeFasta(250000);

function regexredux(input) {
    const regExps = [
        /agggtaaa|tttaccct/ig,
        /[cgt]gggtaaa|tttaccc[acg]/ig,
        /a[act]ggtaaa|tttacc[agt]t/ig,
        /ag[act]gtaaa|tttac[agt]ct/ig,
        /agg[act]taaa|ttta[agt]cct/ig,
        /aggg[acg]aaa|ttt[cgt]ccct/ig,
        /agggt[cgt]aa|tt[acg]accct/ig,
        /agggta[cgt]a|t[acg]taccct/ig,
        /agggtaa[cgt]|[acg]ttaccct/ig,
    ];
    const data = input.replace(/^>.*\n|\n/mg, "");
    const counts = regExps.map(re => { const m = data.match(re); return m ? m.length : 0; });
    const endLen = data
        .replace(/tHa[Nt]/g, "<4>")
        .replace(/aND|caN|Ha[DS]|WaS/g, "<3>")
        .replace(/a[NSt]|BY/g, "<2>")
        .replace(/<[^>]*>/g, "|")
        .replace(/\|[^|][^|]*\|/g, "-")
        .length;
    return counts.join(",") + " " + input.length + " " + data.length + " " + endLen;
}

class Benchmark {
    runIteration() {
        this.result = regexredux(REGEXREDUX_INPUT);
    }
    validate() {
        if (this.result !== "18,63,211,145,273,77,72,79,110 2541745 2500000 1369394") throw new Error("regexredux: bad result " + this.result);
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
    __benchPrint("BENCH " + JSON.stringify({ name: "regexredux", group: "regex", iterations: iterations,
        firstMs: r(times[0]), worst4Ms: r(worst / worstN), avgMs: r(sum / rest.length), medianMs: r(rest[rest.length >> 1]),
        totalMs: r(sum + times[0]) }));
})();
