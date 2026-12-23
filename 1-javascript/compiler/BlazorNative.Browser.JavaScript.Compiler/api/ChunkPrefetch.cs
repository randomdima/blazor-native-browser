using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// Chunks emitted and compiled ahead of their calls (Youtube-Plan YT2, <see cref="CompileOptions.PrefetchChunks"/>): a
/// split list's chunks run in order, so once a function with chunks is emitted, one thread emits its chunks in source
/// order, under their unit's lock as the page's thread would at their first calls, and two more have the JIT compile
/// them. The page's thread then mostly finds its next chunk ready; when it gets there first it compiles the chunk itself.
/// </summary>
/// <remarks>YouTube's app script: 1,500 chunks, 7.4 MB of its 8.2 MB of IL, 2.7 s of emission and 2.9 s of JIT on the
/// page's thread without this.</remarks>
static class ChunkPrefetch
{
    /// <summary>The chunks waiting, earliest first: by the order their units began, then by source position.</summary>
    static readonly PriorityQueue<(CompilationUnit Unit, FunctionInfo Chunk), (long Unit, int Position)> Waiting = new();
    static readonly Lock QueueGate = new();
    static readonly SemaphoreSlim Available = new(0);
    static readonly BlockingCollection<MethodInfo> Compiles = [];
    static readonly ConditionalWeakTable<CompilationUnit, object> Serials = [];
    static long units;
    static Thread thread;

    const int CompileThreads = 2;

    /// <summary>Methods of a code cache image compiled by the JIT ahead of their calls, in the order given: a cached script's
    /// chunks, in source order, as emitted ones are; and at an image's first load its other methods, in the order they
    /// were emitted when it was recorded (<see cref="CompileOptions.PrefetchImages"/>). The image holds their IL, not
    /// their code.</summary>
    public static void CompileAhead(IReadOnlyCollection<MethodInfo> chunks, bool optional = false)
    {
        // Many realms loading images at once (test262 through the cache, 16 threads) outrun the two JIT threads: what
        // would wait behind thousands of methods is compiled at its call as before, and keeps no image alive meanwhile.
        if (optional && Compiles.Count > OptionalBacklog)
            return;
        lock (QueueGate)
            thread ??= Start();
        foreach (var method in chunks)
            Compiles.Add(method);
    }

    /// <summary>The most methods already queued for the JIT threads that an optional compile ahead still joins.</summary>
    const int OptionalBacklog = 2048;

    public static void Enqueue(CompilationUnit unit, IEnumerable<FunctionInfo> chunks)
    {
        lock (QueueGate)
        {
            thread ??= Start();
            long serial = (long)Serials.GetValue(unit, static _ => Interlocked.Increment(ref units));
            foreach (var chunk in chunks)
            {
                Waiting.Enqueue((unit, chunk), (serial, chunk.Code.SourceStart));
                Available.Release();
            }
        }
    }

    static Thread Start()
    {
        for (int i = 0; i < CompileThreads; i++)
            new Thread(() =>
            {
                while (true)
                    Compile(Compiles.Take());
            }) { IsBackground = true, Name = "JavaScript chunks' JIT" }.Start();
        var t = new Thread(Run, 16 << 20) { IsBackground = true, Name = "JavaScript chunks" };
        t.Start();
        return t;
    }

    static void Run()
    {
        while (true)
        {
            Available.Wait();
            RunOne();
        }
    }

    /// <remarks>Apart from the wait, so no reference to the last chunk outlives it there: it holds its unit, and so a
    /// closed tab's realm (as BackgroundPromotions' threads).</remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RunOne()
    {
        (CompilationUnit Unit, FunctionInfo Chunk) next;
        lock (QueueGate)
            next = Waiting.Dequeue();
        if (next.Unit.EmitAhead(next.Chunk) is { } method)
            Compiles.Add(method);
    }

    static void Compile(MethodInfo method)
    {
        if (method is DynamicMethod dynamic)
            BackgroundPromotions.Compile(dynamic);
        else
            BackgroundPromotions.Compile(method);
    }
}
