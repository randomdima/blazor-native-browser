using System.Runtime;

namespace BlazorNative.Browser.App.Native;

/// <summary>The process's garbage collector as <see cref="LeftPageCollector"/> uses it; the tests stand another in.</summary>
internal interface IGarbageCollector
{
    /// <summary>Whether a full collection can run beside the program. Without it every full collection is a pause.</summary>
    bool Concurrent { get; }

    /// <summary>The heap's bytes allocated now: just after a full collection, what lives.</summary>
    long Live { get; }

    long Committed { get; }

    /// <summary>All the process has allocated since it started.</summary>
    long Allocated { get; }

    /// <summary>The most that may live for an aggressive collection to pause at most about 0.3 s.</summary>
    long LiveCap { get; }

    /// <summary>A full collection, in the background where <see cref="Concurrent"/>.</summary>
    void CollectFull();

    /// <summary>A blocking full collection that compacts the heap and gives what it frees back to the system.</summary>
    void CollectAggressively();
}

/// <remarks>What the collector does is asked of .NET, never of the system's name (os.net's OS-Plan D100): a GC with no
/// concurrent collection starts in <see cref="GCLatencyMode.Batch"/>, on CoreCLR (<c>DOTNET_gcConcurrent=0</c>) as on
/// os.net. Nothing in the process sets the latency mode, which would hide it.</remarks>
internal sealed class ProcessGarbageCollector : IGarbageCollector
{
    public bool Concurrent { get; } = GCSettings.LatencyMode != GCLatencyMode.Batch
        && !(GC.GetConfigurationVariables().TryGetValue("ConcurrentGC", out object concurrent) && concurrent is false);

    public long Live => GC.GetTotalMemory(forceFullCollection: false);

    public long Committed => GC.GetGCMemoryInfo().TotalCommittedBytes;

    public long Allocated => GC.GetTotalAllocatedBytes(precise: false);

    /// <remarks>About 1 ms a MiB with the workstation GC (Memory-Plan ME1); with the server GC, which compacts on several
    /// threads, 0.44 at the worst measured (ME20).</remarks>
    public long LiveCap { get; } = (GCSettings.IsServerGC ? 700L : 300L) << 20;

    public void CollectFull() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);

    public void CollectAggressively() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
}
