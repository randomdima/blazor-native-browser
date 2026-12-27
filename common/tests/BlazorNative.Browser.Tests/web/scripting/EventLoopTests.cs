using BlazorNative.Browser.Web.Scripting;

namespace BlazorNative.Browser.Tests.Web.Scripting;

/// <summary>The event loop through script (Browser-Plan WP1): tasks, timers, microtasks and animation frames in HTML's order.</summary>
public sealed class EventLoopTests
{
    private const string Log = "<script>var log = []; function L(s) { log.push(s); }</script>";

    [Fact]
    public async Task MicrotasksRunAfterEachScriptAndBeforeTimers()
    {
        using TestPage page = await TestPage.LoadAsync(Log + """
            <script>
            setTimeout(() => L('timeout'), 0);
            Promise.resolve().then(() => L('promise'));
            queueMicrotask(() => L('microtask'));
            L('script 1');
            </script>
            <script>L('script 2');</script>
            """);
        await page.WaitForAsync("log.length === 5");
        Assert.Equal("script 1,promise,microtask,script 2,timeout", page.Text("log.join()"));
    }

    [Fact]
    public async Task TimersRunByDueTimeThenByOrderSet()
    {
        using TestPage page = await TestPage.LoadAsync(Log + """
            <script>
            setTimeout(() => L('20'), 20);
            setTimeout(() => L('8'), 8);
            setTimeout(() => L('0a'), 0);
            setTimeout(() => L('0b'), 0);
            setTimeout((a, b) => L(a + b), 1, 'arg', 's');
            setTimeout("L('string')", 12);
            setTimeout(() => L('cleared'), 0);
            clearTimeout(7);
            </script>
            """);
        await page.WaitForAsync("log.length === 6");
        Assert.Equal("0a,0b,args,8,string,20", page.Text("log.join()"));
        Assert.Equal("true", page.Text("String(setTimeout(() => {}) > 0 && typeof setInterval(() => {}, 1e9) === 'number')"));
    }

    [Fact]
    public async Task AnIntervalRepeatsUntilClearedFromItsCallback()
    {
        using TestPage page = await TestPage.LoadAsync(Log + """
            <script>
            let n = 0;
            const id = setInterval(() => { L('tick' + ++n); if (n === 3) clearInterval(id); }, 5);
            setTimeout(() => L('done'), 120);
            </script>
            """);
        await page.WaitForAsync("log.includes('done')");
        Assert.Equal("tick1,tick2,tick3,done", page.Text("log.join()"));
    }

