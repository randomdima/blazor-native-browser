using System.Diagnostics;
using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// A page's event loop (WHATWG HTML §8.1.7; Browser-Plan §4.4): tasks run one at a time, each followed by a microtask
/// checkpoint; timers (§8.6) become tasks when due; animation frame callbacks run before a frame is styled and laid out,
/// the rendering steps after.
/// </summary>
/// <remarks>
/// <para>
/// Who runs it changes once (<see cref="Attach"/>). While the page is parsed, off the UI thread and before it is shown,
/// the parser runs it whenever it waits (for a script, for the network: HTML's "spin the event loop"), through
/// <see cref="WorkAvailable"/> and <see cref="RunReady"/>. Once shown, it runs on its <see cref="EventLoopHost"/>'s thread,
/// a turn posted whenever work arrives, so an idle page posts nothing. Between the two nothing runs: the engine reads the
/// document off the UI thread then.
/// </para>
/// <para>
/// A page's frames have loops of their own, their tasks and timers going with their documents, but share their top-level
/// page's microtask queue and script depth (<see cref="ScriptAgent"/>): HTML's one event loop per similar-origin window
/// agent, whose task queues the user agent may pick from as it likes (Browser-Plan §4.4, decided at JF4). They run on the
/// one host thread.
/// </para>
/// <para>
/// <see cref="Queue"/> and the wake-ups are thread-safe; everything else is used on the thread that runs the loop.
/// </para>
/// </remarks>
public sealed class EventLoop : IDisposable
{
    /// <summary>How long a turn on the host's thread may run tasks before it lets a frame be drawn and posts another.</summary>
    public static readonly TimeSpan TurnBudget = TimeSpan.FromMilliseconds(8);

    /// <summary>HTML §8.6's clamp: a timer nested deeper than this waits at least <see cref="NestedMinimumMs"/>.</summary>
    private const int NestingClamp = 5, NestedMinimumMs = 4;

    private readonly Lock _gate = new Lock();
    private readonly Queue<(long Sequence, Action Task)> _tasks = new Queue<(long, Action)>();
    private readonly TimeProvider _time;
    private readonly ITimer _wake;
    private readonly Dictionary<int, TimerEntry> _timers = new Dictionary<int, TimerEntry>();
    private readonly PriorityQueue<TimerEntry, (long Due, long Order)> _due = new PriorityQueue<TimerEntry, (long, long)>();
    private readonly List<FrameCallback> _frames = new List<FrameCallback>();
    private EventLoopHost _host;
    private Action _postedTurn;
    private bool _workSignaled, _frameRequested, _disposed, _renderingWanted, _noUpdates;
    private IDisposable _updates;
    private TaskCompletionSource _work;
    private TimerEntry _runningTimer;
    private int _nextTimerId, _nextFrameId;
    private readonly ScriptAgent _agent;
    private long _armedDue = long.MaxValue;

