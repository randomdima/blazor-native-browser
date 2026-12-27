namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// A script loaded from the code cache (JS9): its functions' codes rebuilt from the table, the ones the image holds bound
/// to its methods. They start as they started when recorded (a tier-0 method where there was one) and promote to the
/// image's optimised method, or else through a compilation unit analysing the script only when first needed: for a
/// function the image does not hold, or a promotion it did not record.
/// </summary>
sealed class CachedScript
{
    readonly Realm realm;
    readonly ScriptSource source;
    readonly CompileOptions options;
    readonly CodeImage image;
    readonly ModuleCode referrer;
    readonly Dictionary<FunctionKey, FunctionCode> codes = [];
    readonly Dictionary<FunctionCode, CodeTable.Function> functions = new(ReferenceEqualityComparer.Instance);
    readonly Lock gate = new();
    CompilationUnit fallback;
    /// <summary>The code cache's key of the mark that an earlier load of this image needed a fallback unit.</summary>
    readonly string fallbackMark;

    public readonly CompilerStatistics Statistics = new();
    /// <summary>The script's top-level code, or the module's record code.</summary>
    public readonly object Root;

    CachedScript(Realm realm, ScriptSource source, CompileOptions options, CodeImage image, byte[] table, string fallbackMark)
    {
        this.realm = realm;
        this.fallbackMark = fallbackMark;
        this.source = source;
        this.options = options;
        this.image = image;
        var scriptReferrer = new ModuleCode { BaseUrl = options.BaseUrl };
        var reader = new CodeTable.Reader(table, realm, source, options.SourceName, scriptReferrer);
        Root = reader.Read();
        referrer = Root as ModuleCode ?? scriptReferrer;
        foreach (var f in reader.Functions)
            Bind(f);
        Statistics.SourceChars = source.Length;
        if (options.PrefetchChunks && reader.Functions.Where(f => f.Code.ChunkOf is not null && f.Tier0 >= 0).ToList() is { Count: > 0 } chunks)
            ChunkPrefetch.CompileAhead(chunks.OrderBy(f => f.Code.SourceStart).Select(f => image.Method(f.Tier0)).ToList());
        if (options.BackgroundPromotion && source.Length >= AheadChars && (image.NeededFallback || NeededFallbackBefore()))
            AnalyzeAhead();
        if (options.PrefetchImages && image.TakeFirstLoad()
            && reader.Functions.Where(f => f.Code.ChunkOf is null).SelectMany(f => (int[])[f.Tier0 >= 0 ? f.Tier0 : f.Optimized, f.Body]).Where(serial => serial >= 0).ToList() is { Count: >= AheadMethods } ahead)
            ChunkPrefetch.CompileAhead(ahead.Order().Select(image.Method).ToList(), optional: true);
    }

    /// <summary>Below these an image's methods are compiled at their calls and its fallback analysed when needed, as the
    /// work done ahead would cost about as much as it saves: and each queued item keeps its image or realm alive until
    /// it runs, which test262 through the cache (thousands of small scripts on 16 threads) turned into tens of
    /// gigabytes.</summary>
    const int AheadMethods = 64, AheadChars = 64 * 1024;

    public static CachedScript Load(Realm realm, string source, CompileOptions options, byte[] data)
    {
        var (table, image) = CodeImage.Open(data, realm);
        return new CachedScript(realm, new ScriptSource(source, options.SourceShared), options, image, table, "fallback-" + CodeImage.IdOf(data).ToString("N"));
    }

