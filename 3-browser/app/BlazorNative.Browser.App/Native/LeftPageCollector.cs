using System.Diagnostics;
using System.Globalization;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// The browser's garbage collection policy (Memory-Plan ME1, ME15, §8): an idle page allocates too little to start a full
/// collection, so what a page left held, and what a load left behind, stay committed until the next heavy page. Once every
/// page is idle, background full collections and then an aggressive one (blocking, compacting, decommitting) give it
/// back to the system, and <see cref="NativeHeap.Trim"/> the native memory its scripts' compilation freed.
/// </summary>
/// <remarks>
/// <para>
/// Idle means: no tab loading (<see cref="Navigating"/>), every page shown past its <c>load</c> event and asking for no
/// animation frame (a page still loading or animating <see cref="BusyWait"/> after the page was left no longer counts),
/// and no press or key in a page for <see cref="Quiet"/>, which must also have passed since the page was left or the last
/// of these was seen. The collections run as work posted to the UI thread, so never inside a page's task, frame or
/// input handling, each only while the pages are still idle.
/// </para>
/// <para>
/// After a page left there are two background collections before the aggressive one: the first finds the page's objects
/// still reachable from objects waiting for their finalizers (433 MiB of heap before and after it, whether blocking,
/// forced or aggressive), and only the next frees them (40 MiB). After a tab's first load one is enough: what it leaves
/// is mostly plain buffers.
/// </para>
/// <para>
/// The only pause is the aggressive collection's, about 1 ms a MiB of what lives with the workstation GC and a third of
/// that with the server GC the desktop runs (<see cref="Pays"/>).
/// </para>
/// <para>
/// Where the GC has no concurrent collection (os.net), every full collection is a pause: one runs after a page left,
/// which there frees it, and nothing more, neither after a first load nor an aggressive one (Tech-Debt B11).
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

    /// <summary>The most that may live for an aggressive collection to run for less than half the heap: a pause of about 0.3 s
    /// with the workstation GC.</summary>
    internal const long LiveCap = 300L << 20;

    /// <summary>The least free memory an aggressive collection is worth.</summary>
    internal const long WorthFreeing = 48L << 20;

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);

    private readonly PageScripts _scripts;
    private readonly bool _enabled;
    private readonly IGarbageCollector _gc;
    private SynchronizationContext _ui;
    private Timer _timer;
    private long _quietSince, _since;
    private bool _left;
    private int _collections;
    private long _workingSet;
    private bool _disposed;

    /// <param name="scripts">The pages' scripts, for their loading and input; any other (scripts off) has neither.</param>
    /// <param name="enabled">False (<c>--Browser:CollectLeftPages=false</c>) for measuring without it.</param>
    public LeftPageCollector(IPageScripts scripts, bool enabled)
        : this(scripts, enabled, new ProcessGarbageCollector())
    {
    }

    internal LeftPageCollector(IPageScripts scripts, bool enabled, IGarbageCollector gc)
        => (_scripts, _enabled, _gc) = (scripts as PageScripts, enabled, gc);

    /// <summary>Whether a tab is loading a page; set by the browser's page, which knows the tabs.</summary>
    public Func<bool> Navigating { get; set; }

    /// <summary>Rounds of collections ended once the pages were idle, each with the aggressive collection or the memory kept: for the tests.</summary>
    public int Rounds { get; private set; }

    /// <summary>The native heap given back, after a round or a page's load: for the tests.</summary>
    internal int Trims => Volatile.Read(ref _trims);

    private int _trims;

    /// <summary>
    /// A page is about to be shown, under the UI thread's dispatcher: where the checks are posted, as a page left is
    /// unloaded while the engine resolves its frame, which runs with no synchronization context. What its load leaves is
    /// given back once the pages are idle.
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
        _collections = 0;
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
        if (_collections < Collections(_left))
        {
            if (_collections == 0)
                _workingSet = Environment.WorkingSet;
            _gc.CollectFull();
            _collections++;
            _timer.Change(Settle, Timeout.InfiniteTimeSpan);
            return;
        }
        _timer.Dispose();
        _timer = null;
        if (_collections > 0)
            EndRound();
        _left = false;
        _collections = 0;
        ThreadPool.QueueUserWorkItem(static collector => collector.Trim(), this, preferLocal: false);
    }

    /// <summary>How many full collections come before a round's end.</summary>
    private int Collections(bool left) => _gc.Concurrent ? left ? 2 : 1 : left ? 1 : 0;

    /// <summary>
    /// Whether an aggressive collection gives back enough for its pause: at least <see cref="WorthFreeing"/> free with at
    /// most <see cref="LiveCap"/> living, or after a page left, as much free as living, however much lives.
    /// </summary>
    internal static bool Pays(long live, long committed, bool left)
    {
        long free = committed - live;
        return free >= WorthFreeing && live <= LiveCap || left && free >= live;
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

    private void EndRound()
    {
        Rounds++;
        string after = _left ? "a navigation" : "a load";
        // A background collection's own heap size counts what it then swept; what is allocated now is what lives.
        long live = _gc.Live, committed = _gc.Committed;
        if (!_gc.Concurrent || !Pays(live, committed, _left))
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"browser: memory kept after {after}: GC heap {live >> 20} MiB of {committed >> 20} committed, {(_gc.Concurrent ? "the pause would cost more than it gives back" : "no concurrent collection")}"));
            return;
        }
        long start = Stopwatch.GetTimestamp();
        _gc.CollectAggressively();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"browser: memory given back after {after}, the aggressive collection {ms:F0} ms: working set {_workingSet >> 20} -> {Environment.WorkingSet >> 20} MiB, GC heap {live >> 20} -> {_gc.Live >> 20} MiB, committed {committed >> 20} -> {_gc.Committed >> 20} MiB, {_scripts?.LeftRealmsAlive ?? 0} realms of pages left alive"));
    }
}
