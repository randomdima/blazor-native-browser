using System.Collections.Concurrent;
using System.Diagnostics;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// Where a shown page's event loop runs (Browser-Plan §4.4): the thread its work is posted to, the document's thread,
/// and the frames <c>requestAnimationFrame</c> waits for.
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

    /// <summary>A host over a UI framework's synchronization context and its frame callbacks.</summary>
    public static EventLoopHost Of(SynchronizationContext context, Action<Action<double>> requestFrame)
        => new ContextHost(context ?? throw new ArgumentNullException(nameof(context)), requestFrame ?? throw new ArgumentNullException(nameof(requestFrame)));

    private sealed class ContextHost(SynchronizationContext context, Action<Action<double>> requestFrame) : EventLoopHost
    {
        public override void Post(Action work) => context.Post(static state => ((Action)state)(), work);

        public override void RequestFrame(Action<double> callback) => requestFrame(callback);
    }

    internal static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
}

/// <summary>
/// An event loop's own thread, for a page with no UI (the web-platform-tests runner, tests): work runs in the order
/// posted, and frames come every <see cref="FrameMilliseconds"/> while one is asked for.
/// </summary>
public sealed class EventLoopThread : EventLoopHost, IDisposable
{
    public const int FrameMilliseconds = 16;

    private readonly BlockingCollection<Action> _work = new BlockingCollection<Action>();
    private readonly List<Action<double>> _frame = new List<Action<double>>();
    private readonly Thread _thread;
    private readonly Timer _frames;
    private bool _frameAsked;

    public EventLoopThread(string name = "event loop")
    {
        _frames = new Timer(_ => Post(RunFrame));
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    /// <summary>Whether the caller is on the loop's thread.</summary>
    public bool IsCurrent => Thread.CurrentThread == _thread;

    /// <summary>Exceptions out of posted work, which the thread survives.</summary>
    public event Action<Exception> Failed;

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
        if (!_frameAsked)
        {
            _frameAsked = true;
            _frames.Change(FrameMilliseconds, Timeout.Infinite);
        }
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
    }

    private void Run()
    {
        foreach (Action work in _work.GetConsumingEnumerable())
        {
            try
            {
                work();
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
