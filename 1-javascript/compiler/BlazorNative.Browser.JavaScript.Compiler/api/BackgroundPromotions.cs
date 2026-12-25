using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// The threads background promotions run on (J22, <see cref="CompileOptions.BackgroundPromotion"/>), as CoreCLR's own
/// tier-1 compiles run beside the code they replace: one that emits, in the order promotions were asked for, and a few
/// that have the JIT compile what it emitted and install it, started at the first promotion, with large stacks for the
/// emitter's recursion over deep expressions.
/// </summary>
/// <remarks>The JIT's full optimisation is most of a promotion's cost (7 µs a byte of IL, J22), and one thread doing both
/// fell behind once functions with loops started at tier 0: crypto's <c>montReduce</c> ran its tier-0 method for more than
/// 3,000 calls after it was queued (Jsfiddle-Plan JF7). Emission stays on one thread, so a loop's entry is emitted after
/// its function's promotion (<see cref="CompilationUnit"/>'s on-stack replacement relies on it).</remarks>
static class BackgroundPromotions
{
    static readonly BlockingCollection<Action> Queue = [];
    static readonly BlockingCollection<Action> Compiles = [];
    static readonly Lock StartGate = new();
    static Thread thread;

    /// <summary>The threads that compile emitted promotions: a quarter of the processors, one to four.</summary>
    static readonly int CompileThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

    /// <summary>DynamicMethod's runtime handle, which RuntimeHelpers.PrepareMethod compiles; DynamicMethod.MethodHandle
    /// refuses, so it is reached by its non-public accessor (null where the runtime has none: then the JIT compiles the
    /// method at its first call, as without this thread).</summary>
    static readonly MethodInfo Descriptor = typeof(DynamicMethod).GetMethod("GetMethodDescriptor", BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>The promotions queued and not begun.</summary>
    internal static int Waiting => Queue.Count;

    /// <summary>Queues a promotion's work: one that emits and compiles, or a cached script's swap to its image's
    /// optimised method, compiled here first.</summary>
    public static void Enqueue(Action promotion)
    {
        if (thread is null)
            lock (StartGate)
                thread ??= Start();
        Queue.Add(promotion);
    }

    /// <summary>From the emitting thread: compiles and installs what it emitted, on one of the compiling threads.</summary>
    public static void CompileAndInstall(Action work) => Compiles.Add(work);

    static Thread Start()
    {
        for (int i = 0; i < CompileThreads; i++)
            new Thread(() => Run(Compiles), 16 << 20) { IsBackground = true, Name = "JavaScript promotions' JIT" }.Start();
        var t = new Thread(() => Run(Queue), 16 << 20) { IsBackground = true, Name = "JavaScript promotions" };
        t.Start();
        return t;
    }

    /// <remarks>No reference to the last promotion may outlive it while the thread waits (a consuming enumerator's
    /// <c>Current</c> did): it holds its unit, and so a closed tab's realm.</remarks>
    static void Run(BlockingCollection<Action> queue)
    {
        while (true)
            RunOne(queue.Take());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RunOne(Action promotion)
    {
        try
        {
            promotion();
        }
        catch (Exception)
        {
            // A promotion that fails leaves the function on its tier-0 method, which is correct, only slower.
        }
    }

    /// <summary>Has the JIT compile an emitted assembly's method now, on this thread.</summary>
    public static void Compile(MethodInfo method)
    {
        try
        {
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
        catch (Exception)
        {
            // As below: its first call compiles it instead.
        }
    }

    /// <summary>Has the JIT compile <paramref name="method"/> now, on this thread.</summary>
    public static void Compile(DynamicMethod method)
    {
        if (Descriptor?.Invoke(method, null) is RuntimeMethodHandle handle)
        {
            try
            {
                RuntimeHelpers.PrepareMethod(handle);
            }
            catch (Exception)
            {
                // The runtime may not prepare a dynamic method (os.net): its first call compiles it instead.
            }
        }
    }
}