    /// <param name="agent">A loop whose microtask queue this one shares (a frame's, its parent page's); null for a queue of its own.</param>
    public EventLoop(TimeProvider time = null, EventLoop agent = null)
    {
        _time = time ?? TimeProvider.System;
        _wake = _time.CreateTimer(static loop => ((EventLoop)loop).Wake(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _agent = agent?._agent ?? new ScriptAgent();
        lock (_agent.Loops)
        {
            _agent.Loops.Add(this);
            _agent.LoopsChanged();
        }
    }

    /// <summary>
    /// What a top-level page's loop and its frames' loops share (HTML §8.1.2's agent): the microtask queue, and how deep
    /// script runs, so a checkpoint waits for the outermost script of any of them; and the order of their tasks and
    /// timers, so a turn on the host runs the tasks of all of them in the order they were queued and their due timers in
    /// the order of their due times (a frame's <c>setTimeout(f, 0)</c> before its page's set later, as browsers run them).
    /// </summary>
    private sealed class ScriptAgent
    {
        public MicrotaskQueue Microtasks = new MicrotaskQueue();
        public int ScriptDepth;
        public bool Checkpointing;
        public readonly List<EventLoop> Loops = new List<EventLoop>();

        /// <summary>Snapshots of <see cref="Loops"/> kept until it changes, as every turn and checkpoint walks one: all of
        /// them, and those on <see cref="OnHostOf"/>. Under the lock of <see cref="Loops"/>.</summary>
        public EventLoop[] All, OnHost;
        public EventLoopHost OnHostOf;

        /// <summary>A loop joined, left or was attached to its host.</summary>
        public void LoopsChanged() => (All, OnHost, OnHostOf) = (null, null, null);

        public long Sequence, TimerOrder;

        /// <summary>
        /// The hosts a turn is posted to and has not begun on (under its own lock): one at a time per host, since a turn runs
        /// the tasks of all the agent's loops there. With a turn per loop, one drain of the host's queue ran every loop's
        /// turn, each with a budget of its own, and the frame waited for all of them: jsfiddle's module script, posted
        /// after its page was shown, ran before the page's first frame (4 s on os.net).
        /// </summary>
        public readonly HashSet<EventLoopHost> TurnPosted = new HashSet<EventLoopHost>();
    }

    /// <summary>The microtask queue, set as every realm's <see cref="Realm.Jobs"/> of this loop (and of the loops sharing it).</summary>
    public MicrotaskQueue Microtasks => _ownAfterDispose ?? _agent.Microtasks;

    private MicrotaskQueue _ownAfterDispose;

    /// <summary>The host the loop runs on once its page is shown; null before.</summary>
    public EventLoopHost Host => _host;

    /// <summary>The realm made current while the loop runs work.</summary>
    public Realm Realm { get; set; }

    /// <summary>HTML's "report the exception": an exception out of a task, a microtask or a callback.</summary>
    public Action<Exception> ReportException { get; set; }

    /// <summary>After each microtask checkpoint: the unhandled rejections' notifications (§8.1.7.3's last step).</summary>
    public Action AfterCheckpoint { get; set; }

    /// <summary>
    /// The document's steps of HTML's "update the rendering" (§8.1.7.3) that follow style and layout: the resize and
    /// intersection observations. True when they ran script, which may have changed the page: it then gets another frame.
    /// </summary>
    public Func<bool> RenderingSteps { get; set; }

    /// <summary>Whether a host runs the loop (the page is shown).</summary>
    public bool Attached => _host != null;

    /// <summary>Turns run on the host's thread, and tasks run in all.</summary>
    public long Turns { get; private set; }
    public long TasksRun { get; private set; }

    /// <summary>The time a timer due now would be due at, in <see cref="TimeProvider"/> ticks.</summary>
    public long Now => _time.GetTimestamp();

    // ---- tasks

    /// <summary>Queues a task; from any thread.</summary>
    public void Queue(Action task)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _tasks.Enqueue((Interlocked.Increment(ref _agent.Sequence), task));
        }
        Wake();
    }

    /// <summary>
    /// Runs <paramref name="script"/> as HTML's "run a classic script" brackets it: an exception is reported, and the
    /// microtask checkpoint follows once no script is running (a script that <c>document.write</c>s a nested one does not
    /// drain the queue in between).
    /// </summary>
    public void RunScript(Action script)
    {
        _agent.ScriptDepth++;
        try
        {
            script();
        }
        catch (Exception e)
        {
            Report(e);
        }
        finally
        {
            _agent.ScriptDepth--;
        }
        if (_agent.ScriptDepth == 0)
            PerformMicrotaskCheckpoint();
    }

    /// <summary>HTML §8.1.7.3: the microtask queue run to its end, an exception out of one reported and the rest still run.</summary>
    public void PerformMicrotaskCheckpoint()
    {
        if (_agent.Checkpointing || _disposed)
            return;
        _agent.Checkpointing = true;
        TimerEntry timer = _runningTimer;
        _runningTimer = null;                           // a microtask is no timer's task: it nests nothing (§8.6)
        try
        {
            while (true)
            {
                try
                {
                    if (!_agent.Microtasks.RunOne())
                        break;
                }
                catch (Exception e)
                {
                    Report(e);
                }
            }
            EventLoop[] loops;
            lock (_agent.Loops)
                loops = _agent.Loops.Count == 1 ? null : _agent.All ??= [.. _agent.Loops];
            if (loops == null)
                AfterCheckpoint?.Invoke();
            else
            {
                foreach (EventLoop loop in loops)
                    loop.AfterCheckpoint?.Invoke();
            }
        }
        finally
        {
            _agent.Checkpointing = false;
            _runningTimer = timer;
        }
    }

    private void Report(Exception e)
    {
        try
        {
            ReportException?.Invoke(e);
        }
        catch (Exception)
        {
        }
    }

    // ---- who runs it

