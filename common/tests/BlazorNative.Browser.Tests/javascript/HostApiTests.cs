using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>The engine's host APIs for workers and structured clone: Map and Set entries, shared memory between
/// realms, and interrupting a running script from another thread.</summary>
public class HostApiTests
{
    static Realm NewRealm()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        return realm;
    }

    static JsValue Run(Realm realm, string source) => ScriptCompiler.Evaluate(realm, source, new CompileOptions());

    [Fact]
    public void MapAndSetEntriesInInsertionOrder()
    {
        var realm = NewRealm();
        var map = (MapObject)Run(realm, "var m = new Map([[2, 'b'], [1, 'a']]); m.delete(2); m.set(3, 'c'); m").O;
        Assert.Equal("1=a,3=c", string.Join(",", map.Entries.Select(e => Conversions.ToString(e.Key) + "=" + Conversions.ToString(e.Value))));
        var set = (SetObject)Run(realm, "new Set(['x', 'y', 'x'])").O;
        Assert.Equal("x,y", string.Join(",", set.Values.Select(Conversions.ToString)));

        var copy = MapObject.Create(realm);
        foreach (var (k, v) in map.Entries)
            copy.Set(k, v);
        realm.GlobalObject.FastSet("copy", copy);
        Assert.Equal("a,c,2", Conversions.ToString(Run(realm, "[copy.get(1), copy.get(3), copy.size].join()")));
    }

    [Fact]
    public void SharedMemorySeenByTwoRealms()
    {
        var memory = new SharedMemory(8, maxLength: 16);
        var a = NewRealm();
        var b = NewRealm();
        a.GlobalObject.FastSet("sab", ArrayBufferObject.CreateShared(a, memory));
        b.GlobalObject.FastSet("sab", ArrayBufferObject.CreateShared(b, memory));
        Run(a, "new Int32Array(sab)[1] = 42; sab.grow(16)");
        Assert.Equal("42,16,true", Conversions.ToString(Run(b, "[new Int32Array(sab)[1], sab.byteLength, sab instanceof SharedArrayBuffer].join()")));
    }

    [Fact]
    public async Task InterruptStopsALoopFromAnotherThreadPastCatch()
    {
        var realm = NewRealm();
        var run = Task.Run(() =>
        {
            var previous = Realm.CurrentOrNull;
            Realm.Current = realm;
            try
            {
                return Assert.Throws<ScriptTerminatedException>(() => Run(realm, "function f() { var n = 0; while (true) n++; } try { f(); } catch (e) { 'caught' }"));
            }
            finally
            {
                Realm.Current = previous;
            }
        });
        await Task.Delay(200);
        realm.RequestInterrupt();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        realm.ClearInterrupt();
        Assert.Equal(3.0, Run(realm, "1 + 2").D);
    }
}
