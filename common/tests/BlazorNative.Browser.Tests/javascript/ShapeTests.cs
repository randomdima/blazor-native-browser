using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>Shapes share their keys, flags and index along a transition chain (Memory-Plan ME4): every shape still sees
/// exactly its own properties, whichever shapes of its tree were made after it.</summary>
public class ShapeTests
{
    static string[] Keys(string prefix, int n) => [.. Enumerable.Range(0, n).Select(i => prefix + i)];

    static void AssertHolds(Shape shape, IReadOnlyList<string> keys, IEnumerable<string> absent)
    {
        Assert.Equal(keys.Count, shape.Count);
        for (int i = 0; i < keys.Count; i++)
        {
            Assert.Equal(keys[i], shape.KeyAt(i));
            // A key made again (not the same string object) is found by value.
            Assert.Equal(i, shape.IndexOf(new string(keys[i].AsSpan())));
        }
        foreach (var k in absent)
            Assert.Equal(-1, shape.IndexOf(k));
    }

    [Fact]
    public void EveryShapeOfAForkedChainSeesItsOwnProperties()
    {
        var realm = new Realm();
        string tag = Guid.NewGuid().ToString("N");
        var trunk = Keys(tag + "t", 40);
        var branch = Keys(tag + "b", 30);
        var chain = new List<Shape> { Shape.Root(realm.ObjectPrototype, 4) };
        foreach (var k in trunk)
            chain.Add(chain[^1].With(k, PropertyFlags.Default));
        // A fork in the middle of the chain, and one at its start, after the trunk was made.
        var forks = new List<Shape> { chain[12] };
        foreach (var k in branch)
            forks.Add(forks[^1].With(k, PropertyFlags.Default));
        var early = chain[0].With(tag + "early", PropertyFlags.Default);

        for (int i = 0; i < chain.Count; i++)
            AssertHolds(chain[i], trunk[..i], [.. trunk[i..], .. branch, tag + "early"]);
        for (int i = 0; i < forks.Count; i++)
            AssertHolds(forks[i], [.. trunk[..12], .. branch[..i]], [.. trunk[12..], .. branch[i..]]);
        AssertHolds(early, [tag + "early"], trunk);
        Assert.Same(chain[30], chain[29].With(trunk[29], PropertyFlags.Default));
    }