    /// <summary>Whether a task waits or a timer is due: the parser's spin of the loop has something to run.</summary>
    public Task WorkAvailable
    {
        get
        {
            lock (_gate)
            {
                if (_workSignaled || _tasks.Count > 0)
                    return Task.CompletedTask;
                _work ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return _work.Task;
            }
        }
    }

    /// <summary>Runs what is ready: due timers and queued tasks, each with its checkpoint. On the parser's flow before the page is shown.</summary>
    public void RunReady() => Turn(budgeted: false);

    /// <summary>The page is shown: the loop runs on <paramref name="host"/>'s thread from now on. Called on that thread.</summary>
    /// <remarks>Its first turn is posted from posted work, so the host runs it a drain later: the page shown is drawn
    /// before the tasks that waited for it, of which one may be long (a script of seconds, on os.net). Work queued
    /// meanwhile joins that turn.</remarks>
    public void Attach(EventLoopHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        Action turn = () => PostedTurn(host);
        lock (_gate)
            (_host, _postedTurn) = (host, turn);
        lock (_agent.Loops)
            _agent.LoopsChanged();
        if (_frames.Count > 0 || _renderingWanted)
            AskFrame();
        if (_renderingWanted)
            FollowUpdates();
        lock (_agent.TurnPosted)
        {
            if (!_agent.TurnPosted.Add(host))
                return;
        }
        host.Post(() => host.Post(turn));
    }

    private void Wake()
    {
        EventLoopHost host;
        Action turn;
        lock (_gate)
        {
            if (_disposed)
                return;
            (host, turn) = (_host, _postedTurn);
            if (host == null)
            {
                _workSignaled = true;
                TaskCompletionSource work = _work;
                _work = null;
                work?.TrySetResult();
                return;
            }
        }
        lock (_agent.TurnPosted)
        {
            if (!_agent.TurnPosted.Add(host))
                return;
        }
        host.Post(turn);
    }

    private void PostedTurn(EventLoopHost host)
    {
        lock (_agent.TurnPosted)
            _agent.TurnPosted.Remove(host);
        // The turn is the agent's: a loop disposed since it posted (its frame removed) hands it to one still there.
        EventLoop runner = this;
        if (_disposed)
        {
            lock (_agent.Loops)
                runner = _agent.Loops.Find(l => l._host == host && !l._disposed);
        }
        runner?.Turn(budgeted: true);
    }

    /// <summary>
    /// Runs due timers and queued tasks. On the host (<paramref name="budgeted"/>), the tasks of every loop of the agent on
    /// that host, oldest first, for up to <see cref="TurnBudget"/>; on the parser's flow, this loop's alone.
    /// </summary>
    private void Turn(bool budgeted)
    {
        lock (_gate)
            _workSignaled = false;
        if (_disposed)
            return;
        EventLoop[] loops = budgeted ? OnSameHost() : [this];
        if (budgeted)
            Turns++;
        long start = Stopwatch.GetTimestamp();
        QueueDueTimers(loops);
        while (!_disposed && Next(loops) is ({ } loop, { } task))
        {
            loop.RunTask(task);
            if (budgeted && Stopwatch.GetElapsedTime(start) > TurnBudget)
                break;
        }
        foreach (EventLoop loop in loops)
            loop.ArmWake();
        foreach (EventLoop loop in loops)
        {
            bool more;
            lock (loop._gate)
                more = loop._tasks.Count > 0 && !loop._disposed;
            if (more)
            {
                loop.Wake();
                break;
            }
        }
    }

    /// <summary>The agent's loops that run on this loop's host now, this one included; not to be changed.</summary>
    private EventLoop[] OnSameHost()
    {
        lock (_agent.Loops)
        {
            if (_agent.OnHost == null || _agent.OnHostOf != _host)
                (_agent.OnHost, _agent.OnHostOf) = ([.. _agent.Loops.Where(l => l._host == _host && !l._disposed)], _host);
            return _agent.OnHost;
        }
    }

    /// <summary>The oldest queued task among <paramref name="loops"/>, taken from its loop's queue.</summary>
    private static (EventLoop Loop, Action Task) Next(EventLoop[] loops)
    {
        EventLoop oldest = null;
        long sequence = long.MaxValue;
        foreach (EventLoop loop in loops)
        {
            lock (loop._gate)
            {
                if (!loop._disposed && loop._tasks.TryPeek(out var head) && head.Sequence < sequence)
                    (oldest, sequence) = (loop, head.Sequence);
            }
        }
        if (oldest == null)
            return default;
        lock (oldest._gate)
            return oldest._tasks.TryDequeue(out var task) ? (oldest, task.Task) : default;
    }