    /// <summary>Whether a load of this image in an earlier process needed a fallback unit: the mark
    /// <see cref="MarkFallback"/> stored beside the image (Tech-Debt J25).</summary>
    bool NeededFallbackBefore()
    {
        try
        {
            return options.CodeCache?.Load(fallbackMark) is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Marks the image as one whose loads need a fallback unit, for later processes: the image is saved once
    /// and holds what was compiled before then, so a visit that met a function compiled later meets it again, and its
    /// analysis is begun ahead from then on (YouTube's repeat visits analysed the app script on the page's thread, 0.7 s
    /// of pre-parse, parse and analysis, Youtube-Plan YT18).</summary>
    void MarkFallback()
    {
        if (options.CodeCache is not { } cache)
            return;
        ThreadPool.UnsafeQueueUserWorkItem(static state =>
        {
            try
            {
                state.Cache.Store(state.Key, [1]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }, (Cache: cache, Key: fallbackMark), preferLocal: false);
    }

    /// <summary>The image's codes' delegates, one each for the script, not one per function (Memory-Plan ME8).</summary>
    Func<FunctionCode, Delegate> compileFallback;
    Action<FunctionCode> promoteCached, promoteFallback;

    void Bind(CodeTable.Function f)
    {
        var code = f.Code;
        codes[new FunctionKey(code.SourceStart, code.SourceEnd, code.Kind, code.Name, f.Duplicate)] = code;
        functions[code] = f;
        code.Compiler = compileFallback ??= CompileFallback;
        if (!f.Kept)
            return;
        // Delegates now, not at first calls: a cell call reads the callee's delegate without compiling it.
        code.Delegate = image.Method(f.Tier0 >= 0 ? f.Tier0 : f.Optimized).CreateDelegate(R.DelegateType(code.Signature));
        foreach (int serial in (ReadOnlySpan<int>)[f.Tier0, f.Optimized])
            if (serial >= 0)
                ErrorStacks.Register(image.Method(serial), code);
        if (f.Body >= 0)
        {
            code.Body = image.Method(f.Body).CreateDelegate(typeof(CodeBody));
            ErrorStacks.Register(image.Method(f.Body), code, body: true);
        }
        if (f.Tier0 >= 0 && f.Optimized >= 0)
            code.Promoter = promoteCached ??= PromoteCached;
        else if (f.Tier0 >= 0 && f.Promotable)
            code.Promoter = promoteFallback ??= PromoteFallback;
    }

    void PromoteCached(FunctionCode code)
    {
        code.Promoter = null;
        var method = image.Method(functions[code].Optimized);
        if (!options.BackgroundPromotion)
        {
            code.Delegate = method.CreateDelegate(R.DelegateType(code.Signature));
            return;
        }
        // The image's optimised method compiled by the JIT off the page's thread, its tier-0 method running meanwhile
        // (GitHub's repeat visit spent 4.5 s in those compiles on its thread, J22).
        BackgroundPromotions.Enqueue(Swap(method, new WeakReference<FunctionCode>(code)));
    }

    /// <summary>Compiles an image's method, then makes it the entry of <paramref name="weak"/>'s function if that still
    /// lives: a queued swap must not keep the realm of a frame already left (Memory-Plan ME11).</summary>
    /// <remarks>Compiled even for a realm that has gone, as every later realm loading the image runs the same method:
    /// skipping it cost Speedometer's later iterations their optimised code.</remarks>
    static Action Swap(System.Reflection.MethodInfo method, WeakReference<FunctionCode> weak) => () =>
    {
        BackgroundPromotions.Compile(method);
        if (weak.TryGetTarget(out var code))
            code.Delegate = method.CreateDelegate(R.DelegateType(code.Signature));
    };

    /// <remarks>The script is analysed on the page's thread (a unit is made there, as its realm's shapes are), the
    /// promotion emitted and compiled off it with <see cref="CompileOptions.BackgroundPromotion"/>.</remarks>
    void PromoteFallback(FunctionCode code)
    {
        var unit = Prepare(code);
        Interlocked.Increment(ref ScriptCompiler.CodeCacheStatistics.Fallbacks);
        if (!options.BackgroundPromotion)
        {
            unit.Promote(code);
            return;
        }
        unit.QueuePromotion(code);
    }

    Delegate CompileFallback(FunctionCode code)
    {
        var unit = Prepare(code);
        Interlocked.Increment(ref ScriptCompiler.CodeCacheStatistics.Fallbacks);
        return unit.CompileCode(code);
    }

    /// <summary>The unit that compiles what the image does not hold, with <paramref name="code"/>'s function analysed:
    /// the script analysed once, then the lazily parsed functions around it, outermost first.</summary>
    CompilationUnit Prepare(FunctionCode code)
    {
        lock (gate)
        {
            if (fallback is null)
            {
                fallback = Analyzed(onRealmThread: true);
                if (!image.NeededFallback && source.Length >= AheadChars)
                    MarkFallback();
                image.NeededFallback = true;
            }
            else
                fallback.MakeRootShapes();
            lock (fallback.Gate)
            {
                while (code.Pending is not FunctionInfo)
                {
                    var outer = Enclosing(fallback.Script, code) ?? throw new InvalidOperationException($"code cache: no function encloses {code.Name} at {code.SourceStart}");
                    fallback.Prepare(outer);
                }
            }
            return fallback;
        }
    }

    /// <summary>The innermost function not parsed yet whose source holds <paramref name="code"/>'s.</summary>
    CompilationUnit Analyzed(bool onRealmThread)
    {
        var unit = new CompilationUnit(realm, source, options, Statistics, onRealmThread) { CachedCodes = codes, Referrer = referrer };
        unit.AnalyzeForCache(Root as ModuleCode);
        return unit;
    }

    /// <summary>The fallback unit's analysis begun on the thread pool as the script loads, for an image whose earlier loads
    /// needed one: a promotion then finds it done, or waits for the rest, instead of analysing the whole script on the
    /// page's thread inside a step.</summary>
    /// <remarks>Tech-Debt J47: CodeMirror's 1.9 MB module took 70–110 ms of each Speedometer iteration's steps so.</remarks>
    void AnalyzeAhead() => ThreadPool.UnsafeQueueUserWorkItem(static weak =>
    {
        if (!weak.TryGetTarget(out var script))
            return;
        lock (script.gate)
        {
            if (script.fallback is not null)
                return;
            try
            {
                script.fallback = script.Analyzed(onRealmThread: false);
            }
            catch (Exception)
            {
                // Left to the page's thread, which meets the same failure where it can report it.
            }
        }
    }, new WeakReference<CachedScript>(this), preferLocal: false);

    static FunctionInfo Enclosing(FunctionInfo info, FunctionCode code)
    {
        foreach (var child in Nested(info))
        {
            var c = child.Code;
            if (c.SourceStart > code.SourceStart || c.SourceEnd < code.SourceEnd || c == code)
                continue;
            if (child.Lazy is not null)
                return child;
            if (Enclosing(child, code) is { } inner)
                return inner;
        }
        return null;
    }

    static IEnumerable<FunctionInfo> Nested(FunctionInfo info)
    {
        foreach (var child in info.Children)
            yield return child;
        if (info.Class is { } c && info.IsClassConstructor)
        {
            if (c.InstanceInitializer is { } ii)
                yield return ii;
            foreach (var s in c.StaticInitializers)
                yield return s;
        }
    }
}

/// <summary>What finds a function of a cached script again in its later analysis: its source range, kind and name, and
/// its rank among functions with all of those (a class's initializers share the class's range).</summary>
readonly record struct FunctionKey(int Start, int End, FunctionKind Kind, string Name, int Duplicate);
