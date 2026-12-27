using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// A code cache entry (JS9): a container of the constants' table and the saved assembly, its key, and the assembly
/// loaded into a collectible context, shared by every realm that loads the same script while one still uses it.
/// </summary>
sealed class CodeImage
{
    const int Magic = 0x434A4E42; // "BNJC"
    /// <summary>The container's and the table's layout; the engine's version is in the key.</summary>
    const int Format = 3;

    const int Header = 28;
    /// <summary>Loaded images by their identity: a key names a script, not one recording of it (another cache, a lost
    /// store, a damaged file each record their own).</summary>
    static readonly Dictionary<Guid, WeakReference<CodeImage>> Loaded = [];
    static readonly string EngineVersion = string.Join(",", new[] { typeof(CodeImage).Assembly, typeof(JsValue).Assembly, typeof(object).Assembly }
        .Select(a => a.ManifestModule.ModuleVersionId));

    readonly Dictionary<string, MethodInfo> methods;

    CodeImage(Assembly assembly, int bytes)
    {
        var type = assembly.GetType("Code");
        // Its context's native memory, collected with it: a run loading thousands (test262 with the cache forced) needs
        // the collections that free them.
        BatchPressure.Track(type, bytes);
        methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).ToDictionary(m => m.Name, StringComparer.Ordinal);
    }

    public MethodInfo Method(int serial) => methods["m" + serial];

    int loads;

    /// <summary>A realm's load of the image needed a fallback unit (a function or promotion it does not hold): the next
    /// loads begin that analysis as they load (<see cref="CachedScript"/>).</summary>
    public volatile bool NeededFallback;

    /// <summary>True for the image's first load only: its methods are compiled once, whichever realm loads it.</summary>
    public bool TakeFirstLoad() => Interlocked.Increment(ref loads) == 1;

    /// <summary>The key of <paramref name="source"/> compiled with <paramref name="options"/> as a script or a module:
    /// a hash of the source, the engine's assemblies' versions and the options that change the code emitted.</summary>
    public static string Key(string source, CompileOptions options, bool module)
    {
        var o = options;
        string shape = $"{Format}|{EngineVersion}|{(module ? "module" : "script")}|{o.Lazy}{o.InterruptChecks}{o.DirectCalls}{o.Tier0}{o.Tier0Loops}{o.Osr}{o.Tier0Suspending}{o.InferNumbers}{o.RuntimeAsync}{o.StrictEval}{o.ChunkChars}|";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(shape));
        hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(source.AsSpan()));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public static byte[] Pack(byte[] table, byte[] image)
    {
        var data = new byte[Header + table.Length + image.Length];
        BitConverter.TryWriteBytes(data.AsSpan(0), Magic);
        BitConverter.TryWriteBytes(data.AsSpan(4), Format);
        BitConverter.TryWriteBytes(data.AsSpan(8), table.Length);
        Guid.NewGuid().TryWriteBytes(data.AsSpan(12));
        table.CopyTo(data, Header);
        image.CopyTo(data, Header + table.Length);
        return data;
    }

    /// <summary>The container's identity, new at each store.</summary>
    public static Guid IdOf(byte[] data) => new(data.AsSpan(12, 16));

    /// <summary>The table of a container, and its image loaded for <paramref name="realm"/> (or the one already loaded
    /// under the key).</summary>
    public static (byte[] Table, CodeImage Image) Open(byte[] data, Realm realm)
    {
        if (data.Length < Header || BitConverter.ToInt32(data, 0) != Magic || BitConverter.ToInt32(data, 4) != Format)
            throw new InvalidDataException("not a code cache image");
        int tableLength = BitConverter.ToInt32(data, 8);
        if ((uint)tableLength > data.Length - Header)
            throw new InvalidDataException("code cache image cut short");
        var id = new Guid(data.AsSpan(12, 16));
        var table = data.AsSpan(Header, tableLength).ToArray();
        int bytes = data.Length - Header - tableLength;
        lock (Loaded)
            if (Loaded.TryGetValue(id, out var weak) && weak.TryGetTarget(out var shared))
                return (table, Keep(shared, bytes, realm));
        // Loaded outside the lock, so threads loading different images do not wait on each other (test262's 16); two
        // loading the same one both load it, and the first kept is shared from then on.
        var assembly = new ImageContext().LoadFromStream(new MemoryStream(data, Header + tableLength, bytes, writable: false));
        var image = new CodeImage(assembly, bytes);
        lock (Loaded)
        {
            if (Loaded.TryGetValue(id, out var weak) && weak.TryGetTarget(out var first))
                return (table, Keep(first, bytes, realm));
            Loaded[id] = new WeakReference<CodeImage>(image);
            if (Loaded.Count > 256)
                foreach (var (k, w) in Loaded.ToArray())
                    if (!w.TryGetTarget(out _))
                        Loaded.Remove(k);
            return (table, Keep(image, bytes, realm));
        }
    }

    /// <summary>The images opened last, newest at the end, kept loaded though no realm uses them any more, up to
    /// <see cref="RecentCount"/> images and <see cref="RecentBytes"/> of them, until <see cref="ReleaseUnused"/>.</summary>
    /// <remarks>A document loaded again (a frame navigated back to the same page, as Speedometer's iterations do, or a site
    /// revisited) then takes the methods the JIT already compiled. Once the realms left were no longer kept alive by
    /// mistake, an image no realm used for a few seconds was collected and its methods compiled again at its next load:
    /// 13.1 s of the UI thread's JIT in a default Speedometer run went to image methods, 4.2 s with these kept
    /// (sites/Speedometer-Plan.md, "W46, second step").</remarks>
    static readonly List<(CodeImage Image, int Bytes)> Recent = [];
    const int RecentCount = 64;
    const long RecentBytes = 64L << 20;
    static long recentBytes;

    /// <summary>The realms that loaded the image, and when one was last seen alive; under <see cref="Loaded"/>'s lock.</summary>
    readonly List<WeakReference<Realm>> realms = [];
    long lastUsed;

    /// <remarks>Called under <see cref="Loaded"/>'s lock.</remarks>
    static CodeImage Keep(CodeImage image, int bytes, Realm realm)
    {
        image.lastUsed = Stopwatch.GetTimestamp();
        image.realms.RemoveAll(static w => !w.TryGetTarget(out _));
        image.realms.Add(new WeakReference<Realm>(realm));
        int i = Recent.FindIndex(r => r.Image == image);
        if (i >= 0)
            Recent.RemoveAt(i);
        else
            recentBytes += bytes;
        Recent.Add((image, bytes));
        while (Recent.Count > RecentCount || recentBytes > RecentBytes && Recent.Count > 1)
        {
            recentBytes -= Recent[0].Bytes;
            Recent.RemoveAt(0);
        }
        return image;
    }

    /// <summary>Stops keeping the images no living realm has used for <paramref name="quiet"/>, and returns how many.</summary>
    /// <remarks>A realm counts as living until it is collected, so a page's images are kept for as long as it is open and
    /// <paramref name="quiet"/> from the first call after that. The next collections unload what is released; until then a
    /// load finds it again.</remarks>
    public static int ReleaseUnused(TimeSpan quiet)
    {
        lock (Loaded)
        {
            long now = Stopwatch.GetTimestamp();
            return Recent.RemoveAll(r =>
            {
                if (r.Image.realms.Exists(static w => w.TryGetTarget(out _)))
                    r.Image.lastUsed = now;
                if (Stopwatch.GetElapsedTime(r.Image.lastUsed, now) < quiet)
                    return false;
                recentBytes -= r.Bytes;
                return true;
            });
        }
    }

    /// <summary>One image's context: collectible, its references resolved where the compiler's own are.</summary>
    sealed class ImageContext() : AssemblyLoadContext("js-code-cache", isCollectible: true)
    {
        protected override Assembly Load(AssemblyName name) =>
            GetLoadContext(typeof(CodeImage).Assembly)?.LoadFromAssemblyName(name);
    }

    internal static double Elapsed(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;
}
