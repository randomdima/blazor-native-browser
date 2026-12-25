using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>Threads that run queued items in the order given: started at the first item, ended for good by <see cref="Stop"/>.</summary>
/// <remarks>Where an app shares its process (os.net) nothing else ends them, and one left waiting keeps the whole app
/// loaded: about 440 MiB of an exited browser's heap (Memory-Plan ME12).</remarks>
/// <param name="stackSize">In bytes; 0 for the runtime's default.</param>
sealed class BackgroundThreads<T>(string name, int count, Action<T> run, int stackSize = 0)
{
    readonly BlockingCollection<T> queue = [];
    readonly Lock gate = new();
    Thread[] threads;

    /// <summary>The items queued and not begun.</summary>
    public int Waiting => queue.Count;

    /// <summary>Queues <paramref name="item"/>; dropped once stopped.</summary>
    public void Add(T item)
    {
        lock (gate)
        {
            if (queue.IsAddingCompleted)
                return;
            threads ??= Start();
            queue.Add(item);
        }
    }

    /// <summary>Drops what is queued and ends the threads, waiting up to <paramref name="wait"/> for the items they are running.</summary>
    public void Stop(TimeSpan wait)
    {
        Thread[] running;
        lock (gate)
        {
            queue.CompleteAdding();
            running = threads ?? [];
        }
        while (queue.TryTake(out _))
        {
        }
        long start = Stopwatch.GetTimestamp();
        foreach (var thread in running)
        {
            var left = wait - Stopwatch.GetElapsedTime(start);
            thread.Join(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }
    }

    Thread[] Start()
    {
        var started = new Thread[count];
        for (int i = 0; i < count; i++)
        {
            started[i] = new Thread(Run, stackSize) { IsBackground = true, Name = name };
            started[i].Start();
        }
        return started;
    }

    void Run()
    {
        while (RunNext())
        {
        }
    }

    /// <remarks>Apart from the loop, so no reference to the last item outlives it while the thread waits (a consuming
    /// enumerator's <c>Current</c> did): it can hold its unit, and so a closed tab's realm.</remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    bool RunNext()
    {
        T item;
        try
        {
            item = queue.Take();
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        run(item);
        return true;
    }
}