    private void RunTask(Action task)
    {
        Realm previous = Realm.CurrentOrNull;
        if (Realm != null)
            Realm.Current = Realm;
        try
        {
            TasksRun++;
            RunScript(task);
        }
        finally
        {
            Realm.Current = previous;
        }
    }

    // ---- timers (HTML §8.6)

    private sealed class TimerEntry(EventLoop loop, int id, Action callback, int timeoutMs, bool repeat)
    {
        public readonly int Id = id;
        public readonly Action Callback = callback;
        public readonly int TimeoutMs = timeoutMs;
        public readonly bool Repeat = repeat;
        /// <summary>The timer nesting level of the task that runs it.</summary>
        public int Nesting;
        public long Due;
        public bool Cleared;

        /// <summary>Its task.</summary>
        public void Run() => loop.RunTimer(this);
    }

    /// <summary>
    /// The timer initialization steps: <paramref name="callback"/> runs as a task once <paramref name="timeoutMs"/> has
    /// passed (at least 4 ms when nested more than five deep), again every time for <paramref name="repeat"/>; the id is
    /// greater than zero and unique among the loop's timers.
    /// </summary>
    public int SetTimer(Action callback, int timeoutMs, bool repeat)
    {
        var entry = new TimerEntry(this, ++_nextTimerId, callback, Math.Max(0, timeoutMs), repeat);
        _timers.Add(entry.Id, entry);
        Schedule(entry, _runningTimer?.Nesting ?? 0);
        return entry.Id;
    }

    public void ClearTimer(int id)
    {
        if (_timers.Remove(id, out TimerEntry entry))
            entry.Cleared = true;
    }

    /// <summary>How many timers are set and not cleared.</summary>
    public int TimerCount => _timers.Count;

    private void Schedule(TimerEntry entry, int nesting)
    {
        int timeout = nesting > NestingClamp && entry.TimeoutMs < NestedMinimumMs ? NestedMinimumMs : entry.TimeoutMs;
        entry.Nesting = nesting + 1;
        entry.Due = _time.GetTimestamp() + (long)(timeout * (double)_time.TimestampFrequency / 1000);
        _due.Enqueue(entry, (entry.Due, Interlocked.Increment(ref _agent.TimerOrder)));
        if (entry.Due < _armedDue)
            ArmWake();
    }

    /// <summary>
    /// Due timers become tasks, in the order of their due times and, for equal ones, of their setting, across
    /// <paramref name="loops"/>: each queued in its own loop, after what that loop has queued already.
    /// </summary>
    private static void QueueDueTimers(EventLoop[] loops)
    {
        while (true)
        {
            EventLoop first = null;
            (long Due, long Order) firstKey = (long.MaxValue, long.MaxValue);
            foreach (EventLoop loop in loops)
            {
                if (loop._disposed)
                    continue;
                while (loop._due.TryPeek(out TimerEntry cleared, out _) && cleared.Cleared)
                    loop._due.Dequeue();
                if (loop._due.TryPeek(out _, out (long Due, long Order) key) && key.Due <= loop._time.GetTimestamp() && key.CompareTo(firstKey) < 0)
                    (first, firstKey) = (loop, key);
            }
            if (first == null)
                return;
            TimerEntry entry = first._due.Dequeue();
            lock (first._gate)
                first._tasks.Enqueue((Interlocked.Increment(ref first._agent.Sequence), entry.Run));
        }
    }

    private void RunTimer(TimerEntry entry)
    {
        if (entry.Cleared)
            return;
        if (!entry.Repeat)
            _timers.Remove(entry.Id);
        _runningTimer = entry;
        try
        {
            entry.Callback();
        }
        finally
        {
            _runningTimer = null;
            if (entry.Repeat && !entry.Cleared && !_disposed)
                Schedule(entry, entry.Nesting);
        }
    }

