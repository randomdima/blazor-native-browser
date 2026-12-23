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
}
