using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>The process's promotion queue, which these tests hold up: they run with no other test.</summary>
[CollectionDefinition(nameof(BackgroundPromotionTests), DisableParallelization = true)]
public class BackgroundPromotionTestsAlone;

[Collection(nameof(BackgroundPromotionTests))]
public class BackgroundPromotionTests
{
    /// <summary>A realm left (a frame removed) while its functions' promotions still wait in the queue is collected
    /// (Memory-Plan ME11: Speedometer's queue kept 30 of them), whether they were to be emitted or were a cached image's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARealmLeftWithQueuedPromotionsIsCollected(bool cached)
    {
        using var release = new ManualResetEventSlim();
        BackgroundPromotions.Enqueue(release.Wait);
        try
        {
            var realm = LeaveWithQueuedPromotions(cached);
            for (int i = 0; i < 10 && realm.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.False(realm.IsAlive);
        }
        finally
        {
            release.Set();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference LeaveWithQueuedPromotions(bool cached)
    {
        string source = "/*" + new string('-', ScriptCompiler.CodeCacheMinChars) + """
            */
            function square(x) { return x * x; }
            function loop(n) { let s = 0; for (let i = 0; i < n; i++) s += i; return s; }
            let t = 0;
            for (let i = 0; i < 1000; i++) t += globalThis.square(i);
            t + globalThis.loop(100000);
            """;
        var cache = new MemoryCodeCache();
        if (cached)
        {
            var first = new Realm();
            ScriptCompiler.Install(first);
            ScriptCompiler.Compile(first, source, Options(cache, background: false)).Run();
            ScriptCompiler.PersistCodeCache(first);
        }
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var script = ScriptCompiler.Compile(realm, source, Options(cache, background: true));
        Assert.Equal(cached, script.FromCache);
        int waiting = BackgroundPromotions.Waiting;
        Assert.Equal(332833500.0 + 4999950000.0, script.Run().D);
        Assert.True(BackgroundPromotions.Waiting > waiting);
        return new WeakReference(realm);
    }

    static CompileOptions Options(ICodeCache cache, bool background) =>
        new() { CodeCache = cache, Tier0 = true, Tier0Loops = true, Osr = true, BackgroundPromotion = background };
}
