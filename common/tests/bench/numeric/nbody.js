// The Computer Language Benchmarks Game program, adapted by spike SP0: Copyright (c) 2004-2008 Brent Fulgham, 2005-2024
// Isaac Gouy. All rights reserved. BSD-3-Clause: the full notice is in README.md beside this file's folder.
// SP0 benchmark prelude: timing and output without host APIs beyond console.log/print.
var __benchNow = (typeof performance !== "undefined" && performance.now) ? function () { return performance.now(); } : function () { return Date.now(); };
var __benchPrint = (typeof console !== "undefined" && console.log) ? function (s) { console.log(s); } : function (s) { print(s); };
// ---- bench-src/bg/nbody.js
/* The Computer Language Benchmarks Game (BSD-3-Clause, see LICENSE in benchmarksgame)
   https://salsa.debian.org/benchmarksgame-team/benchmarksgame/
   contributed by Isaac Gouy, modified by Andrey Filatkin.
   Adapted to a self-timed workload: fixed step count, energy checked. */

const PI = Math.PI;
const SOLAR_MASS = 4 * PI * PI;
const DAYS_PER_YEAR = 365.24;

function Body(x, y, z, vx, vy, vz, mass) {
    this.x = x; this.y = y; this.z = z;
    this.vx = vx; this.vy = vy; this.vz = vz;
    this.mass = mass;
}

function makeBodies() {
    return [
        new Body(0, 0, 0, 0, 0, 0, SOLAR_MASS),
        new Body(4.84143144246472090e+00, -1.16032004402742839e+00, -1.03622044471123109e-01,
            1.66007664274403694e-03 * DAYS_PER_YEAR, 7.69901118419740425e-03 * DAYS_PER_YEAR,
            -6.90460016972063023e-05 * DAYS_PER_YEAR, 9.54791938424326609e-04 * SOLAR_MASS),
        new Body(8.34336671824457987e+00, 4.12479856412430479e+00, -4.03523417114321381e-01,
            -2.76742510726862411e-03 * DAYS_PER_YEAR, 4.99852801234917238e-03 * DAYS_PER_YEAR,
            2.30417297573763929e-05 * DAYS_PER_YEAR, 2.85885980666130812e-04 * SOLAR_MASS),
        new Body(1.28943695621391310e+01, -1.51111514016986312e+01, -2.23307578892655734e-01,
            2.96460137564761618e-03 * DAYS_PER_YEAR, 2.37847173959480950e-03 * DAYS_PER_YEAR,
            -2.96589568540237556e-05 * DAYS_PER_YEAR, 4.36624404335156298e-05 * SOLAR_MASS),
        new Body(1.53796971148509165e+01, -2.59193146099879641e+01, 1.79258772950371181e-01,
            2.68067772490389322e-03 * DAYS_PER_YEAR, 1.62824170038242295e-03 * DAYS_PER_YEAR,
            -9.51592254519715870e-05 * DAYS_PER_YEAR, 5.15138902046611451e-05 * SOLAR_MASS),
    ];
}

function offsetMomentum(bodies) {
    let px = 0, py = 0, pz = 0;
    for (let i = 0; i < bodies.length; i++) {
        const b = bodies[i];
        px += b.vx * b.mass; py += b.vy * b.mass; pz += b.vz * b.mass;
    }
    bodies[0].vx = -px / SOLAR_MASS;
    bodies[0].vy = -py / SOLAR_MASS;
    bodies[0].vz = -pz / SOLAR_MASS;
}

function advance(bodies, dt) {
    const size = bodies.length;
    for (let i = 0; i < size; i++) {
        const bi = bodies[i];
        let vxi = bi.vx, vyi = bi.vy, vzi = bi.vz;
        for (let j = i + 1; j < size; j++) {
            const bj = bodies[j];
            const dx = bi.x - bj.x, dy = bi.y - bj.y, dz = bi.z - bj.z;
            const d2 = dx * dx + dy * dy + dz * dz;
            const mag = dt / (d2 * Math.sqrt(d2));
            const mj = bj.mass;
            vxi -= dx * mj * mag; vyi -= dy * mj * mag; vzi -= dz * mj * mag;
            const mi = bi.mass;
            bj.vx += dx * mi * mag; bj.vy += dy * mi * mag; bj.vz += dz * mi * mag;
        }
        bi.vx = vxi; bi.vy = vyi; bi.vz = vzi;
    }
    for (let i = 0; i < size; i++) {
        const b = bodies[i];
        b.x += dt * b.vx; b.y += dt * b.vy; b.z += dt * b.vz;
    }
}

function energy(bodies) {
    let e = 0;
    for (let i = 0; i < bodies.length; i++) {
        const bi = bodies[i];
        e += 0.5 * bi.mass * (bi.vx * bi.vx + bi.vy * bi.vy + bi.vz * bi.vz);
        for (let j = i + 1; j < bodies.length; j++) {
            const bj = bodies[j];
            const dx = bi.x - bj.x, dy = bi.y - bj.y, dz = bi.z - bj.z;
            e -= (bi.mass * bj.mass) / Math.sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
    return e;
}

class Benchmark {
    runIteration() {
        const bodies = makeBodies();
        offsetMomentum(bodies);
        for (let i = 0; i < 1000000; i++) advance(bodies, 0.01);
        this.result = energy(bodies).toFixed(9);
    }
    validate() {
        if (this.result !== "-0.169086185") throw new Error("nbody: bad energy " + this.result);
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
    __benchPrint("BENCH " + JSON.stringify({ name: "nbody", group: "numeric", iterations: iterations,
        firstMs: r(times[0]), worst4Ms: r(worst / worstN), avgMs: r(sum / rest.length), medianMs: r(rest[rest.length >> 1]),
        totalMs: r(sum + times[0]) }));
})();
