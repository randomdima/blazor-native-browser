using BlazorNative.Browser.App.Native;

namespace BlazorNative.Browser.Tests.Browser;

/// <summary>The code cache's kept images let go after a while (Memory-Plan ME27): collected for only when some were.</summary>
public class KeptCodeImagesTests
{
    [Theory]
    [InlineData(true, KeptCodeImages.Collections)]
    [InlineData(false, 0)]
    public async Task CollectsOnceForTheImagesLetGo(bool concurrent, int expected)
    {
        var gc = new CountingCollector { Concurrent = concurrent };
        int looks = 0;
        using var kept = new KeptCodeImages(gc, unused =>
        {
            Assert.Equal(KeptCodeImages.Unused, unused);
            return Interlocked.Increment(ref looks) == 2 ? 5 : 0;
        }, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(5));
        await Looked(() => looks, 6);
        Assert.Equal(expected, gc.Full);
    }

    [Fact]
    public async Task NoneOnceTheBrowserHasEnded()
    {
        int looks = 0;
        var kept = new KeptCodeImages(new CountingCollector(), _ =>
        {
            Interlocked.Increment(ref looks);
            return 0;
        }, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(5));
        await Looked(() => looks, 1);
        kept.Dispose();
        await Task.Delay(100);
        int ended = looks;
        await Task.Delay(200);
        Assert.Equal(ended, looks);
    }

    private static async Task Looked(Func<int> looks, int times)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (looks() < times && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.True(looks() >= times);
    }

    private sealed class CountingCollector : IGarbageCollector
    {
        public int Full;
        public bool Concurrent { get; init; } = true;
        public long Live => 0;
        public long Committed => 0;
        public long Allocated => 0;
        public long LiveCap => 0;
        public void CollectFull() => Interlocked.Increment(ref Full);
        public void CollectAggressively() => Assert.Fail("a pause for the kept images");
    }
}
