using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>Scripts compiled and run, eagerly and with the lazy pre-parse, each must give the same result; async code
/// in the order V8 runs it.</summary>
public class CompilerTests
{
    static string Run(string source, bool lazy)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var result = ScriptCompiler.Evaluate(realm, source, new CompileOptions { Lazy = lazy });
        return Conversions.ToDisplayString(result);
    }

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("'a' + 1 + 2", "a12")]
    [InlineData("function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); } fib(20)", "6765")]
    // Unmapped arguments objects, the later ones of a count taking the shape the first reached (W46's second step).
    [InlineData("'use strict'; function f() { var a = arguments; a[0] = 9; return [a.length, a[0], a[1], [...a].join('-'), Object.keys(a).join(), typeof Object.getOwnPropertyDescriptor(a, 'callee').get].join('|'); } [f(1, 2), f(3, 4), f(), f()].join(';')", "2|9|2|9-2|0,1|function;2|9|4|9-4|0,1|function;0|9|||0|function;0|9|||0|function")]
    // Calls with four to six arguments in registers, to callees of every signature (W46's second step).
    [InlineData("function f(a, b, c, d) { return a + b + c + d; } function g() { return arguments.length; } function h(...r) { return r.length; } function k(a, b) { return a + b; } var o = { m(a, b, c, d, e) { return e; } }; var p = { f }; [f(1, 2, 3, 4), g(1, 2, 3, 4, 5), h(1, 2, 3, 4, 5, 6), k(1, 2, 3, 4), Math.max(1, 9, 3, 4, 5), o.m(1, 2, 3, 4, 5), f.bind(null, 1)(2, 3, 4, 5, 6), g(1, 2, 3, 4, 5, 6, 7), p.f(1, 2, 3, 4, 5), h(...[1, 2], 3, 4)].join()", "10,5,6,3,9,5,10,7,10,4")]
    [InlineData("var fs = []; for (let i = 0; i < 3; i++) fs.push(() => i); fs.map(f => f()).join()", "0,1,2")]
    [InlineData("class A { #x = 2; get x() { return this.#x; } } class B extends A { constructor() { super(); this.y = 3; } } new B().x * new B().y", "6")]
    [InlineData("var o = { a: 1, get b() { return this.a + 1; } }; o.b + Object.keys(o).length", "4")]
    [InlineData("function f() { try { return 1; } finally { return 2; } } f()", "2")]
    [InlineData("var s = 0; outer: for (var i = 0; i < 5; i++) { for (var j = 0; j < 5; j++) { if (j == 2) continue outer; if (i == 3) break outer; s += j; } } s", "3")]
    [InlineData("`x${1 + 1}y`", "x2y")]
    [InlineData("var r = ''; for (var k in { a: 1, b: 2 }) r += k; for (var v of [3, 4]) r += v; r", "ab34")]
    // for-in's keys cached per shape and chain (W46): each case runs a loop twice or more over objects of one shape, a
    // change between or during the loops.
    [InlineData("function ks(o) { var r = []; for (var k in o) { r.push(k); if (k === 'a') delete o.c; } return r.join(); } ks({ a: 1, b: 2, c: 3 }) + '|' + ks({ a: 1, b: 2, c: 3 })", "a,b|a,b")]
    [InlineData("var p = { x: 1 }; function C() { this.a = 1; } C.prototype = p; function ks(o) { var r = ''; for (var k in o) r += k; return r; } var s = ks(new C()); p.y = 2; s += '|' + ks(new C()); delete p.x; s += '|' + ks(new C()); Object.defineProperty(p, 'y', { enumerable: false }); s + '|' + ks(new C())", "ax|axy|ay|a")]
    [InlineData("var p = { x: 1, y: 2 }; function ks(o) { var r = ''; for (var k in o) r += k; return r; } var o = Object.create(p); o.z = 3; Object.defineProperty(o, 'x', { value: 0, enumerable: false }); var q = Object.create(p); q.z = 3; ks(q) + '|' + ks(o) + '|' + ks(q)", "zxy|zy|zxy")]
    [InlineData("var a = { m: 1 }, b = { n: 2 }; function ks(o) { var r = ''; for (var k in o) r += k; return r; } var p = Object.create(a); var o = Object.create(p); o.z = 1; var s = ks(o); Object.setPrototypeOf(p, b); s + '|' + ks(o)", "zm|zn")]
    [InlineData("function ks(o) { var r = ''; for (var k in o) r += k; return r; } var o = { b: 1, 2: 1, a: 1, 1: 1 }; var s = ks(o) + Object.keys(o).join(); Object.defineProperty(o, 'a', { enumerable: false }); s + '|' + ks(o) + Object.keys(o).join() + '|' + ks({ b: 1, 2: 1, a: 1, 1: 1 })", "12ba1,2,b,a|12b1,2,b|12ba")]
    [InlineData("function ks(o) { var r = ''; for (var k in o) { r += k; o.added = 1; } return r; } ks({ a: 1 }) + '|' + ks({ a: 1 })", "a|a")]
    // Object.assign over a source's cached keys, checked again once a getter changed the source (W46).
    [InlineData("var mk = () => ({ a: 1, get b() { delete this.c; return 2; }, c: 3 }); var t = Object.assign({}, mk()); var u = Object.assign({}, mk()); Object.keys(t).join() + '|' + Object.keys(u).join() + '|' + Object.keys(Object.assign({}, { x: 1, y: 2 }, { y: 3, z: 4 })).join()", "a,b|a,b|x,y,z")]
    [InlineData("var s = Symbol('k'); var o = { a: 1, [s]: 2 }; var t = Object.assign({}, o); var t2 = Object.assign({}, o); t2[s] + Object.keys(t2).join()", "2a")]
    // Bound functions passing arguments on without an array for none or one bound argument (W46).
    [InlineData("function f(a, b, c) { return [this.k, a, b, c].join('-'); } var o = { k: 'o' }; var g = f.bind(o), h = f.bind(o, 1), q = f.bind(o, 1, 2); [g(), g(1), g(1, 2), g(1, 2, 3), h(), h(2), h(2, 3), q(), q(3)].join('|')", "o---|o-1--|o-1-2-|o-1-2-3|o-1--|o-1-2-|o-1-2-3|o-1-2-|o-1-2-3")]
    // A closure's own properties stored at once from its code's learnt shapes (W46).
    [InlineData("function mk() { return function f(a, b) {}; } var a = mk(), b = mk(); b.prototype.x = 1; [Object.getOwnPropertyNames(b).join(), b.prototype.constructor === b, a.prototype !== b.prototype, a.prototype.x, b.name, b.length, b.arguments].join()", "length,name,arguments,caller,prototype,true,true,,f,2,")]
    [InlineData("function mk() { 'use strict'; return [function g(a) {}, (x, y) => x, async function h() {}]; } mk(); var [g, arrow, h] = mk(); [Object.getOwnPropertyNames(g).join(), Object.getOwnPropertyNames(arrow).join(), Object.getOwnPropertyNames(h).join(), arrow.length, g.prototype.constructor === g].join('|')", "length,name,prototype|length,name|length,name|2|true")]
    [InlineData("'use strict'; var e; try { undefinedName; } catch (x) { e = x; } e instanceof ReferenceError", "true")]
    [InlineData("function outer() { var n = 0; function inc() { n++; } inc(); inc(); return n; } outer()", "2")]
    [InlineData("(1.5).toFixed(2) + ',' + (255).toString(16) + ',' + 1e21 + ',' + 0.000001", "1.50,ff,1e+21,0.000001")]
    [InlineData("var [a, , b = 5, ...r] = [1, 2, undefined, 4, 6]; var { x, y: { z }, ...o } = { x: 1, y: { z: 2 }, w: 3 }; [a, b, r, x, z, o.w].join()", "1,5,4,6,1,2,3")]
    [InlineData("function f(a, { b } = { b: 2 }, ...c) { return a + b + c.length; } f(1, undefined, 7, 8) + Math.max(...[3, 9])", "14")]
    [InlineData("var o = { m() { return this.v; }, v: 4 }; [o?.m(), o.n?.(), null?.x, (o?.m)()].join()", "4,,,4")]
    [InlineData("function* g(n) { try { for (var i = 0; i < n; i++) yield i * 2; } finally { g.done = 1; } } [...g(3)].join() + g.done", "0,2,41")]
    [InlineData("function* g() { var x = yield 1; try { yield x; } finally { return 9; } } var it = g(); it.next(); it.next(5).value + it.return(0).value", "14")]
    [InlineData("function* inner() { yield 1; return 2; } function* outer() { var r = yield* inner(); yield r; } [...outer()].join()", "1,2")]
    [InlineData("function* g() { var s = 1; s += yield 2; s *= yield 3; return s; } var it = g(); it.next(); it.next(4); it.next(5).value", "25")]
    [InlineData("function f(a, b) { arguments[0] = 9; b = 7; return [a, arguments[1], arguments.length].join(); } f(1, 2, 3)", "9,7,3")]
    [InlineData("function f(a) { var x = 1; let y = 2; eval('var z = x + y + a; x = 10'); return [x, z].join(); } f(5)", "10,8")]
    [InlineData("function g() { eval('var q = 3'); function h() { return q; } return h(); } g()", "3")]
    [InlineData("var o = { p: 1, m() { return this === o; } }; var r; with (o) { r = [p, m()].join(); p = 2; } r + o.p", "1,true2")]
    [InlineData("(function () { var r = typeof f; { function f() {} } return r + typeof f; })()", "undefinedfunction")]
    [InlineData("(function () { 'use strict'; eval('var s = 1'); return typeof s; })()", "undefined")]
    // BigInt through the operators whose operands are not known numbers: no numeric local may hold one.
    [InlineData("function f(n) { var r = 1n; for (var i = 1n; i <= n; i++) r *= i; return r; } String(f(25n)) + typeof f(1n)", "15511210043330985984000000bigint")]
    [InlineData("var a = 2n ** 64n, b = a - 1n; [b, -a, ~b, a >> 63n, b & 0xffn, typeof (a % 3n), 1 - 2].join()", "18446744073709551615,-18446744073709551616,-18446744073709551616,2,255,bigint,-1")]
    [InlineData("var e; try { 1n + 1; } catch (x) { e = x.constructor.name; } e + (1n < 2) + (2n == 2) + (2n === 2)", "TypeErrortruetruefalse")]
    [InlineData("[(1234.5).toLocaleString('en-US'), new Intl.NumberFormat('en', { maximumFractionDigits: 2 }).format(1.005), new Intl.PluralRules('en', { type: 'ordinal' }).select(23), new Date(0).toLocaleDateString('en-US', { timeZone: 'UTC' })].join(' ')", "1,234.5 1 few 1/1/1970")]
    // A skipped function's closures are made before its parse: their length comes from the skeleton's parameters.
    [InlineData("function o() { return function (a, b = 1, c) {}; } [o().length, (function (x, y) {}).length, ((p, ...q) => p).length].join()", "1,2,1")]
    // Lazy parsing's own paths (Tech-Debt J24): a skipped function in a parameter list sees the bindings of that moment,
    // a skipped body's "use strict", a sloppy generator declaration named yield, a private name used only in a skipped function.
    [InlineData("var x = 'o'; var p, b; ((_ = p = function () { return x; }) => { var x = 'i'; b = function () { return x; }; })(); p() + b()", "oi")]
    [InlineData("function s() { /* c */ 'use strict'; return this; } String(s()) + (function () { return typeof this; })()", "undefinedobject")]
    [InlineData("function* yield() { yield 3; } yield().next().value", "3")]
    [InlineData("class C { get #m() { return 'g'; } m() { let self = this; function inner() { return self.#m; } return inner(); } } new C().m()", "g")]
    // A tagged template's object is its site's: the function promoted at its 32nd call (engine tiers) keeps the site.
    [InlineData("var objs = []; function tag(t) { objs.push(t); } function factory() { return function () { tag`a${1}b`; }; } for (var i = 0; i < 40; i++) factory()(); objs.every(o => o === objs[0])", "true")]
    // this.name read and written through the object checked once at entry (JS6): a sloppy function's this made an
    // object (a primitive's wrapper, the global object), a strict function's this that is a primitive, a constructor's.
    [InlineData("Number.prototype.foo = 7; String.prototype.bar = 'b'; function P() { this.x = 1; this.x += 2; } P.prototype.get = function () { this.y = this.x * 2; return this.y; }; var g = function () { this.gz = 5; return this.gz; }; [new P().get(), (function () { 'use strict'; return this.foo; }).call(5), (function () { return this.bar; }).call('s'), g(), globalThis.gz, (function () { 'use strict'; return this === undefined; })()].join()", "6,7,b,5,5,true")]
    // typeof compared as a number (JS6): with literals either way round, with another typeof, in a switch, of an
    // unresolvable name, with a name typeof never gives.
    [InlineData("function k(v) { switch (typeof v) { case \"number\": return \"n\"; case \"string\": return \"s\"; case \"object\": return v === null ? \"N\" : \"o\"; case \"function\": return \"f\"; case \"undefined\": return \"u\"; case \"boolean\": return \"b\"; case \"symbol\": return \"y\"; case \"bigint\": return \"g\"; default: return \"?\"; } } var vs = [1, \"a\", null, {}, k, undefined, true, Symbol(), 1n]; [vs.map(k).join(\"\"), vs.map(function (v) { return (typeof v == \"object\") + \"\" + (typeof v !== typeof 1) + (typeof v === \"nope\"); }).join(\" \"), typeof undeclaredName === \"undefined\", \"string\" == typeof \"x\"].join(\"|\")", "nsNofubyg|falsefalsefalse falsetruefalse truetruefalse truetruefalse falsetruefalse falsetruefalse falsetruefalse falsetruefalse falsetruefalse|true|true")]
    [InlineData("function d(t = Array) { return t; } function p([a] = [9]) { return a; } function r(...xs) { return xs; } [d() === Array, d(undefined) === Array, d(1), p(), p([2]) + 1, r(1, 2).length].join()", "true,true,1,9,3,2")]
    // A concatenation chain is one string from its first string on (Tech-Debt W46): the operands before it added as
    // values, each later one converted as it is evaluated, with the default hint (a template's with the string hint).
    [InlineData("var log = []; function v(n, x) { return { valueOf() { log.push(n); return x; }, toString() { log.push('t' + n); return 'T'; } }; } var r = v('a', 1) + v('b', 2) + 's' + v('c', 3) + `${v('d', 4)}`; r + '|' + log.join()", "3s3T|a,b,c,td")]
    [InlineData("'a' + 1 + 'b' + 2.5 + 'c' + null + true + undefined + 10n + -0 + 1e21 + 0.000001", "a1b2.5cnulltrueundefined1001e+210.000001")]
    // JSON.stringify writes every value once into one text: skipped members, indentation, empty containers.
    [InlineData("JSON.stringify({ a: [1, { b: undefined, c: 'x\\\"\\ud800' }], d: undefined, e: -0, f: 1.5, g: [] }, null, 1) + JSON.stringify([undefined, function () {}, new Date(0)]) + JSON.stringify({}, ['a'])", "{\n \"a\": [\n  1,\n  {\n   \"c\": \"x\\\"\\ud800\"\n  }\n ],\n \"e\": 0,\n \"f\": 1.5,\n \"g\": []\n}[null,null,\"1970-01-01T00:00:00.000Z\"]{}")]
    [InlineData("[1, null, 'a', undefined, 2.5].join() + [].join('-') + [, 'x'].join('+') + 'xy'.split('').join('|') + 'abc'[1] + 'abc'.slice(1, 2) + Number('12') + Number(' 7 ') + Number('0x1f') + Number('') + String(0.1 + 0.2) + String(-1e-7)", "1,,a,,2.5+xx|ybb1273100.30000000000000004-1e-7")]
    public void Runs(string source, string expected)
    {
        Assert.Equal(expected, Run(source, lazy: false));
        Assert.Equal(expected, Run(source, lazy: true));
    }

    /// <summary>A tier-0 function whose first compile emits a hot root (a function with a loop, compiled optimised)
    /// that calls it back directly: the hot root's promotion of its tier-0 callees must skip the one still being emitted
    /// (GitHub's load threw ArgumentNullException in <c>Promote</c>, then InvalidProgramException from the batch left
    /// half promoted).</summary>
    [Fact]
    public void HotRootCallingBackIntoTheBatchEmittingIt()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var options = new CompileOptions { Lazy = true, Tier0 = true };
        Assert.Equal("6", Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, """
            function a(n) { if (n > 0) return n; return b(); }
            function b() { let s = 0; for (let i = 1; i <= 3; i++) s += a(i); return s; }
            a(0);
            """, options)));
        // Called again, from code compiled later: the batch's methods are valid IL.
        Assert.Equal("12", Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, "a(0) + b()", options)));
    }

    /// <summary>
    /// A hot tier-0 function is promoted off the thread that runs it (J22, Jsfiddle-Plan JF6): its calls go on in its
    /// tier-0 method, with the same results, until the optimised method is compiled and installed. A script's top level
    /// with a loop runs once, so it is a tier-0 method and is never promoted (jsfiddle's module body, 991 KB of IL, was a
    /// full-optimisation compile).
    /// </summary>
    [Fact]
    public void HotFunctionsArePromotedInTheBackgroundAndTopLevelLoopsStayAtTier0()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var options = new CompileOptions { Lazy = true, Tier0 = true, BackgroundPromotion = true };
        var script = ScriptCompiler.Compile(realm, "var t = 0; for (var i = 0; i < 3; i++) t += i; function sq(x) { return x * x; } sq", options);
        var sq = (ScriptFunction)script.Run().O;
        Assert.Equal(1, script.Statistics.Batches);
        Assert.Equal(0, script.Statistics.Promotions);
        static bool Optimised(ScriptFunction f) => f.Code.Delegate?.Method.DeclaringType is null;
        var sum = ScriptCompiler.Compile(realm, "var s = 0; for (let i = 0; i < 100; i++) s += sq(i); s", options);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        do
            Assert.Equal("328350", Conversions.ToDisplayString(sum.Run()));
        while (!Optimised(sq) && stopwatch.ElapsedMilliseconds < 10_000);
        Assert.True(Optimised(sq));
        Assert.Equal(1, script.Statistics.Promotions);
        Assert.Equal("328350", Conversions.ToDisplayString(sum.Run()));
    }

    /// <summary>
    /// A tier-0 function's loop that keeps running at its first call leaves for an entry method of the optimised function
    /// at the loop's head (J23's on-stack replacement, Jsfiddle-Plan JF7), its storage handed over: number and value
    /// locals, a parameter written to, an environment captured per iteration, <c>this</c> and <c>arguments</c>; from an
    /// inner loop, with the outer one going on in the entry. A loop inside <c>try</c> or <c>for-in</c> stays at tier 0.
    /// A tier-0 caller reaches a function with loops through its delegate, so the promoted callee is what it calls next.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HotLoopsLeaveTier0ForOptimisedCode(bool background)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var options = new CompileOptions { Lazy = true, Tier0 = true, Tier0Loops = true, Osr = true, BackgroundPromotion = background };
        var script = ScriptCompiler.Compile(realm, """
            var o = { name: 'o' };
            function f(n, step) {
              var sum = 0, s = '', fs = [];
              let k = 3;
              for (let i = 0; i < n; i++) {
                sum += i * k;
                if (i % 1000 === 0) { s += i + ';'; fs.push(() => i + k); }
                step = step + 1;
              }
              var j = 0, inner = 0;
              while (j < 30) { j++; do { inner += j; } while (inner % 7 !== 0); }
              var t = 0;
              try { for (var q = 0; q < 3000; q++) t += q; } catch (e) {}
              for (var key in { a: 1, b: 2 }) for (var r = 0; r < 2000; r++) t += r;
              return [sum, s, fs.map(g => g()).join(':'), step, inner, t, this.name, arguments.length].join();
            }
            function h(m) { var acc = 0; for (var a = 0; a < 3; a++) { var b = 0; while (b < m) { acc += b * a; b++; } } return acc; }
            function d(m) { var x = 0, y = 0; do { x += y; y++; } while (y < m); return x; }
            function runIteration() { return f.call(o, 5000, 10, 'extra') + '|' + h(2000) + '|' + d(3000); }
            runIteration();
            """, options);
        const string expected = "37492500,0;1000;2000;3000;4000;,3:1003:2003:3003:4003,5010,2835,8496500,o,3|5997000|4498500";
        Assert.Equal(expected, Conversions.ToDisplayString(script.Run()));
        if (!background)
            Assert.Equal(3, script.Statistics.OsrEntries);
        // The tier-0 runIteration calls f through its delegate: the optimised method once promoted (in the background,
        // installed by a compiling thread at its own pace).
        var f = (ScriptFunction)realm.GlobalObject.Get("f").O;
        static bool Optimised(ScriptFunction f) => f.Code.Delegate.Method.DeclaringType is null;
        var again = ScriptCompiler.Compile(realm, "runIteration()", options);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        do
            Assert.Equal(expected, Conversions.ToDisplayString(again.Run()));
        while ((script.Statistics.OsrEntries == 0 || !Optimised(f)) && stopwatch.ElapsedMilliseconds < 10_000);
        Assert.True(script.Statistics.OsrEntries >= 1);
        Assert.True(Optimised(f));
    }

    /// <summary>A generator starts at tier 0 and is promoted with its body (J35); one suspended in the tier-0 body resumes
    /// there after the promotion, and those started later run the optimised body.</summary>
    [Fact]
    public void GeneratorsSuspendedAtTier0ResumeInTheirOwnBody()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var options = new CompileOptions { Lazy = true, Tier0 = true, Tier0Suspending = true, BackgroundPromotion = false };
        var script = ScriptCompiler.Compile(realm, """
            function* g(n) { let a = n; for (let i = 0; i < 3; i++) { const x = yield a + i; a += x; } return a; }
            var first = g(1);
            var log = [first.next().value, first.next(10).value];
            for (var c = 0; c < 40; c++) [...g(c)];
            log.push(first.next(20).value, first.next(30).value);
            var late = g(2);
            log.push(late.next().value, late.next(1).value, late.next(1).value, late.next(1).value);
            log.join();
            """, options);
        Assert.Equal("1,12,33,61,2,4,6,5", Conversions.ToDisplayString(script.Run()));
        Assert.Equal(1, script.Statistics.Promotions);
        var g = (ScriptFunction)realm.GlobalObject.Get("g").O;
        Assert.Null(g.Code.Body.Method.DeclaringType);
    }

    /// <summary>A realm's tier-0 batches go into a new collectible assembly every 512 types: a type load's cost grows with
    /// the types its module holds (J37, 0.25 ms a batch in jsfiddle's 10,000).</summary>
    [Fact]
    public void BatchesMoveToANewAssemblyEvery512Types()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var options = new CompileOptions { Lazy = true, Tier0 = true };
        ScriptCompiler.Evaluate(realm, "var fs = []; for (var i = 0; i < 600; i++) fs.push(new Function('return ' + i)); fs.forEach(f => f());", options);
        var assemblies = Enumerable.Range(0, 600)
            .Select(i => ((ScriptFunction)ScriptCompiler.Evaluate(realm, $"fs[{i}]").O).Code.Delegate.Method.DeclaringType!.Assembly)
            .Distinct().Count();
        Assert.InRange(assemblies, 2, 3);
    }

    /// <summary>A realm whose objects a longer-lived realm's code read is collected once dropped: the reader's inline caches
    /// keep none of its shapes or values (Speedometer's runner kept the frames it drove, Speedometer-Plan "W46, second step").</summary>
    [Fact]
    public void ARealmWhoseObjectsAnotherReadIsCollected()
    {
        var reader = new Realm();
        ScriptCompiler.Install(reader);
        var read = (ScriptFunction)ScriptCompiler.Evaluate(reader,
            "(function (o) { var s = 0; for (var i = 0; i < 100; i++) s += o.x + o.toString().length; o.y = s; return s; })").O;
        var other = ReadObjectsOfADroppedRealm(read);
        for (int i = 0; i < 3 && other.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(other.IsAlive, "the dropped realm is kept alive");
        Assert.Equal(1600.0, read.Call1(JsValue.Undefined, ScriptCompiler.Evaluate(reader, "({ x: 1 })")).D);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference ReadObjectsOfADroppedRealm(ScriptFunction read)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var o = ScriptCompiler.Evaluate(realm, "({ x: 1 })");
        Assert.Equal(1600.0, read.Call1(JsValue.Undefined, o).D);
        return new WeakReference(realm);
    }

    /// <summary>A realm's emitted assemblies are collected once the realm is dropped, with its promotions, loop entries
    /// and generators made in the background (Tech-Debt J38).</summary>
    [Fact]
    public void ADroppedRealmsBatchesAreCollected()
    {
        var batches = MakeRealmsWithBatches(3);
        Assert.True(batches.Count >= 6, $"{batches.Count} batch assemblies");
        var deadline = DateTime.UtcNow.AddSeconds(20);
        int alive;
        do
        {
            Thread.Sleep(100);
            for (int i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            alive = batches.Count(w => w.IsAlive);
        }
        while (alive > 0 && DateTime.UtcNow < deadline);
        Assert.True(alive == 0, $"{alive} of {batches.Count} batch assemblies of dropped realms alive");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static List<WeakReference> MakeRealmsWithBatches(int realms)
    {
        var options = new CompileOptions { Lazy = true, Tier0 = true, Tier0Loops = true, Tier0Suspending = true, Osr = true, BackgroundPromotion = true };
        var batches = new List<WeakReference>();
        for (int r = 0; r < realms; r++)
        {
            var realm = new Realm();
            ScriptCompiler.Install(realm);
            ScriptCompiler.Evaluate(realm, """
                var fs = []; for (var i = 0; i < 600; i++) fs.push(new Function('x', 'return x + ' + i));
                function hot(n) { var s = 0; for (var i = 0; i < n; i++) s += i & 7; return s; }
                function* gen(n) { for (var i = 0; i < n; i++) yield i; }
                var total = 0;
                fs.forEach(f => total += f(1));
                """, options);
            foreach (var a in Enumerable.Range(0, 600).Select(i => ((ScriptFunction)ScriptCompiler.Evaluate(realm, $"fs[{i}]").O).Code.Delegate.Method.DeclaringType!.Assembly).Distinct())
                batches.Add(new WeakReference(a));
            ScriptCompiler.Evaluate(realm, """
                for (var k = 0; k < 400; k++) { total += hot(50); for (var v of gen(3)) total += v; fs[k](k); }
                total += hot(3000000);
                """, options);
        }
        return batches;
    }

    /// <summary>The batch around a failed promotion stays usable: GitHub's four InvalidProgramExceptions were tier-0
    /// methods of a batch emitted while a callee in it had been half promoted (the case above, then the caller called
    /// again by the next event).</summary>
    [Fact]
    public void BatchAroundAHotRootCompilesValidIl()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var options = new CompileOptions { Lazy = true, Tier0 = true };
        ScriptCompiler.Evaluate(realm, """
            function c(n) { return n > 0 ? n : a(n); }
            function a(n) { if (n > 0) return n; return b(); }
            function b() { let s = 0; for (let i = 1; i <= 3; i++) s += a(i); return s; }
            var first;
            """, options);
        try
        {
            ScriptCompiler.Evaluate(realm, "first = c(0)", options);
        }
        catch (Exception e) when (e is not JsException)
        {
        }
        Assert.Equal("6,6", Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, "[c(0), a(0)].join()", options)));
    }

    /// <summary>A direct callee whose skipped body has an early error leaves its caller's compile alone: the error is
    /// thrown when the callee is called. It used to fail the caller's batch, whose optimised methods stayed half
    /// emitted for later direct calls ("Bad label content in ILGenerator", the InvalidProgramExceptions' kin).</summary>
    [Fact]
    public void DirectCalleeWithAnEarlyErrorFailsOnlyWhenCalled()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var result = ScriptCompiler.Evaluate(realm, """
            var r1, r2;
            function a() { return b(); }
            function b() { let s = 0; for (let i = 0; i < 3; i++) s += i; if (s < 0) c(); return s; }
            function c() { let x = 1; let x = 2; }
            try { globalThis.a(); } catch (e) { r1 = e.name; }
            function d() { let t = 0; for (let j = 0; j < 2; j++) t += b(); return t; }
            try { c(); } catch (e) { r2 = e.name; }
            [r1, globalThis.d(), r2].join();
            """, new CompileOptions { Lazy = true, Tier0 = true });
        Assert.Equal(",6,SyntaxError", Conversions.ToDisplayString(result));
    }

    /// <summary>The compilation unit's type initializer builds no <see cref="System.Reflection.Emit.CustomAttributeBuilder"/>:
    /// on a runtime that cannot make one (os.net's E58) every compile failed with a TypeInitializationException. The
    /// attributes are built at the first emitted assembly, and a runtime without them compiles every function as a
    /// DynamicMethod.</summary>
    [Fact]
    public void CompilationUnitsTypeInitializerBuildsNoAttributes()
    {
        var builders = typeof(CompilationUnit).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
            .Where(f => f.IsInitOnly && (f.FieldType == typeof(System.Reflection.Emit.CustomAttributeBuilder) || f.FieldType.GetElementType() == typeof(System.Reflection.Emit.CustomAttributeBuilder)));
        Assert.Empty(builders);
        Assert.Null(typeof(CompilationUnit).GetProperty("IgnoredAccess", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetMethod!.ReturnType == typeof(System.Reflection.Emit.CustomAttributeBuilder[]) ? null : "IgnoredAccess is no longer the lazy property");
    }

    [Fact]
    public void SyntaxErrorsAreJavaScriptErrors()
    {
        var e = Assert.Throws<JsException>(() => Run("var = 1", lazy: false));
        Assert.Equal(ErrorKind.SyntaxError, e.Kind);
    }

    [Fact]
    public void LazyFunctionsCompileAtFirstCall()
    {
        var realm = new Realm();
        var script = ScriptCompiler.Compile(realm, "function a() { return 1; } function b() { return a() + 1; } var x = b();", new CompileOptions { Lazy = true, DirectCalls = false });
        Assert.Equal(1, script.Statistics.FunctionsCompiled);
        script.Run();
        Assert.Equal(3, script.Statistics.FunctionsCompiled);
        Assert.Equal(2.0, realm.GlobalObject.Get("x").D);
    }

    [Theory]
    [InlineData("function a(x) { return x + 1; } function f() { return a(1); } var r = f(); a = function (x) { return x * 10; }; r + ',' + f()", "2,10")]
    [InlineData("function g() { function h(x, y) { return x * y; } return h(3, 4) + h(5); } g()", "NaN")]
    [InlineData("function k(n) { return n < 2 ? n : k(n - 1) + k(n - 2); } k(15)", "610")]
    public void DirectCallsAndInliningKeepSemantics(string source, string expected)
    {
        Assert.Equal(expected, Run(source, lazy: false));
        Assert.Equal(expected, Run(source, lazy: true));
    }

    [Fact]
    public void DeepRecursionIsARangeError()
    {
        var result = Run("function f(n) { return f(n + 1); } var r; try { f(0); } catch (e) { r = e instanceof RangeError; } r", lazy: false);
        Assert.Equal("true", result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AsyncFunctionsAndGeneratorsRunFromTheJobQueue(bool runtimeAsync)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        ScriptCompiler.Evaluate(realm, """
            var log = [];
            async function f(v) { var w = await v; log.push('f' + w); return w * 2; }
            async function* g() { yield 1; yield await Promise.resolve(2); }
            f(21).then(v => log.push('then' + v));
            (async () => { for await (const v of g()) log.push('g' + v); try { await Promise.reject(3); } catch (e) { log.push('c' + e); } })();
            log.push('sync');
            """, new CompileOptions { RuntimeAsync = runtimeAsync });
        Assert.Equal("sync", Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, "log.join()")));
        ((MicrotaskQueue)realm.Jobs).RunJobs();
        Assert.Equal("sync,f21,then42,g1,g2,c3", Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, "log.join()")));
    }

    /// <summary>Appends to a string binding go to its accumulator (Tech-Debt W46): every way the right side, a conversion
    /// or a closure can read or write the binding meanwhile gives what concatenation gives, in each mode.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StringAccumulatorsGiveWhatConcatenationGives(bool lazy, bool tier0)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var result = ScriptCompiler.Evaluate(realm, """
            var out = [];
            function check(name, got, want) { if (got !== want) out.push(name + ": " + String(got).slice(0, 40) + " != " + String(want).slice(0, 40)); }
            var long = "x".repeat(300);
            for (var round = 0; round < 40; round++) {
            (function () { var v = ""; for (var i = 0; i < 100; i++) v = v + long; check("local", v.length, 30000); })();
            (function () { let t = ""; [1, 2, 3].forEach(function (x) { t += long + x; }); check("captured", t, long + "1" + long + "2" + long + "3"); })();
            (function () { let t = ""; var lens = 0; for (var i = 0; i < 50; i++) { t += long; lens += t.length; } check("readloop", lens, 300 * 50 * 51 / 2); })();
            (function () { let t = long; function f() { return t.length; } t += f(); check("rhsread", t, long + "300"); t += f(); check("rhsread2", t, long + "300303"); })();
            (function () { let t = long; function f() { t = "reset"; return "!"; } t += f(); check("rhswrite", t, long + "!"); t += f(); check("rhswrite2", t, long + "!!"); })();
            (function () { let t = long; function f() { t += "a"; return "b"; } t += long; t += f(); check("rhsappend", t, long + long + "b"); })();
            (function () { let t = long; t += long; var o = { valueOf: function () { t = "zz"; return 7; }, toString: function () { return "S"; } }; t += o; check("valueof", t, long + long + "7"); })();
            (function () { var t = ""; t = 5; t += 1; check("num", t, 6); t += long; check("num2", t, "6" + long); })();
            (function () { var t = long; t += "a"; var threw = false; try { t += Symbol(); } catch (e) { threw = e instanceof TypeError; } check("sym", threw, true); check("sym2", t, long + "a"); })();
            (function () { var t = long; var r = (t += "q"); check("want", r, long + "q"); })();
            (function () { var s = ""; var get = function () { return s; }; for (var i = 0; i < 10; i++) s += long; check("closureget", get().length, 3000); s = "y"; check("reset", get(), "y"); })();
            (function () { function* g() { var s = ""; for (var i = 0; i < 3; i++) { s += long; yield s.length; } s += (yield 0) + "!"; return s.length; } var it = g(); var r = []; var x; while (!(x = it.next("ab")).done) r.push(x.value); r.push(x.value); check("gen", r.join(), "300,600,900,0,903"); })();
            (function () { function each(arr, fn) { var i = ""; function c(k) { i += fn(arr[k]); } for (var k = 0; k < arr.length; k++) c(k); return i; } check("each", each([1, 2, 3], function (x) { return "<" + x + ">"; }), "<1><2><3>"); })();
            (function () { var fs = []; for (let s = ""; s.length < 3; s += "a") fs.push(function () { return s; }); check("forlet", fs.map(function (f) { return f(); }).join(), ",a,aa"); })();
            (function () { var all = []; for (var j = 0; j < 3; j++) { let s = ""; [1, 2].forEach(function (x) { s += long + x; }); all.push(s.length); } check("letbody", all.join(), "602,602,602"); })();
            (function () { var s = long; try { s += (function () { throw 1; })(); } catch (e) {} check("throw", s, long); s += "k"; check("throw2", s, long + "k"); })();
            (function () { var threw = false; try { (function () { s += "a"; let s = ""; })(); } catch (e) { threw = e instanceof ReferenceError; } check("tdz", threw, true); })();
            (function () { var s = ""; for (var i = 0; i < 50; i++) s = s + "<li>" + i + "</li>" + long; check("chainacc", s.length, 50 * 309 + 10 + 40 * 2); })();
            (function () { var s = ""; s = 5; s = s + "a" + 1 + 2; check("chainnum", s, "5a12"); var o = ""; o = { valueOf: function () { return 7; }, toString: function () { return "X"; } }; o = o + "b" + 3; check("chainobj", o, "7b3"); })();
            (function () { var s = long; function f() { s = "Z"; return "y"; } s = s + "a" + f() + "b"; check("chainrhs", s, long + "ayb"); })();
            (function () { let t = ""; [1, 2, 3].forEach(function (x) { t = t + `<${x}>` + x; }); check("chaintmpl", t, "<1>1<2>2<3>3"); })();
            }
            out.join("; ")
            """, new CompileOptions { Lazy = lazy, Tier0 = tier0 });
        Assert.Equal("", Conversions.ToDisplayString(result));
        // Linear, not quadratic: 2,000 appends of 300 characters copy about 1.2 MB, not 1.2 GB, local or captured.
        long before = GC.GetAllocatedBytesForCurrentThread();
        ScriptCompiler.Evaluate(realm, """
            (function () { var v = ""; for (var i = 0; i < 2000; i++) v += long; return v.length; })();
            (function () { let t = ""; for (var i = 0; i < 2000; i++) [1].forEach(function () { t += long; }); return t.length; })();
            """, new CompileOptions { Lazy = lazy, Tier0 = tier0 });
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64L << 20);
    }
}
