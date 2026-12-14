using System.Diagnostics;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// The code cache's lifecycle (JS9): a script compiled without a cached image records one as it compiles; once nothing
/// in the process has been compiled for <see cref="ScriptCompiler.CodeCacheDelay"/> (the page loaded, its first calls
/// made), the image is saved to its cache. A script with a cached image loads it instead of compiling.
/// </summary>
static class CodeCaching
{
    static readonly List<WeakReference<CompilationUnit>> Recording = [];
    static Timer timer;
    /// <summary>When any unit last emitted: a script idle while the page's other scripts still load and run is not
    /// done (its functions called once they have), so idleness is the process's.</summary>
    public static long LastEmit;
    /// <summary>A script idle this many delays is saved even while others keep compiling.</summary>
    const int MaxDelays = 10;

    /// <summary>The runtime cannot save or load an image (no <c>PersistedAssemblyBuilder</c> or
    /// <c>AssemblyLoadContext.LoadFromStream</c>): the cache is off for the process, chosen by capability.</summary>
    static volatile bool unsupported;

    static bool Eligible(string source, CompileOptions options) =>
        options.CodeCache is not null && !options.IsEval && source.Length >= ScriptCompiler.CodeCacheMinChars && !unsupported;

    /// <summary>The cached script for <paramref name="source"/>, or null with <paramref name="key"/> to record it under.</summary>
    public static CachedScript TryLoad(Realm realm, string source, CompileOptions options, bool module, out string key)
    {
        key = null;
        if (!Eligible(source, options))
            return null;
        long t = Stopwatch.GetTimestamp();
        key = CodeImage.Key(source, options, module);
        var data = options.CodeCache.Load(key);
        var stats = ScriptCompiler.CodeCacheStatistics;
        if (data is null)
        {
            Interlocked.Increment(ref stats.Misses);
            return null;
        }
        try
        {
            var script = CachedScript.Load(realm, source, options, data);
            Interlocked.Increment(ref stats.Hits);
            lock (stats)
                stats.LoadMs += CodeImage.Elapsed(t);
            return script;
        }
        catch (Exception e) when (e is InvalidDataException or BadImageFormatException or EndOfStreamException or KeyNotFoundException
            or InvalidCastException or IndexOutOfRangeException or ArgumentException or PlatformNotSupportedException or NotSupportedException)
        {
            // A damaged or foreign image, or a runtime that cannot load one: compiled as if missing, then stored again.
            Interlocked.Increment(ref stats.LoadFailures);
            unsupported |= e is PlatformNotSupportedException;
            return null;
        }
    }

    /// <summary>Starts recording <paramref name="unit"/>'s image under <paramref name="key"/>.</summary>
    public static void Record(CompilationUnit unit, string key)
    {
        if (key is null)
            return;
        try
        {
            unit.Recorder = new CodeRecorder(key, unit.Options.CodeCache);
        }
        catch (PlatformNotSupportedException)
        {
            unsupported = true;
            return;
        }
        lock (Recording)
        {
            Recording.Add(new WeakReference<CompilationUnit>(unit));
            timer ??= new Timer(_ => PersistIdle(), null, 250, 250);
        }
    }

    static void PersistIdle()
    {
        long delay = (long)(ScriptCompiler.CodeCacheDelay.TotalSeconds * Stopwatch.Frequency);
        long now = Stopwatch.GetTimestamp();
        bool quiet = now - Volatile.Read(ref LastEmit) >= delay;
        foreach (var unit in Units(null))
            if (unit.Recorder is { } r && (quiet || now - r.LastActivity >= MaxDelays * delay))
                unit.Persist();
    }

    /// <summary>Saves the images of <paramref name="realm"/>'s scripts (every realm's when null) now.</summary>
    public static void PersistAll(Realm realm)
    {
        foreach (var unit in Units(realm))
            unit.Persist();
    }

    /// <summary>The units still recording, of <paramref name="realm"/> or all; the finished and collected ones dropped.</summary>
    static List<CompilationUnit> Units(Realm realm)
    {
        var units = new List<CompilationUnit>();
        lock (Recording)
        {
            Recording.RemoveAll(w => !w.TryGetTarget(out var u) || u.Recorder is null);
            foreach (var w in Recording)
                if (w.TryGetTarget(out var u) && (realm is null || u.Realm == realm))
                    units.Add(u);
            if (Recording.Count == 0 && timer is not null)
            {
                timer.Dispose();
                timer = null;
            }
        }
        return units;
    }

    /// <summary>Saves a recording and stores it; a failure leaves the script uncached.</summary>
    public static void Store(CodeRecorder recorder, Func<byte[]> save)
    {
        var stats = ScriptCompiler.CodeCacheStatistics;
        long t = Stopwatch.GetTimestamp();
        try
        {
            var data = save();
            recorder.Cache.Store(recorder.Key, data);
            Interlocked.Increment(ref stats.Stored);
            Interlocked.Add(ref stats.StoredBytes, data.Length);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Interlocked.Increment(ref stats.StoreFailures);
            stats.LastStoreFailure = e;
            unsupported |= e is PlatformNotSupportedException;
        }
        lock (stats)
            stats.StoreMs += CodeImage.Elapsed(t);
    }
}
