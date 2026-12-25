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
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true);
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

    /// <summary>A tab's first page: one background collection, then the aggressive one when it pays, and the native heap trimmed once.</summary>
    [Theory]
    [InlineData(200, 260, "full aggressive")]
    [InlineData(200, 240, "full")]                 // too little free
    [InlineData(310, 700, "full")]                 // too much living: the pause would be long
    public async Task AFirstLoadIsCollectedUnderTheLiveCap(int live, int committed, string expected)
    {
        var gc = new RecordedCollector { Live = (long)live << 20, Committed = (long)committed << 20 };
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, gc);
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
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, gc);
        LeftOnTheUiThread(collector);
        await Trimmed(collector);
        Assert.Equal(expected, string.Join(' ', gc.Collections));
    }

    /// <summary>With no concurrent collection (os.net; Tech-Debt B11) a page left costs one full collection and a first load none.</summary>
    [Fact]
    public async Task WithoutConcurrentCollectionOnlyThePageLeftIsCollectedOnce()
    {
        var gc = new RecordedCollector { Concurrent = false, Live = 100L << 20, Committed = 900L << 20 };
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true, gc);
        OnTheUiThread(collector.Showing);
        await Trimmed(collector);
        Assert.Empty(gc.Collections);
        LeftOnTheUiThread(collector);
        await Trimmed(collector, 2);
        Assert.Equal(["full"], gc.Collections);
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
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true);
        LeftOnTheUiThread(collector);
        collector.Dispose();
        LeftOnTheUiThread(collector);
        await Task.Delay(LeftPageCollector.Quiet + 2 * LeftPageCollector.Settle + TimeSpan.FromSeconds(2));
        Assert.Equal(0, collector.Rounds);
    }

    private sealed class RecordedCollector : IGarbageCollector
    {
        public bool Concurrent { get; init; } = true;
        public long Live { get; init; }
        public long Committed { get; init; }
        public List<string> Collections { get; } = [];
        public void CollectFull() => Collections.Add("full");
        public void CollectAggressively() => Collections.Add("aggressive");
    }

    private static async Task Trimmed(LeftPageCollector collector, int times = 1)
    {
        var deadline = DateTime.UtcNow + LeftPageCollector.Quiet + 2 * LeftPageCollector.Settle + TimeSpan.FromSeconds(5);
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