    private void ArmWake()
    {
        if (_disposed)
            return;
        while (_due.TryPeek(out TimerEntry first, out _) && first.Cleared)
            _due.Dequeue();
        if (!_due.TryPeek(out _, out (long Due, long Order) key))
        {
            _armedDue = long.MaxValue;
            _wake.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }
        _armedDue = key.Due;
        // A timer waits whole milliseconds and drops a fraction: rounded down, the turns before the last one's end would
        // find nothing due and follow each other without a pause.
        double wait = Math.Ceiling(_time.GetElapsedTime(_time.GetTimestamp(), key.Due).TotalMilliseconds);
        _wake.Change(wait > 0 ? TimeSpan.FromMilliseconds(wait) : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    // ---- animation frames (HTML §8.10.1)

    private sealed class FrameCallback(int id, Action<double> callback)
    {
        public readonly int Id = id;
        public readonly Action<double> Callback = callback;
        public bool Cancelled;
    }

    /// <summary>Whether an animation frame callback waits for the next frame: the page animates by script.</summary>
    public bool Animating => _frames.Count > 0;

    /// <summary>Runs <paramref name="callback"/> before the next frame, with the frame's time on <see cref="Stopwatch"/>'s clock in ms.</summary>
    public int RequestAnimationFrame(Action<double> callback)
    {
        var entry = new FrameCallback(++_nextFrameId, callback);
        _frames.Add(entry);
        if (_host != null)
            AskFrame();
        return entry.Id;
    }

    public void CancelAnimationFrame(int id)
    {
        int at = _frames.FindIndex(f => f.Id == id);
        if (at < 0)
            return;
        _frames[at].Cancelled = true;
        _frames.RemoveAt(at);
    }

    private void AskFrame()
    {
        if (_frameRequested || _disposed)
            return;
        _frameRequested = true;
        _host.RequestFrame(RunFrame);
    }

    /// <summary>"Run the animation frame callbacks": those asked for before this frame; those they ask for wait for the next.</summary>
    private void RunFrame(double now)
    {
        _frameRequested = false;
        if (_disposed)
            return;
        RunFrameCallbacks(now);
        if (_noUpdates && _renderingWanted)
            RunRenderingSteps();
    }

    private void RunFrameCallbacks(double now)
    {
        if (_frames.Count == 0)
            return;
        FrameCallback[] callbacks = [.. _frames];
        _frames.Clear();
        Realm previous = Realm.CurrentOrNull;
        if (Realm != null)
            Realm.Current = Realm;
        try
        {
            foreach (FrameCallback callback in callbacks)
            {
                if (!callback.Cancelled)
                    RunScript(() => callback.Callback(now));
            }
        }
        finally
        {
            Realm.Current = previous;
        }
    }

    // ---- the rendering steps after layout

    /// <summary>
    /// A rendering update is wanted (an observation began): a frame is asked for, and from now on the
    /// <see cref="RenderingSteps"/> follow each update of the host's view; with a host that has none, they run after the
    /// frame callbacks of the frames asked for this way.
    /// </summary>
    public void RequestRendering()
    {
        if (_disposed)
            return;
        _renderingWanted = true;
        if (_host == null)
            return;
        FollowUpdates();
        AskFrame();
    }

    private void FollowUpdates()
    {
        if (_updates != null || _noUpdates)
            return;
        _updates = _host.OnUpdated(AfterUpdate);
        _noUpdates = _updates == null;
    }

    private void AfterUpdate()
    {
        if (!_disposed)
            RunRenderingSteps();
    }

    private void RunRenderingSteps()
    {
        _renderingWanted = false;
        if (RenderingSteps is not { } steps)
            return;
        Realm previous = Realm.CurrentOrNull;
        if (Realm != null)
            Realm.Current = Realm;
        bool ranScript;
        try
        {
            ranScript = steps();
        }
        finally
        {
            Realm.Current = previous;
        }
        if (ranScript && !_disposed)
        {
            _renderingWanted = true;
            AskFrame();
        }
    }

    /// <summary>The page is gone: nothing more runs, its timers and frames forgotten.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _tasks.Clear();
            _work?.TrySetResult();
            _work = null;
        }
        _wake.Dispose();
        foreach (TimerEntry entry in _timers.Values)
            entry.Cleared = true;
        _timers.Clear();
        _due.Clear();
        _frames.Clear();
        _updates?.Dispose();
        (_updates, RenderingSteps) = (null, null);
        // The loop outlives the page while its host still holds a posted turn or a frame request (the UI thread's queue,
        // a test's loop thread): nothing it keeps may reach the page's realm (found by NoRealmOutlivesItsPageAcrossNavigations).
        (Realm, ReportException, AfterCheckpoint, _ownAfterDispose) = (null, null, null, new MicrotaskQueue());
        lock (_agent.Loops)
        {
            _agent.Loops.Remove(this);
            _agent.LoopsChanged();
            if (_agent.Loops.Count == 0)
                _agent.Microtasks = new MicrotaskQueue();
        }
    }

    public bool IsDisposed => _disposed;
}
