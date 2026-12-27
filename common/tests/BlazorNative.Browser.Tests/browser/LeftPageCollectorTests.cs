using BlazorNative.Browser.App.Native;

namespace BlazorNative.Browser.Tests.Browser;

/// <summary>The collections after a navigation (Memory-Plan ME1): one round once a page left is unloaded and the pages are idle, none while a tab loads.</summary>
public class LeftPageCollectorTests
{
    /// <summary>Runs posted work at once, on the timer's thread: the UI thread's dispatcher stood in for.</summary>
    private sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object state) => d(state);
    }

    [Fact]
    public async Task OneRoundOnceIdleAndNoneWhileATabLoads()
    {
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, new ProcessGarbageCollector(), NothingToSave);
        bool loading = true;
        collector.Navigating = () => loading;
        LeftOnTheUiThread(collector);
        await Task.Delay(LeftPageCollector.Quiet + TimeSpan.FromSeconds(1));
        Assert.Equal(0, collector.Rounds);

        loading = false;
        var deadline = DateTime.UtcNow + LeftPageCollector.Quiet + TimeSpan.FromSeconds(5);
        while (collector.Rounds == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        Assert.Equal(1, collector.Rounds);
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(1, collector.Rounds);
        Assert.Equal(1, collector.Trims);
    }

    private static readonly Func<bool> NothingToSave = static () => false;

    /// <summary>What a load's code cache images are made from is garbage only once they are saved: a second round follows (Memory-Plan ME20).</summary>
    [Fact]
    public async Task AnotherRoundOnceTheCodeCacheHasSaved()
    {
        var gc = new RecordedCollector { Live = 200L << 20, Committed = 260L << 20 };
        bool saving = true;
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, gc, () => saving);
        OnTheUiThread(collector.Showing);
        await Trimmed(collector);
        await Task.Delay(LeftPageCollector.Quiet + TimeSpan.FromSeconds(1));
        Assert.Equal(["full", "aggressive"], gc.Collections);
        saving = false;
        await Trimmed(collector, 2);
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(["full", "aggressive", "full", "aggressive"], gc.Collections);
        Assert.Equal(2, collector.Rounds);
    }

    /// <summary>After a page left, collections go on while each still frees much, up to a most (Memory-Plan ME20).</summary>
    [Theory]
    [InlineData(new[] { 600, 450, 117, 94, 93 }, 3)]   // YouTube left for Wikipedia
    [InlineData(new[] { 600, 90, 90 }, 2)]
    [InlineData(new[] { 900, 800, 700, 600, 500, 400, 300 }, LeftPageCollector.MostCollections)]
    public async Task CollectionsGoOnWhileTheyFree(int[] live, int expected)
    {
        var gc = new RecordedCollector { Committed = 700L << 20 };
        gc.LiveAfter = collections => (long)live[Math.Min(collections, live.Length - 1)] << 20;
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, gc, NothingToSave);
        LeftOnTheUiThread(collector);
        await Trimmed(collector);
        Assert.Equal(expected, gc.Collections.Count(c => c == "full"));
    }

    /// <summary>A tab's first page: one background collection, then the aggressive one when it pays, and the native heap trimmed once.</summary>
    [Theory]
    [InlineData(200, 260, "full aggressive")]
    [InlineData(200, 240, "full")]                 // too little free
    [InlineData(310, 700, "full")]                 // too much living: the pause would be long
    public async Task AFirstLoadIsCollectedUnderTheLiveCap(int live, int committed, string expected)
    {
        var gc = new RecordedCollector { Live = (long)live << 20, Committed = (long)committed << 20 };
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, gc, NothingToSave);
        OnTheUiThread(collector.Showing);
        await Trimmed(collector);
        Assert.Equal(expected, string.Join(' ', gc.Collections));
    }

    /// <summary>A page left: two background collections, then the aggressive one when it pays; above the live cap only when at least half the heap is free.</summary>
    [Theory]
    [InlineData(200, 260, "full full aggressive")]
    [InlineData(200, 240, "full full")]
    [InlineData(310, 600, "full full")]
    [InlineData(310, 700, "full full aggressive")]
    public async Task APageLeftIsCollected(int live, int committed, string expected)
    {
        var gc = new RecordedCollector { Live = (long)live << 20, Committed = (long)committed << 20 };
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, gc, NothingToSave);
        LeftOnTheUiThread(collector);
        await Trimmed(collector);
        Assert.Equal(expected, string.Join(' ', gc.Collections));
    }

    /// <summary>With no concurrent collection (os.net; Tech-Debt B11) a page left costs one full collection and a first load none.</summary>
    [Fact]
    public async Task WithoutConcurrentCollectionOnlyThePageLeftIsCollectedOnce()
    {
        var gc = new RecordedCollector { Concurrent = false, Live = 100L << 20, Committed = 900L << 20 };
        using var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, gc, NothingToSave) { OpenPageWait = OpenPageWait };
        OnTheUiThread(collector.Showing);
        await Trimmed(collector);
        Assert.Empty(gc.Collections);
        LeftOnTheUiThread(collector);
        await Trimmed(collector, 2);
        gc.Allocated += LeftPageCollector.OpenPageAllocation;
        await Task.Delay(OpenPageWait + LeftPageCollector.Quiet + TimeSpan.FromSeconds(1));
        Assert.Equal(["full"], gc.Collections);
    }

    /// <summary>A page left open is collected each time it has allocated enough, by the rules of a load (Memory-Plan ME26).</summary>
    [Fact]
    public async Task APageLeftOpenIsCollectedAgainEachTimeItHasAllocatedEnough()
    {
        var gc = new RecordedCollector { Live = 200L << 20, Committed = 260L << 20 };
        using LeftPageCollector collector = await CollectedOnce(gc);
        gc.Allocated += LeftPageCollector.OpenPageAllocation - 1;
        await Task.Delay(OpenPageWait + LeftPageCollector.Quiet + LeftPageCollector.Settle + TimeSpan.FromSeconds(1));
        Assert.Equal(1, collector.Rounds);
        for (int round = 2; round <= 3; round++)
        {
            gc.Allocated += LeftPageCollector.OpenPageAllocation;
            await Trimmed(collector, round);
            Assert.Equal(round, collector.Rounds);
        }
        Assert.Equal(["full", "aggressive", "full", "aggressive", "full", "aggressive"], gc.Collections);
    }

    /// <summary>A page left open that animates or works is not collected, however long it goes on; once it is idle it is.</summary>
    [Theory]
    [InlineData(LeftPageCollector.MostFrames, 0)]
    [InlineData(0, LeftPageCollector.WorkingAllocation)]
    public async Task NotWhileAnOpenPageAnimatesOrWorks(int frames, long allocated)
    {
        var gc = new RecordedCollector { Live = 200L << 20, Committed = 260L << 20 };
        using LeftPageCollector collector = await CollectedOnce(gc);
        gc.Allocated += LeftPageCollector.OpenPageAllocation;
        for (int i = 0; i < 60; i++)
        {
            for (int frame = 0; frame < frames / 10; frame++)
                collector.FrameDrawn();
            gc.Allocated += allocated / 10;
            await Task.Delay(100);
        }
        Assert.Equal(["full", "aggressive"], gc.Collections);
        await Trimmed(collector, 2);
        Assert.Equal(["full", "aggressive", "full", "aggressive"], gc.Collections);
    }

    /// <summary>A page left while an open one waits to be collected gets the collections of a page left.</summary>
    [Fact]
    public async Task APageLeftTakesOverFromAnOpenOnes()
    {
        var gc = new RecordedCollector { Live = 200L << 20, Committed = 260L << 20 };
        using LeftPageCollector collector = await CollectedOnce(gc);
        gc.Allocated += LeftPageCollector.OpenPageAllocation;
        await Task.Delay(OpenPageWait + TimeSpan.FromSeconds(1));
        LeftOnTheUiThread(collector);
        await Trimmed(collector, 2);
        Assert.Equal(["full", "aggressive", "full", "full", "aggressive"], gc.Collections);
    }

    private static readonly TimeSpan OpenPageWait = TimeSpan.FromSeconds(1);

    /// <summary>A collector whose round after a tab's first load has ended.</summary>
    private static async Task<LeftPageCollector> CollectedOnce(RecordedCollector gc)
    {
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, gc, NothingToSave) { OpenPageWait = OpenPageWait };
        OnTheUiThread(collector.Showing);
        await Trimmed(collector);
        return collector;
    }

    /// <summary>The probe reads the GC the process has: the tests' own runs concurrent collections unless told otherwise.</summary>
    [Fact]
    public void TheProbeReadsTheProcessesConfiguration()
        => Assert.Equal(GC.GetConfigurationVariables()["ConcurrentGC"], new ProcessGarbageCollector().Concurrent);

    [Fact]
    public async Task NoneWhenTurnedOff()
    {
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: false);
        LeftOnTheUiThread(collector);
        await Task.Delay(LeftPageCollector.Quiet + TimeSpan.FromSeconds(1));
        Assert.Equal(0, collector.Rounds);
    }

    [Fact]
    public async Task NoneOnceTheBrowserHasEnded()
    {
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, new ProcessGarbageCollector(), NothingToSave);
        LeftOnTheUiThread(collector);
        collector.Dispose();
        LeftOnTheUiThread(collector);
        await Task.Delay(LeftPageCollector.Quiet + 2 * LeftPageCollector.Settle + TimeSpan.FromSeconds(2));
        Assert.Equal(0, collector.Rounds);
    }

    private sealed class RecordedCollector : IGarbageCollector
    {
        public bool Concurrent { get; init; } = true;
        public long Live { get => LiveAfter(Collections.Count); init => LiveAfter = _ => value; }
        public Func<int, long> LiveAfter { get; set; }
        public long Committed { get; init; }
        public long Allocated { get; set; }
        public long LiveCap => 300L << 20;
        public List<string> Collections { get; } = [];
        public void CollectFull() => Collections.Add("full");
        public void CollectAggressively() => Collections.Add("aggressive");
    }

    private static async Task Trimmed(LeftPageCollector collector, int times = 1)
    {
        var deadline = DateTime.UtcNow + LeftPageCollector.Quiet + LeftPageCollector.MostCollections * LeftPageCollector.Settle + TimeSpan.FromSeconds(5);
        while (collector.Trims < times && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        Assert.Equal(times, collector.Trims);
    }

    private static void LeftOnTheUiThread(LeftPageCollector collector) => OnTheUiThread(() =>
    {
        collector.Showing();
        collector.PageLeft();
    });

    private static void OnTheUiThread(Action action)
    {
        SynchronizationContext previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineContext());
        try
        {
            action();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}
