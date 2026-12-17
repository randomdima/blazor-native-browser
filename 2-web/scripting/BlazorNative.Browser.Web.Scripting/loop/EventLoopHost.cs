using System.Collections.Concurrent;
using System.Diagnostics;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// Where a shown page's event loop runs (Browser-Plan §4.4): the thread its work is posted to, the document's thread,
/// the frames <c>requestAnimationFrame</c> waits for, and the updates of the page's view the rendering steps follow.
/// </summary>
public abstract class EventLoopHost
{
    /// <summary>Runs <paramref name="work"/> later on the host's thread; callable from any thread.</summary>
    public abstract void Post(Action work);

    /// <summary>
    /// Runs <paramref name="callback"/> once on the host's thread before the next frame is styled and laid out, with the
    /// frame's time in milliseconds on <see cref="Stopwatch"/>'s clock. Called on the host's thread.
    /// </summary>
    public abstract void RequestFrame(Action<double> callback);

    /// <summary>
    /// Runs <paramref name="callback"/> on the host's thread after each update of the page's view (its style, layout and
    /// paint brought up to date for a frame), until the result is disposed. Null when the host has no such updates: the
    /// loop then runs its rendering steps after the frame callbacks of the frames it asks for.
    /// </summary>
    public virtual IDisposable OnUpdated(Action callback) => null;

    /// <summary>A host over a UI framework's synchronization context, its frame callbacks and, where it has one, its view's updates.</summary>
    public static EventLoopHost Of(SynchronizationContext context, Action<Action<double>> requestFrame, Func<Action, IDisposable> onUpdated = null)
        => new ContextHost(context ?? throw new ArgumentNullException(nameof(context)), requestFrame ?? throw new ArgumentNullException(nameof(requestFrame)), onUpdated);

    private sealed class ContextHost(SynchronizationContext context, Action<Action<double>> requestFrame, Func<Action, IDisposable> onUpdated) : EventLoopHost
    {
        public override void Post(Action work) => context.Post(static state => ((Action)state)(), work);

        public override void RequestFrame(Action<double> callback) => requestFrame(callback);

        public override IDisposable OnUpdated(Action callback) => onUpdated?.Invoke(callback);
    }

    internal static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
}

/// <summary>
/// Work run on a host's thread whose awaits come back to it (a frame's document fetched, parsed and its scripts run while
/// its page is shown): each continuation is posted to the host, so it runs there between the page's tasks, never beside them.
/// </summary>
internal sealed class HostSynchronizationContext(EventLoopHost host) : SynchronizationContext
{
    /// <summary>Starts <paramref name="work"/> on <paramref name="host"/>'s thread under such a context; an exception out of it goes to <paramref name="failed"/>.</summary>
    public static void Run(EventLoopHost host, Func<Task> work, Action<Exception> failed)
    {
        var context = new HostSynchronizationContext(host);
        host.Post(() => context.Invoke(_ =>
        {
            Task task = work();
            if (!task.IsCompletedSuccessfully)
                task.ContinueWith(t => failed(t.Exception?.InnerException), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }, null));
    }

    public override void Post(SendOrPostCallback callback, object state) => host.Post(() => Invoke(callback, state));

    public override void Send(SendOrPostCallback callback, object state) => throw new NotSupportedException("A host's work is only posted.");

    public override SynchronizationContext CreateCopy() => this;

    private void Invoke(SendOrPostCallback callback, object state)
    {
        SynchronizationContext previous = Current;
        SetSynchronizationContext(this);
        try
        {
            callback(state);
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }
}

/// <summary>
/// An event loop's own thread, for a page with no UI (the web-platform-tests runner, tests): work runs in the order
/// posted, and frames come every <see cref="FrameMilliseconds"/> while one is asked for. Each frame runs its callbacks,
/// then <see cref="Update"/>, then what <see cref="OnUpdated"/> registered; while anything is registered, work posted
/// is followed by a frame, as a window draws one after work that may have changed its page.
/// </summary>
public sealed class EventLoopThread : EventLoopHost, IDisposable
{
    public const int FrameMilliseconds = 16;

    private readonly BlockingCollection<Action> _work = new BlockingCollection<Action>();
    private readonly List<Action<double>> _frame = new List<Action<double>>();
    private readonly List<Action> _updated = new List<Action>();
    private readonly Thread _thread;
    private readonly Timer _frames;
    private readonly Action _runFrame;
    private bool _frameAsked;

    public EventLoopThread(string name = "event loop")
    {
        _runFrame = RunFrame;
        _frames = new Timer(_ => Post(_runFrame));
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    /// <summary>Whether the caller is on the loop's thread.</summary>
    public bool IsCurrent => Thread.CurrentThread == _thread;

    /// <summary>Exceptions out of posted work, which the thread survives.</summary>
    public event Action<Exception> Failed;

    /// <summary>The page's view brought up to date at each frame, after its callbacks (a view's <c>Update</c>); null for a page with no view. Used on the loop's thread.</summary>
    public Action Update { get; set; }

    public override IDisposable OnUpdated(Action callback)
    {
        _updated.Add(callback);
        return new Unsubscribe(this, callback);
    }

    private sealed class Unsubscribe(EventLoopThread thread, Action callback) : IDisposable
    {
        public void Dispose() => thread._updated.Remove(callback);
    }

    public override void Post(Action work)
    {
        if (!_work.IsAddingCompleted)
        {
            try
            {
                _work.Add(work);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    public override void RequestFrame(Action<double> callback)
    {
        _frame.Add(callback);
        AskFrame();
    }

    /// <summary>Runs <paramref name="work"/> on the loop's thread and waits for it.</summary>
    public T Invoke<T>(Func<T> work)
    {
        if (IsCurrent)
            return work();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try
            {
                done.SetResult(work());
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        });
        return done.Task.GetAwaiter().GetResult();
    }

    private void RunFrame()
    {
        _frameAsked = false;
        Action<double>[] callbacks = [.. _frame];
        _frame.Clear();
        double now = Now;
        foreach (Action<double> callback in callbacks)
            callback(now);
        Update?.Invoke();
        foreach (Action updated in _updated.ToArray())
            updated();
    }

    private void AskFrame()
    {
        if (_frameAsked)
            return;
        _frameAsked = true;
        _frames.Change(FrameMilliseconds, Timeout.Infinite);
    }

    private void Run()
    {
        foreach (Action work in _work.GetConsumingEnumerable())
        {
            try
            {
                work();
                if (_updated.Count > 0 && work != _runFrame)
                    AskFrame();
            }
            catch (Exception e)
            {
                Failed?.Invoke(e);
            }
        }
    }

    public void Dispose()
    {
        Stop();
        if (!IsCurrent)
            _thread.Join();
    }

    /// <summary>No more work is taken; the thread ends once the work running now returns, not waited for.</summary>
    public void Stop()
    {
        _frames.Dispose();
        _work.CompleteAdding();
    }
}
