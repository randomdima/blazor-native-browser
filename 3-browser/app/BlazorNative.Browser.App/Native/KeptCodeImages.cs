using System.Globalization;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// When the code cache's images kept loaded for a page loaded again are let go (Memory-Plan ME27, §8): each once no page
/// has used it for <see cref="Unused"/>, whatever the pages shown do. Their compiled code and types, native memory, go with
/// the full collections run here for them.
/// </summary>
/// <remarks>
/// <para>A page left and soon returned to, and a frame loading the same scripts over and over, still find their compiled
/// code; a later load reads the image from the disk again and compiles what it calls.</para>
/// <para>The collections run beside the pages, with no pause to wait for an idle page with, unlike
/// <see cref="LeftPageCollector"/>'s. Where the GC has no concurrent collection the images go with the next one it runs.</para>
/// </remarks>
internal sealed class KeptCodeImages : IDisposable
{
    /// <summary>How long after the last page using it was collected an image is let go.</summary>
    public static readonly TimeSpan Unused = TimeSpan.FromMinutes(1);

    /// <summary>How often they are looked at, which is also how exactly an image's last use is known.</summary>
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(15);

    /// <summary>The collections an image's memory takes.</summary>
    internal const int Collections = 3;

    private readonly IGarbageCollector _gc;
    private readonly Func<TimeSpan, int> _release;
    private readonly CancellationTokenSource _ended = new();

    public KeptCodeImages()
        : this(new ProcessGarbageCollector(), ScriptCompiler.ReleaseUnusedCodeImages, Poll, LeftPageCollector.Settle)
    {
    }

    /// <param name="release">Lets go of the images unused for a time, and says how many.</param>
    /// <param name="settle">How long after each collection the next one runs.</param>
    internal KeptCodeImages(IGarbageCollector gc, Func<TimeSpan, int> release, TimeSpan poll, TimeSpan settle)
    {
        (_gc, _release) = (gc, release);
        _ = Watch(poll, settle);
    }

    public void Dispose() => _ended.Cancel();

    private async Task Watch(TimeSpan poll, TimeSpan settle)
    {
        try
        {
            while (true)
            {
                await Task.Delay(poll, _ended.Token).ConfigureAwait(false);
                int released = _release(Unused);
                if (released == 0 || !_gc.Concurrent)
                    continue;
                long workingSet = Environment.WorkingSet;
                for (int i = 0; i < Collections; i++)
                {
                    _gc.CollectFull();
                    await Task.Delay(settle, _ended.Token).ConfigureAwait(false);
                }
                NativeHeap.Trim();
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"browser: {released} kept code images let go: working set {workingSet >> 20} -> {Environment.WorkingSet >> 20} MiB"));
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