    [Fact]
    public void PrototypesAndObjectsOfOneChainKeepTheirOwnProperties()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        // Twenty objects grow one chain to 30 properties; one becomes a prototype at 20 and grows apart, one forks at 10.
        const string source = """
            var objs = [];
            for (var j = 0; j < 20; j++) { var o = {}; for (var i = 0; i < 30; i++) o['k' + i] = i; objs.push(o); }
            var p = {}; for (var i = 0; i < 20; i++) p['k' + i] = i;
            var child = Object.create(p);
            p.own = 'p'; Object.defineProperty(p, 'k3', { enumerable: false });
            var f = {}; for (var i = 0; i < 10; i++) f['k' + i] = i; f.fork = 1;
            var q = {}; for (var i = 0; i < 30; i++) q['k' + i] = i;
            [Object.keys(objs[19]).length, Object.keys(p).join().length, Object.keys(f).join(), Object.keys(q).length,
             child.own, child.k19, 'k25' in child, objs[3].k29, q.k25, f.k10, Object.keys(p).indexOf('k3'), 'fork' in q].join('|')
            """;
        Assert.Equal("30|" + "k0,k1,k2,k4,k5,k6,k7,k8,k9,k10,k11,k12,k13,k14,k15,k16,k17,k18,k19,own".Length
            + "|k0,k1,k2,k3,k4,k5,k6,k7,k8,k9,fork|30|p|19|false|29|25||-1|false",
            Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, source, new CompileOptions())));
    }

    /// <summary>A closure's own properties are made when first needed (Memory-Plan ME24): whatever looks first sees them
    /// as if they had been there from the start. Each probe runs at one site over fresh closures of every kind and, between
    /// them, ones whose properties are already made, so an inline cache filled by one must not answer for another.</summary>
    [Theory]
    [InlineData("Reflect.ownKeys(f).join()",
        "length,name,arguments,caller,prototype|length,name,prototype|length,name|length,name|length,name,prototype|length,name,prototype|length,name|length,name")]
    [InlineData("typeof f.prototype + ('prototype' in f) + f.hasOwnProperty('prototype')",
        "objecttruetrue|objecttruetrue|undefinedfalsefalse|undefinedfalsefalse|objecttruetrue|objecttruetrue|undefinedfalsefalse|undefinedfalsefalse")]
    [InlineData("var d = Object.getOwnPropertyDescriptor(f, 'prototype'); d ? [d.writable, d.enumerable, d.configurable, d.value === f.prototype].join() : 'none'",
        "true,false,false,true|true,false,false,true|none|none|true,false,false,true|true,false,false,true|none|none")]
    [InlineData("var p = f.prototype; p ? Reflect.ownKeys(p).join() + (p.constructor === f) + (Object.getPrototypeOf(p) === Object.prototype) : 'none'",
        "constructortruetrue|constructortruetrue|none|none|falsefalse|falsefalse|none|none")]
    [InlineData("f.name + f.length + f['na' + 'me'] + f['len' + 'gth']", "a2a2|a2a2|a2a2|a2a2|a2a2|a2a2|a2a2|a2a2")]
    [InlineData("var d = Object.getOwnPropertyDescriptor(f, 'name'); [d.value, d.writable, d.enumerable, d.configurable].join()",
        "a,false,false,true|a,false,false,true|a,false,false,true|a,false,false,true|a,false,false,true|a,false,false,true|a,false,false,true|a,false,false,true")]
    [InlineData("f.x = 1; f.y = 2; Object.keys(f).join() + Reflect.ownKeys(f).slice(-2).join() + f.x + f.y",
        "x,yx,y12|x,yx,y12|x,yx,y12|x,yx,y12|x,yx,y12|x,yx,y12|x,yx,y12|x,yx,y12")]
    [InlineData("f['k' + 1] = 1; Reflect.ownKeys(f).pop() + f.k1", "k11|k11|k11|k11|k11|k11|k11|k11")]
    [InlineData("f.name = 'z'; f.length = 9; f.name + f.length", "a2|a2|a2|a2|a2|a2|a2|a2")]
    [InlineData("Object.defineProperty(f, 'name', { value: 'z' }); f.name + Reflect.ownKeys(f)[1] + make().name",
        "znamea|znamea|znamea|znamea|znamea|znamea|znamea|znamea")]
    [InlineData("delete f.name + ',' + delete f.length + f.name + f.length + make().name", "true,true0a|true,true0a|true,true0a|true,true0a|true,true0a|true,true0a|true,true0a|true,true0a")]
    [InlineData("var b = delete f.prototype; b + '' + f.hasOwnProperty('prototype')",
        "falsetrue|falsetrue|truefalse|truefalse|falsetrue|falsetrue|truefalse|truefalse")]
    [InlineData("Object.freeze(f); var o = 'prototype' in f ? f.prototype : 0; f.prototype = 1; f.q = 1; Object.isFrozen(f) + '' + (o === 0 || f.prototype === o) + f.q",
        "truetrueundefined|truetrueundefined|truetrueundefined|truetrueundefined|truetrueundefined|truetrueundefined|truetrueundefined|truetrueundefined")]
    [InlineData("Object.preventExtensions(f); typeof f.prototype + Reflect.ownKeys(f).length + Object.isExtensible(f)",
        "object5false|object3false|undefined2false|undefined2false|object3false|object3false|undefined2false|undefined2false")]
    [InlineData("Object.setPrototypeOf(f, { hi: 1 }); f.hi + f.name + Reflect.ownKeys(f).length", "1a5|1a3|1a2|1a2|1a3|1a3|1a2|1a2")]
    [InlineData("var c = Object.create(f); c.own = 1; c.name + typeof c.prototype + c.own + Reflect.ownKeys(f).length",
        "aobject15|aobject13|aundefined12|aundefined12|aobject13|aobject13|aundefined12|aundefined12")]
    [InlineData("var n = 0; for (var k in f) n++; n + JSON.stringify(Object.assign({}, f)) + Object.entries(f).length", "0{}0|0{}0|0{}0|0{}0|0{}0|0{}0|0{}0|0{}0")]
    [InlineData("f.missing + typeof f.call + (f.missing = 1) + make().missing",
        "undefinedfunction1undefined|undefinedfunction1undefined|undefinedfunction1undefined|undefinedfunction1undefined|undefinedfunction1undefined|undefinedfunction1undefined|undefinedfunction1undefined|undefinedfunction1undefined")]
    [InlineData("f.bind().name + f.bind(0, 1).length + Reflect.ownKeys(f).length", "bound a15|bound a13|bound a12|bound a12|bound a13|bound a13|bound a12|bound a12")]
    public void AClosuresOwnPropertiesAreThereWhateverLooksFirst(string probe, string expected)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        string source = $$"""
            var makers = [
              () => function a(x, y) {}, () => (function () { 'use strict'; return function a(x, y) {}; })(),
              () => { var a = (x, y) => 1; return a; }, () => ({ a(x, y) {} }).a, () => function* a(x, y) {},
              () => async function* a(x, y) {}, () => async function a(x, y) {}, () => { var a = async (x, y) => 1; return a; }];
            function probe(f, make) { {{ProbeBody(probe)}} }
            var rounds = [];
            for (var i = 0; i < 6; i++) {
              rounds.push(makers.map(make => {
                if (i & 1) { var made = make(); Reflect.ownKeys(made); return probe(made, make); }
                return probe(make(), make);
              }).join('|'));
            }
            rounds.every(r => r === rounds[0]) ? rounds[0] : rounds.join('\n')
            """;
        Assert.Equal(expected, Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, source, new CompileOptions())));
    }

    /// <summary>The probe's last expression returned.</summary>
    static string ProbeBody(string probe)
    {
        int last = probe.LastIndexOf(';') + 1;
        return probe[..last] + " return " + probe[last..] + ";";
    }

    [Fact]
    public void AClosuresPrototypeServesNewAndInstanceofAsIfMadeWithIt()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        const string source = """
            var out = [];
            function make() { return function F(v) { this.v = v; }; }
            for (var i = 0; i < 4; i++) {
              var F = make(), G = make();
              out.push(({}) instanceof F, new F(i) instanceof F, new F(i) instanceof G, new F(i).constructor === F, new F(i).v);
              var H = make(); H.prototype = { z: i }; out.push(new H().z, new H().constructor === Object);
              class D extends G { constructor() { super(i); } } out.push(new D().v, new D() instanceof G);
              function* gen() { yield 1; } out.push(gen() instanceof gen, Object.getPrototypeOf(gen()) === gen.prototype);
              out.push(Reflect.construct(make(), [1], F) instanceof F);
            }
            out.join()
            """;
        string round(int i) => $"false,true,false,true,{i},{i},true,{i},true,true,true,true";
        Assert.Equal(string.Join(",", Enumerable.Range(0, 4).Select(round)),
            Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, source, new CompileOptions())));
    }

    [Fact]
    public void ACalledClosureMakesNoPropertiesOfItsOwn()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var f = (ScriptFunction)ScriptCompiler.Evaluate(realm,
            "var f = (function () { return function (a) { return a + 1; }; })(); f(1); f.call(null, 2); f.apply(null, [3]); typeof f; f.length; f.bind(1); f",
            new CompileOptions()).O;
        Assert.NotEqual(ShapeKind.Closure, f.Shape.Kind);
        f = (ScriptFunction)ScriptCompiler.Evaluate(realm,
            "var g = (function () { return function (a) { return a + 1; }; })(); g(1); g.call(null, 2); g.apply(null, [3]); typeof g; g.bind(1); g.hasOwnProperty('name'); g",
            new CompileOptions()).O;
        Assert.Equal(ShapeKind.Closure, f.Shape.Kind);
        Assert.Null(f.Overflow);
    }

    [Fact]
    public void AChainCostsItsLengthNotItsSquare()
    {
        var realm = new Realm();
        long Chain(string[] keys)
        {
            var shape = Shape.Root(realm.ObjectPrototype, 4);
            var found = new int[keys.Length];
            long before = GC.GetAllocatedBytesForCurrentThread();
            foreach (var k in keys)
                shape = shape.With(k, PropertyFlags.Default);
            for (int i = 0; i < keys.Length; i++)
                found[i] = shape.IndexOf(keys[i]);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(Enumerable.Range(0, keys.Length), found);
            return bytes;
        }
        // The first chain pays for first calls.
        Chain(Keys(Guid.NewGuid().ToString("N"), 64));
        long bytes = Chain(Keys(Guid.NewGuid().ToString("N"), 64));
        // Copied key and flag arrays and an index per shape past 8 properties came to about 120 KB; the shapes alone are 6.
        Assert.True(bytes < 16_000, $"{bytes} bytes for a chain of 64 properties");
    }

    /// <summary>Keyed access and named access at sites that see many shapes go through the shape's lookups: what they give
    /// after every change that can make one stale, and on exotic objects whose shapes ordinary ones share. The expected
    /// text is Node's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LookupsGiveWhatALookupOfTheKeyGives(bool lazy)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        const string source = """
            "use strict";
            function get(o, k) { return o[k]; }
            function set(o, k, v) { try { o[k] = v; return "ok"; } catch (e) { return e.constructor.name; } }
            function getX(o) { return o.x; }
            function setX(o, v) { try { o.x = v; return "ok"; } catch (e) { return e.constructor.name; } }
            var out = [];
            function log(n, ...v) { out.push(n + ": " + v.map(x => typeof x === "symbol" ? x.toString() : typeof x === "object" && x ? JSON.stringify(x) : String(x)).join(",")); }
            // megamorphise getX/setX
            for (var r = 0; r < 4; r++) for (var i = 0; i < 40; i++) { var m = {}; m["m" + i] = 1; m.x = i; setX(m, i + 1); getX(m); var n = {}; n["n" + i] = 1; setX(n, 5); getX(n); }
            [["keyed", o => get(o, "x"), (o, v) => set(o, "x", v)], ["named", getX, setX]].forEach(([w, g, s]) => {
              var h = (o) => { g(o); g(o); return g(o); };
              var P = { x: 1 }, mk = () => { var o = Object.create(P); o.own = 1; return o; }, o = mk();
              log(w + " proto", h(o)); P.x = 2; log(w + " proto changed", h(o));
              Object.defineProperty(P, "x", { get() { return this.own + 10; }, configurable: true }); log(w + " getter", h(o), s(mk(), 1));
              var seen = []; Object.defineProperty(P, "x", { get: undefined, set(v) { seen.push(v, this.own); }, configurable: true });
              log(w + " setter", s(mk(), 7), s(mk(), 8), s(mk(), 9), seen.join("/"), h(o), Object.keys(mk()));
              Object.defineProperty(P, "x", { value: 3, writable: false, configurable: true }); log(w + " readonly", s(mk(), 1), s(mk(), 1), h(mk()));
              delete P.x; log(w + " deleted", h(o)); var a = mk(); log(w + " add", s(a, 4), h(a), Object.keys(a));
              var b = mk(); s(b, 1); b = mk(); s(b, 2); Object.setPrototypeOf(P, { x: "far" }); log(w + " far proto", h(mk()), h(b));
              Object.setPrototypeOf(P, Object.freeze({ x: "ro" })); log(w + " frozen proto", s(mk(), 1), h(mk()));
              Object.setPrototypeOf(P, null);
              var L = { set x(v) { Object.defineProperty(this, "x", { value: v * 2, writable: true, enumerable: true, configurable: true }); } };
              var ls = []; for (var i = 0; i < 40; i++) { var q = Object.create(L); s(q, i); ls.push(q.x); } log(w + " self-defining setter", ls.join(" "));
              var f = Object.freeze({ x: 1 }); log(w + " frozen", s(f, 2), h(f)); var ne = Object.preventExtensions({ y: 1 }); log(w + " nonext", s(ne, 2), h(ne));
              var ro = () => Object.defineProperty({}, "x", { value: 1, configurable: true }); log(w + " own readonly", s(ro(), 2), s(ro(), 2), h(ro()));
              var ac = () => ({ v: 1, get x() { return this.v; }, set x(z) { this.v = z + 1; } }); var c = ac(); s(c, 5); s(c, 6); log(w + " own accessor", h(c), h(ac()));
              var traps = 0, px = new Proxy({}, { get(t, k) { traps++; return "p" + String(k); }, set(t, k, v) { traps++; return false; } });
              var op = () => Object.create(px); log(w + " proxy chain", h(op()), s(op(), 1), s(op(), 1), traps, h(px), s(px, 1));
              var d = {}; for (var i = 0; i < 80; i++) d["k" + i] = i; log(w + " dictionary", h(d), s(d, 3), h(d)); delete d.x; log(w + " dictionary deleted", h(d));
              var e = { x: 1, y: 2 }; h(e); delete e.x; log(w + " own deleted", h(e)); e = { y: 1, x: 2 }; h(e); delete e.x; log(w + " last deleted", h(e));
              var fn = function () { }; log(w + " function", s(fn, 1), h(fn), fn.hasOwnProperty("x"));
              var asProto = { x: 1 }, kid = Object.create(asProto); h(kid); s(asProto, 2); log(w + " write to proto", h(kid)); s(asProto, 3); log(w + " again", h(kid));
              var nul = () => Object.create(null), z = nul(); log(w + " null", h(z), s(z, 1), h(z), s(nul(), 2), h(nul()));
            });
            // exotic objects sharing shapes with ordinary ones
            var likeArr = () => Object.create(Array.prototype), likeStr = () => Object.create(String.prototype);
            ["0", "1", "length", "-0", "1.5", "NaN", "foo"].forEach(k => {
              for (var t = 0; t < 4; t++) { get(likeArr(), k); get(likeStr(), k); set(likeArr(), k, "v" + t); get({}, k); }
              var ar = [10, 20], st = new String("ab"), ta = new Uint8Array(2), dv = Object.create(Uint8Array.prototype), onTa = Object.create(ta);
              log("exotic " + k, get(ar, k), get(st, k), get(ta, k), k === "length" ? 0 : get(onTa, k), get("ab", k), set(st, k, 1), k === "length" ? set(ar, k, 1) : set(ar, k, 5), JSON.stringify(ar), ar.length, set(ta, k, 7), ta.join(), get(ta, k), set(onTa, k, 3), Object.keys(onTa));
            });
            (function () { for (var t = 0; t < 4; t++) set(likeArr(), "length", 9); var a = [1, 2, 3]; set(a, "length", 1); log("array length", a.length, a.join(), Object.getOwnPropertyNames(a)); })();
            (function () { function sl(o) { o.length = 1; } for (var t = 0; t < 4; t++) sl(likeArr()); var a = [1, 2, 3]; sl(a); log("named array length", a.length, a.join(), Object.getOwnPropertyNames(a)); })();
            var sloppy = new Function("a", "b", "return arguments");
            (function () { var un = sloppy(1, 2); delete un[0]; un[0] = "u"; for (var i = 0; i < 4; i++) get(un, "0"); var mp = new Function("g", "a", "for(var i=0;i<4;i++)g(arguments,'1'); a = 9; return g(arguments,'1')"); log("arguments", get(un, "0"), mp(get, 3)); })();
            (function () { for (var i = 0; i < 5; i++) { var s1 = Symbol("a"), s2 = Symbol("a"), o = {}; o[s1] = 1; o[s2] = 2; log("symbols", get(o, s1), get(o, s2), get(o, Symbol("a")), set(o, s1, 4), get(o, s1)); } })();
            (function () { var o = {}, bad = 0; for (var i = 0; i < 200; i++) set(o, "a" + i, i); for (var j = 0; j < 3; j++) for (var i = 0; i < 200; i++) if (get(o, "a" + i) !== i) bad++; var p = {}; for (var i = 0; i < 60; i++) set(p, "a" + i, i); for (var j = 0; j < 20; j++) { for (var i = 0; i < 60; i++) if (get(p, "a" + i) !== i) bad++; for (var i = 60; i < 200; i++) if (get(p, "a" + i) !== undefined) bad++; } log("many keys", bad); })();
            (function () { var o = { b: 1 }; set(o, "2", "two"); set(o, "1", "one"); set(o, "a", 2); log("order", Object.keys(o)); var o2 = { b: 1 }; o2[2] = "two"; o2[1] = "one"; log("numbers", get(o2, 2), get(o2, "1"), Object.keys(o2)); })();
            (function () { class A { m() { return "A"; } } class B extends A { } var b = new B; get(b, "m"); get(b, "m"); get(b, "m"); B.prototype.m = () => "B"; log("override", get(b, "m")()); delete B.prototype.m; log("undone", get(b, "m")()); A.prototype.m = () => "A2"; log("far", get(b, "m")()); })();
            (function () { var g = globalThis; new Function("gv = 1")(); var kid = Object.create(g); for (var i = 0; i < 4; i++) get(kid, "gv"); var w = new Function("v", "gv = v"); var gn = o => o.gv; w(2); w(3); get(kid, "gv"); get(kid, "gv"); gn(kid); gn(kid); w(4); log("global proto", get(kid, "gv"), gn(kid)); })();
            (function () { try { get(undefined, "a"); } catch (e) { log("undef", e.constructor.name); } log("prims", get(5, "toFixed") === Number.prototype.toFixed, get(true, "x"), set(5, "x", 1), set("s", "length", 1)); })();
            (function () { var t = { }, s = { a: 1, b: 2 }, got = []; Object.defineProperty(t, "a", { set(v) { got.push(v); delete s.b; }, enumerable: true }); Object.assign(t, s); log("assign setter", got, "b" in t); try { Object.assign(Object.freeze({ a: 1 }), { a: 2 }); } catch (e) { log("assign frozen", e.constructor.name); } log("assign proto", Object.getPrototypeOf(Object.assign({}, JSON.parse('{"__proto__":{"z":1}}'))).z); })();
            out.join("\n")
            """;
        const string expected = """
            keyed proto: 1
            keyed proto changed: 2
            keyed getter: 11,TypeError
            keyed setter: ok,ok,ok,7/1/8/1/9/1,undefined,["own"]
            keyed readonly: TypeError,TypeError,3
            keyed deleted: undefined
            keyed add: ok,4,["own","x"]
            keyed far proto: far,2
            keyed frozen proto: TypeError,ro
            keyed self-defining setter: 0 2 4 6 8 10 12 14 16 18 20 22 24 26 28 30 32 34 36 38 40 42 44 46 48 50 52 54 56 58 60 62 64 66 68 70 72 74 76 78
            keyed frozen: TypeError,1
            keyed nonext: TypeError,undefined
            keyed own readonly: TypeError,TypeError,1
            keyed own accessor: 7,1
            keyed proxy chain: px,TypeError,TypeError,5,px,TypeError
            keyed dictionary: undefined,ok,3
            keyed dictionary deleted: undefined
            keyed own deleted: undefined
            keyed last deleted: undefined
            keyed function: ok,1,true
            keyed write to proto: 2
            keyed again: 3
            keyed null: undefined,ok,1,ok,undefined
            named proto: 1
            named proto changed: 2
            named getter: 11,TypeError
            named setter: ok,ok,ok,7/1/8/1/9/1,undefined,["own"]
            named readonly: TypeError,TypeError,3
            named deleted: undefined
            named add: ok,4,["own","x"]
            named far proto: far,2
            named frozen proto: TypeError,ro
            named self-defining setter: 0 2 4 6 8 10 12 14 16 18 20 22 24 26 28 30 32 34 36 38 40 42 44 46 48 50 52 54 56 58 60 62 64 66 68 70 72 74 76 78
            named frozen: TypeError,1
            named nonext: TypeError,undefined
            named own readonly: TypeError,TypeError,1
            named own accessor: 7,1
            named proxy chain: px,TypeError,TypeError,5,px,TypeError
            named dictionary: undefined,ok,3
            named dictionary deleted: undefined
            named own deleted: undefined
            named last deleted: undefined
            named function: ok,1,true
            named write to proto: 2
            named again: 3
            named null: undefined,ok,1,ok,undefined
            exotic 0: 10,a,0,0,a,TypeError,ok,[5,20],2,ok,7,0,7,ok,["0"]
            exotic 1: 20,b,0,0,b,TypeError,ok,[10,5],2,ok,0,7,7,ok,["1"]
            exotic length: 2,2,2,0,2,TypeError,ok,[10],1,TypeError,0,0,2,TypeError,[]
            exotic -0: undefined,undefined,undefined,undefined,undefined,ok,ok,[10,20],2,ok,0,0,undefined,ok,[]
            exotic 1.5: undefined,undefined,undefined,undefined,undefined,ok,ok,[10,20],2,ok,0,0,undefined,ok,[]
            exotic NaN: undefined,undefined,undefined,undefined,undefined,ok,ok,[10,20],2,ok,0,0,undefined,ok,[]
            exotic foo: undefined,undefined,undefined,undefined,undefined,ok,ok,[10,20],2,ok,0,0,7,ok,["foo"]
            array length: 1,1,["0","length"]
            named array length: 1,1,["0","length"]
            arguments: u,9
            symbols: 1,2,undefined,ok,4
            symbols: 1,2,undefined,ok,4
            symbols: 1,2,undefined,ok,4
            symbols: 1,2,undefined,ok,4
            symbols: 1,2,undefined,ok,4
            many keys: 0
            order: ["1","2","b","a"]
            numbers: two,one,["1","2","b"]
            override: B
            undone: A
            far: A2
            global proto: 4,4
            undef: TypeError
            prims: true,undefined,TypeError,TypeError
            assign setter: [1],false
            assign frozen: TypeError
            assign proto: 1
            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, source, new CompileOptions { Lazy = lazy })));
    }
}
