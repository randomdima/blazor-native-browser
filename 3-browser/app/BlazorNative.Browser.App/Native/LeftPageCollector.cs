using System.Diagnostics;
using System.Globalization;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// The browser's garbage collection policy (Memory-Plan ME1, ME15, ME20, ME26, §8): an idle page allocates too little to start a full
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
/// After a page left there are at least two background collections before the aggressive one: the first finds the page's
/// objects still reachable from objects waiting for their finalizers (433 MiB of heap before and after it, whether
/// blocking, forced or aggressive), and only the next frees them (40 MiB). After a heavy page those have finalizable
/// objects of their own, so there are more, <see cref="MostCollections"/> in all, while a realm of a page left lives or
/// the last one freed <see cref="WorthFreeing"/>. After a tab's first load one is enough: what it leaves is mostly plain
/// buffers.
/// </para>
/// <para>
/// A script's code cache image is saved seconds after its page's load, and what it is made from is garbage only then (up
/// to a third of the heap): a round that ends before that is followed by another once the images are saved, like that
/// after a load.
/// </para>
/// <para>
/// A page left open and idle allocates too, into a gen0 budget it takes minutes to fill, which stays committed: after a
/// round the heap is watched, and once <see cref="OpenPageAllocation"/> has been allocated another follows, like that after
/// a load, <see cref="OpenPageInterval"/> after the last at the soonest. As the person may be at that page, idle is
/// stricter for it: a busy page holds it back however long, and so do any input, a pointer's move and the wheel too, more
/// than <see cref="MostFrames"/> frames drawn and more than <see cref="WorkingAllocation"/> allocated within
/// <see cref="Quiet"/> (scrolling, a CSS animation, a script at work between its frames). Nothing plays media yet; what
/// plays it must hold this back as well, whether or not the window draws its frames (Tech-Debt W28).
/// </para>
/// <para>
/// The only pause is the aggressive collection's, about 1 ms a MiB of what lives with the workstation GC and a third of
/// that with the server GC the desktop runs (<see cref="Pays"/>).
/// </para>
/// <para>
/// Where the GC has no concurrent collection (os.net), every full collection is a pause: one runs after a page left,
/// which there frees it, and nothing more, neither after a first load or on a page left open nor an aggressive one (Tech-Debt B11).
/// </para>
/// </remarks>
public sealed class LeftPageCollector : IDisposable
{
    /// <summary>How long every page must have been idle before the first collection.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    /// <summary>How long after each background collection the next one runs: the finalizers it queued have run by then.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    /// <summary>How long a shown page that is still loading or animating, or an image the code cache has yet to save, holds the collection back.</summary>
    public static readonly TimeSpan BusyWait = TimeSpan.FromSeconds(30);

    /// <summary>The least free memory an aggressive collection is worth, or another background one after a page left.</summary>
    internal const long WorthFreeing = 48L << 20;

    /// <summary>The most background collections after a page left.</summary>
    internal const int MostCollections = 5;

    /// <summary>What an open page allocates since the last round before it is collected again.</summary>
    internal const long OpenPageAllocation = 150L << 20;

    /// <summary>The least time from a round to one for a page left open: at most one pause of some tens of ms in it.</summary>
    public static readonly TimeSpan OpenPageInterval = TimeSpan.FromSeconds(30);

    /// <summary>The most frames drawn in <see cref="Quiet"/> for a page left open to be idle: a clock or a caret, not an animation.</summary>
    internal const int MostFrames = 30;

