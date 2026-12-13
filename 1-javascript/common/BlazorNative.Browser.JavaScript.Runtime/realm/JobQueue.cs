namespace BlazorNative.Browser.JavaScript;

/// <summary>HostEnqueuePromiseJob (ECMA-262 §9.5.5): where promise jobs go until the host runs them. An embedder sets one
/// queue on every realm of an agent, so jobs run in the order they were enqueued whatever realm made them.</summary>
public interface IJobQueue
{
    /// <summary>Queues <paramref name="job"/> to run later with <paramref name="realm"/> current; a null realm leaves
    /// the current realm as it is when the job runs.</summary>
    void Enqueue(Realm realm, Action job);
}

/// <summary>The default <see cref="IJobQueue"/>: a FIFO microtask queue the host drains when its script stack is empty
/// (HTML's "perform a microtask checkpoint").</summary>
public sealed class MicrotaskQueue : IJobQueue
{
    readonly Queue<(Realm Realm, Action Job)> jobs = new();
    readonly System.Collections.Concurrent.ConcurrentQueue<(Realm Realm, Action Job)> fromOtherThreads = new();

    public int Count => jobs.Count + fromOtherThreads.Count;

    public void Enqueue(Realm realm, Action job) => jobs.Enqueue((realm, job));

    /// <summary>Queues a job from any thread (<see cref="Realm.HostEnqueueTask"/>); it runs after the jobs queued before
    /// the next turn takes it.</summary>
    public void EnqueueFromAnyThread(Realm realm, Action job) => fromOtherThreads.Enqueue((realm, job));

    /// <summary>Runs the oldest job; false when there was none. An exception from the job propagates and leaves the
    /// rest queued.</summary>
    public bool RunOne()
    {
        while (fromOtherThreads.TryDequeue(out var other))
            jobs.Enqueue(other);
        if (!jobs.TryDequeue(out var entry))
        {
            WeakRefObject.ClearKeptObjects();
            return false;
        }
        if (entry.Realm is null)
        {
            entry.Job();
            return true;
        }
        var previous = Realm.CurrentOrNull;
        Realm.Current = entry.Realm;
        try
        {
            entry.Job();
        }
        finally
        {
            Realm.Current = previous;
        }
        return true;
    }

    /// <summary>Runs jobs until the queue is empty, those enqueued meanwhile included.</summary>
    public void RunJobs()
    {
        while (RunOne())
        {
        }
    }
}

/// <summary>The operation HostPromiseRejectionTracker (§27.2.1.9) reports.</summary>
public enum PromiseRejectionOperation
{
    /// <summary>A promise was rejected with no handler.</summary>
    Reject,
    /// <summary>A handler was added to a promise rejected without one.</summary>
    Handle,
}
