using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// The thread background promotions run on (J22, <see cref="CompileOptions.BackgroundPromotion"/>), as CoreCLR's own
/// tier-1 compiles run beside the code they replace: one for the process, started at the first promotion, with a large
/// stack for the emitter's recursion over deep expressions.
/// </summary>
static class BackgroundPromotions
{
    static readonly BlockingCollection<Action> Queue = [];
    static readonly Lock StartGate = new();
    static Thread thread;

    /// <summary>DynamicMethod's runtime handle, which RuntimeHelpers.PrepareMethod compiles; DynamicMethod.MethodHandle
    /// refuses, so it is reached by its non-public accessor (null where the runtime has none: then the JIT compiles the
    /// method at its first call, as without this thread).</summary>
    static readonly MethodInfo Descriptor = typeof(DynamicMethod).GetMethod("GetMethodDescriptor", BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>Queues a promotion's work: one that emits and compiles, or a cached script's swap to its image's
    /// optimised method, compiled here first.</summary>
    public static void Enqueue(Action promotion)
    {
        if (thread is null)
            lock (StartGate)
                thread ??= Start();
        Queue.Add(promotion);
    }

    static Thread Start()
    {
        var t = new Thread(Run, 16 << 20) { IsBackground = true, Name = "JavaScript promotions" };
        t.Start();
        return t;
    }

    /// <remarks>No reference to the last promotion may outlive it while the thread waits (a consuming enumerator's
    /// <c>Current</c> did): it holds its unit, and so a closed tab's realm.</remarks>
    static void Run()
    {
        while (true)
            RunOne(Queue.Take());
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