    /// <summary>The most allocated in <see cref="Quiet"/> for a page left open to be idle: above a timer's work (17 MiB at once on YouTube), below a script's that runs on.</summary>
    internal const long WorkingAllocation = 40L << 20;

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);

    private readonly PageScripts _scripts;
    private readonly bool _enabled;
    private readonly IGarbageCollector _gc;
    private readonly Func<bool> _savingCode;
    private SynchronizationContext _ui;
    private Timer _timer, _watch;
    private long _quietSince, _since;
    private bool _left, _afterSaving, _open;
    private long _roundEnded, _allocated, _quietAllocated;
    private int _frames, _quietFrames;
    private int _collections;
    private long _workingSet, _liveBefore;
    private bool _disposed;

    /// <param name="scripts">The pages' scripts, for their loading and input; any other (scripts off) has neither.</param>
    /// <param name="enabled">False (<c>--Browser:CollectLeftPages=false</c>) for measuring without it.</param>
    public LeftPageCollector(IPageScripts scripts, bool enabled)
        : this(scripts, enabled, new ProcessGarbageCollector(), static () => ScriptCompiler.CodeCachePending)
    {
    }

    /// <param name="savingCode">Whether the code cache has images still to save.</param>
    internal LeftPageCollector(IPageScripts scripts, bool enabled, IGarbageCollector gc, Func<bool> savingCode)
        => (_scripts, _enabled, _gc, _savingCode) = (scripts as PageScripts, enabled, gc, savingCode);

    /// <summary>Whether a tab is loading a page; set by the browser's page, which knows the tabs.</summary>
    public Func<bool> Navigating { get; set; }

    /// <summary><see cref="OpenPageInterval"/>, shorter for the tests.</summary>
    internal TimeSpan OpenPageWait { get; init; } = OpenPageInterval;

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
        if (_timer != null && !_open)
            return;
        (_open, _collections) = (false, 0);
        Wait();
    }

    /// <summary>The window drew a frame, on the UI thread.</summary>
    public void FrameDrawn() => _frames++;

    /// <summary>A tab's page was left and unloaded, on the UI thread: the collections wait for every page to be idle.</summary>
    public void PageLeft()
    {
        (_left, _afterSaving, _open) = (true, false, false);
        _collections = 0;
        Wait();
    }

    private void Wait()
    {
        if (!_enabled || _disposed || _ui == null)
            return;
        _watch?.Dispose();
        _watch = null;
        _since = Stopwatch.GetTimestamp();
        QuietFrom(_since);
        _timer ??= new Timer(_ => _ui?.Post(_ => Check(), null));
        _timer.Change(Poll, Timeout.InfiniteTimeSpan);
    }

    private void QuietFrom(long timestamp) => (_quietSince, _quietFrames, _quietAllocated) = (timestamp, _frames, _gc.Allocated);

    /// <summary>After a round: what the pages shown allocate from here on is counted, off the UI thread, until it is worth another.</summary>
    private void WatchOpenPages()
    {
        (_roundEnded, _allocated) = (Stopwatch.GetTimestamp(), _gc.Allocated);
        if (!_gc.Concurrent)
            return;
        _watch = new Timer(_ =>
        {
            if (OpenPageDue())
                _ui.Post(_ => CollectOpenPage(), null);
        }, null, OpenPageWait / 6, OpenPageWait / 6);
    }

    private bool OpenPageDue()
        => _gc.Allocated - _allocated >= OpenPageAllocation && Stopwatch.GetElapsedTime(_roundEnded) >= OpenPageWait;

    private void CollectOpenPage()
    {
        // Posted before a page was shown or left, or a second time.
        if (_watch == null || !OpenPageDue())
            return;
        _open = true;
        Wait();
    }

    /// <summary>Whether a page left open is in use, animates or works, as far as its last <see cref="Quiet"/> shows.</summary>
    private bool OpenPageBusy()
        => _scripts?.AnyBusy == true || _frames - _quietFrames > MostFrames || _gc.Allocated - _quietAllocated > WorkingAllocation;

    /// <summary>The browser has ended: no collection follows the pages it leaves.</summary>
    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _timer = null;
        _watch?.Dispose();
        _watch = null;
    }

    private void Check()
    {
        if (_timer == null)
            return;
        long now = Stopwatch.GetTimestamp();
        bool busy = _open ? OpenPageBusy() : Stopwatch.GetElapsedTime(_since, now) < BusyWait && (_scripts?.AnyBusy == true || _afterSaving && _savingCode());
        if (busy || Navigating?.Invoke() == true)
            QuietFrom(now);
        if ((_open ? _scripts?.LastInput : _scripts?.LastActivation) is long input && input > _quietSince)
            QuietFrom(input);
        if (Stopwatch.GetElapsedTime(_quietSince, now) < Quiet)
        {
            _timer.Change(Poll, Timeout.InfiniteTimeSpan);
            return;
        }
        if (CollectsAgain())
        {
            if (_collections == 0)
                _workingSet = Environment.WorkingSet;
            _liveBefore = _gc.Live;
            _gc.CollectFull();
            _collections++;
            _timer.Change(Settle, Timeout.InfiniteTimeSpan);
            return;
        }
        _timer.Dispose();
        _timer = null;
        bool saving = _gc.Concurrent && !_afterSaving && !_open && _savingCode();
        if (_collections > 0)
            EndRound();
        (_left, _afterSaving, _open) = (false, saving, false);
        _collections = 0;
        if (saving)
            Wait();
        else
            WatchOpenPages();
        ThreadPool.QueueUserWorkItem(static collector => collector.Trim(), this, preferLocal: false);
    }

    /// <summary>Whether another full collection comes before the round's end.</summary>
    private bool CollectsAgain()
    {
        if (!_gc.Concurrent)
            return _left && _collections == 0;
        if (_collections < (_left ? 2 : 1))
            return true;
        return _left && _collections < MostCollections && (_scripts?.LeftRealmsAlive > 0 || _liveBefore - _gc.Live >= WorthFreeing);
    }

    /// <summary>
    /// Whether an aggressive collection gives back enough for its pause: at least <see cref="WorthFreeing"/> free with at
    /// most <paramref name="liveCap"/> living, or after a page left, as much free as living, however much lives.
    /// </summary>
    internal static bool Pays(long live, long committed, long liveCap, bool left)
    {
        long free = committed - live;
        return free >= WorthFreeing && live <= liveCap || left && free >= live;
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
        string after = _left ? "a navigation" : _afterSaving ? "the code cache's saves" : _open ? "a page left open allocated" : "a load";
        // A background collection's own heap size counts what it then swept; what is allocated now is what lives.
        long live = _gc.Live, committed = _gc.Committed;
        if (!_gc.Concurrent || !Pays(live, committed, _gc.LiveCap, _left))
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"browser: memory kept after {after}: GC heap {live >> 20} MiB of {committed >> 20} committed, {(_gc.Concurrent ? "the pause would cost more than it gives back" : "no concurrent collection")}"));
            return;
        }
        long start = Stopwatch.GetTimestamp();
        _gc.CollectAggressively();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"browser: memory given back after {after}, {_collections} background and the aggressive collection {ms:F0} ms: working set {_workingSet >> 20} -> {Environment.WorkingSet >> 20} MiB, GC heap {live >> 20} -> {_gc.Live >> 20} MiB, committed {committed >> 20} -> {_gc.Committed >> 20} MiB, {_scripts?.LeftRealmsAlive ?? 0} realms of pages left alive"));
    }
}
