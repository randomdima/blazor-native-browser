using System.Diagnostics;
using System.Globalization;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// Memory given back after a navigation (Memory-Plan ME1): an idle page allocates too little to start a full collection,
/// so what a page left held stays committed until the next heavy page. Once a tab's page left was unloaded and every
/// page is idle, two background full collections <see cref="Settle"/> apart, then an aggressive one (blocking,
/// compacting, decommitting), give it back to the system. After them, and once a page shown has loaded and gone idle, so
/// does <see cref="NativeHeap.Trim"/> with the native memory its scripts' compilation freed.
/// </summary>
/// <remarks>
/// <para>
/// Idle means: no tab loading (<see cref="Navigating"/>), every page shown past its <c>load</c> event and asking for no
/// animation frame (a page still loading or animating <see cref="BusyWait"/> after the page was left no longer counts),
/// and no press or key in a page for <see cref="Quiet"/>, which must also have passed since the page was left or the last
/// of these was seen. The three collections run as work posted to the UI thread, so never inside a page's task, frame or
/// input handling, each only while the pages are still idle. It is the browser's own policy, in code: the process's GC
/// configuration is not touched (Memory-Plan §8).
/// </para>
/// <para>
/// Two full collections before the aggressive one, as a page left is freed by none at first: the first after it finds
/// its objects still reachable from objects waiting for their finalizers (measured: 433 MiB of heap before and after it,
/// whether blocking, forced or aggressive), and only the next frees them (40 MiB). Both run in the background, so the only
/// pause is the aggressive one's, which compacts what is left: about 1 ms a MiB of it (57 ms for 40 MiB, 717 ms for
/// YouTube's 738). So it runs only when the second left at least as much of the committed heap free as live; otherwise
/// the pause would cost more than it gives back, and the page shown reuses that memory as it allocates.
/// </para>
/// <para>
/// A page shown in a tab that left none (the first of a tab) starts no collection, only the trim, which pauses nothing: it
/// runs off the UI thread in a few milliseconds.
/// </para>
/// </remarks>
public sealed class LeftPageCollector : IDisposable
{
    /// <summary>How long every page must have been idle before the first collection.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    /// <summary>How long after each background collection the next one runs: the finalizers it queued have run by then.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    /// <summary>How long a shown page that is still loading or animating holds the collection back.</summary>
    public static readonly TimeSpan BusyWait = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);

    private readonly PageScripts _scripts;
    private readonly bool _enabled;
    private SynchronizationContext _ui;
    private Timer _timer;
    private long _quietSince, _since;
    private bool _left;
    private int _backgrounds;
    private long _workingSet;
    private bool _disposed;

    /// <param name="scripts">The pages' scripts, for their loading and input; any other (scripts off) has neither.</param>
    /// <param name="enabled">False (<c>--Browser:CollectLeftPages=false</c>) for measuring without it.</param>
    public LeftPageCollector(IPageScripts scripts, bool enabled)
        => (_scripts, _enabled) = (scripts as PageScripts, enabled);

    /// <summary>Whether a tab is loading a page; set by the browser's page, which knows the tabs.</summary>
    public Func<bool> Navigating { get; set; }

    /// <summary>Rounds ended once the pages were idle, each with the aggressive collection or the memory kept: for the tests.</summary>
    public int Rounds { get; private set; }

    /// <summary>The native heap given back, after a round or a page's load: for the tests.</summary>
    internal int Trims => Volatile.Read(ref _trims);

    private int _trims;

    /// <summary>
    /// A page is about to be shown, under the UI thread's dispatcher: where the checks are posted, as a page left is
    /// unloaded while the engine resolves its frame, which runs with no synchronization context. The native heap is
    /// trimmed once the pages are idle.
    /// </summary>
    public void Showing()
    {
        _ui ??= SynchronizationContext.Current;
        if (_timer == null)
            Wait();
    }

    /// <summary>A tab's page was left and unloaded, on the UI thread: the collections wait for every page to be idle.</summary>
    public void PageLeft()
    {
        _left = true;
        _backgrounds = 0;
        Wait();
    }

    private void Wait()
    {
        if (!_enabled || _disposed || _ui == null)
            return;
        _quietSince = _since = Stopwatch.GetTimestamp();
        _timer ??= new Timer(_ => _ui?.Post(_ => Check(), null));
        _timer.Change(Poll, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The browser has ended: no collection follows the pages it leaves.</summary>
    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _timer = null;
    }

    private void Check()
    {
        if (_timer == null)
            return;
        long now = Stopwatch.GetTimestamp();
        if (Navigating?.Invoke() == true || _scripts?.AnyBusy == true && Stopwatch.GetElapsedTime(_since, now) < BusyWait)
            _quietSince = now;
        if (_scripts?.LastActivation is long activation && activation > _quietSince)
            _quietSince = activation;
        if (Stopwatch.GetElapsedTime(_quietSince, now) < Quiet)
        {
            _timer.Change(Poll, Timeout.InfiniteTimeSpan);
            return;
        }
        if (_left && _backgrounds < 2)
        {
            if (_backgrounds == 0)
                _workingSet = Environment.WorkingSet;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
            _backgrounds++;
            _timer.Change(Settle, Timeout.InfiniteTimeSpan);
            return;
        }
        _timer.Dispose();
        _timer = null;
        if (_left)
            Collect();
        _left = false;
        ThreadPool.QueueUserWorkItem(static collector => collector.Trim(), this, preferLocal: false);
    }

    private void Trim()
    {
        if (NativeHeap.CanTrim)
        {
            long workingSet = Environment.WorkingSet, start = Stopwatch.GetTimestamp();
            NativeHeap.Trim();
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"browser: native heap trimmed in {ms:F1} ms: working set {workingSet >> 20} -> {Environment.WorkingSet >> 20} MiB"));
        }
        Interlocked.Increment(ref _trims);
    }

    private void Collect()
    {
        Rounds++;
        // A background collection's own heap size counts what it then swept; what is allocated now is what lives.
        long live = GC.GetTotalMemory(forceFullCollection: false), committed = GC.GetGCMemoryInfo().TotalCommittedBytes;
        if (committed - live < live)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"browser: memory kept after a navigation: GC heap {live >> 20} MiB of {committed >> 20} committed, less free than live"));
            return;
        }
        long start = Stopwatch.GetTimestamp();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"browser: memory given back after a navigation, the aggressive collection {ms:F0} ms: working set {_workingSet >> 20} -> {Environment.WorkingSet >> 20} MiB, GC heap {live >> 20} -> {GC.GetTotalMemory(false) >> 20} MiB, committed {committed >> 20} -> {GC.GetGCMemoryInfo().TotalCommittedBytes >> 20} MiB, {_scripts?.LeftRealmsAlive ?? 0} realms of pages left alive"));
    }
}
