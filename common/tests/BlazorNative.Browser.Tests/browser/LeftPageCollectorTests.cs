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

    /// <summary>A page shown with none left before it: the native heap is trimmed once, nothing collected.</summary>
    [Fact]
    public async Task APageShownOnlyTrimsTheNativeHeap()
    {
        var collector = new LeftPageCollector(new NoPageScripts(), enabled: true);
        OnTheUiThread(collector.Showing);
        var deadline = DateTime.UtcNow + LeftPageCollector.Quiet + TimeSpan.FromSeconds(5);
        while (collector.Trims == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        Assert.Equal(1, collector.Trims);
        Assert.Equal(0, collector.Rounds);
    }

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