    [Fact]
    public async Task NestedTimersAreClampedPastTheFifthLevel()
    {
        // HTML §8.6: a timeout below 4 ms becomes 4 ms once the nesting level passes 5, so 20 nested zero timeouts take at
        // least (20 - 5) * 4 ms; unclamped they take well under that.
        using TestPage page = await TestPage.LoadAsync("""
            <script>
            var times = [];
            const start = performance.now();
            function next() { times.push(performance.now() - start); if (times.length < 20) setTimeout(next, 0); }
            setTimeout(next, 0);
            </script>
            """);
        await page.WaitForAsync("times.length === 20");
        double total = double.Parse(page.Text("times[19] - times[4]"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(total >= 14 * 4 * 0.95, $"15 clamped timeouts took {total} ms");
    }

    [Fact]
    public async Task AnimationFramesRunInOrderAndThoseTheyAskForWaitForTheNextFrame()
    {
        using TestPage page = await TestPage.LoadAsync(Log + """
            <script>
            requestAnimationFrame(t => {
                L('a' + (typeof t));
                requestAnimationFrame(() => L('next frame'));
                Promise.resolve().then(() => L('micro after a'));
            });
            requestAnimationFrame(() => L('b'));
            const c = requestAnimationFrame(() => L('cancelled'));
            cancelAnimationFrame(c);
            </script>
            """);
        await page.WaitForAsync("log.includes('next frame')");
        Assert.Equal("anumber,micro after a,b,next frame", page.Text("log.join()"));
    }

    [Fact]
    public async Task AnErrorIsReportedToTheWindowAndTheNextScriptStillRuns()
    {
        using TestPage page = await TestPage.LoadAsync(Log + """
            <script>
            window.addEventListener('error', e => L('listener:' + e.message + ':' + (e.error instanceof TypeError)));
            onerror = (message, source, line, column, error) => { L('onerror:' + message); };
            </script>
            <script>null.x;</script>
            <script>L('after');
            setTimeout(() => { throw new RangeError('in a timer'); }, 0);
            Promise.reject(new Error('nobody'));
            window.addEventListener('unhandledrejection', e => L('unhandled:' + e.reason.message));
            </script>
            """);
        await page.WaitForAsync("log.length === 6");
        string[] log = page.Text("log.join('|')").Split('|');
        Assert.StartsWith("listener:TypeError", log[0]);
        Assert.EndsWith(":true", log[0]);
        Assert.StartsWith("onerror:TypeError", log[1]);
        Assert.Equal("after", log[2]);
        Assert.Equal("unhandled:nobody", log[3]);
        Assert.Equal("listener:RangeError: in a timer:false", log[4]);
        Assert.Equal("onerror:RangeError: in a timer", log[5]);
        Assert.Contains(page.Console, line => line.StartsWith("Error: Uncaught TypeError", StringComparison.Ordinal));
        Assert.Contains("Error: Uncaught (in promise) Error: nobody", page.Console);
    }

    [Fact]
    public async Task TheConsoleFormatsItsArguments()
    {
        using TestPage page = await TestPage.LoadAsync("""
            <script>
            console.log('%s is %d years and %i%%', 'Jane', 42.9, 7, 'extra');
            console.warn({ a: 1, b: 'two', c: [1, 2] }, [3, [4]], null, undefined, () => 1);
            console.error(new TypeError('bad'));
            console.assert(1 === 2, 'not equal');
            console.group('outer'); console.info('inside'); console.groupEnd();
            console.count(); console.count();
            </script>
            """);
        Assert.Equal(
        [
            "Log: Jane is 42 years and 7% extra",
            "Warn: { a: 1, b: 'two', c: [1, 2] } [3, [4]] null undefined [Function: (anonymous)]",
            "Error: TypeError: bad",
            "Error: Assertion failed: not equal",
            "Log: outer",
            "Info:   inside",
            "Info: default: 1",
            "Info: default: 2",
        ], page.Console);
    }

    [Fact]
    public async Task ThePageIsReleasedWithItsTimersPending()
    {
        WeakReference realm = await LoadAndRelease();
        for (int i = 0; i < 5 && realm.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(20);
        }
        Assert.False(realm.IsAlive, "a released page's realm is still reachable");
    }

    private static async Task<WeakReference> LoadAndRelease()
    {
        TestPage page = await TestPage.LoadAsync("""
            <script>
            setInterval(() => {}, 10);
            setTimeout(() => {}, 100000);
            requestAnimationFrame(function again() { requestAnimationFrame(again); });
            </script>
            """);
        var realm = new WeakReference(page.Scripting.Realm);
        await Task.Delay(50);
        page.Dispose();
        return realm;
    }

    [Fact]
    public void APageAndItsFramesPostOneTurnAtATimeSoADrainLeavesRoomForAFrame()
    {
        var host = new QueueHost();
        using var page = new EventLoop();
        using var frame = new EventLoop(agent: page);
        page.Attach(host);
        frame.Attach(host);
        host.Drain();
        var ran = new List<string>();
        page.Queue(() =>
        {
            ran.Add("page");
            Thread.Sleep(EventLoop.TurnBudget * 2);
        });
        frame.Queue(() => ran.Add("frame"));
        Assert.Equal(1, host.Waiting);
        host.Drain();
        Assert.Equal(["page"], ran);
        host.Drain();
        Assert.Equal(["page", "frame"], ran);
    }

    [Fact]
    public void ALoopsFirstTurnWaitsADrainSoThePageShownIsDrawnFirst()
    {
        var host = new QueueHost();
        using var page = new EventLoop();
        bool ran = false;
        page.Queue(() => ran = true);
        page.Attach(host);
        page.Queue(() => { });
        Assert.Equal(1, host.Waiting);
        host.Drain();
        Assert.False(ran);
        host.Drain();
        Assert.True(ran);
    }

    /// <summary>A wake-up waits out the last fraction of a millisecond before a timer is due, instead of turning over it (Memory-Plan ME21).</summary>
    [Fact]
    public async Task ATimerIsWaitedForInAFewTurns()
    {
        using var thread = new EventLoopThread();
        using var page = new EventLoop();
        const int Timers = 20;
        var done = new TaskCompletionSource();
        thread.Post(() =>
        {
            page.Attach(thread);
            int left = Timers;
            void Next()
            {
                if (left-- == 0)
                    done.SetResult();
                else
                    page.SetTimer(Next, 5, repeat: false);
            }
            Next();
        });
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.InRange(page.Turns, Timers, 4 * Timers);
    }

    /// <summary>A host whose posted work waits until <see cref="Drain"/> runs what was posted before it, as the UI thread's dispatcher does before a frame.</summary>
    private sealed class QueueHost : EventLoopHost
    {
        private readonly Queue<Action> _posted = new Queue<Action>();

        public int Waiting => _posted.Count;

        public override void Post(Action work) => _posted.Enqueue(work);

        public override void RequestFrame(Action<double> callback)
        {
        }

        public void Drain()
        {
            for (int count = _posted.Count; count > 0; count--)
                _posted.Dequeue()();
        }
    }
}
