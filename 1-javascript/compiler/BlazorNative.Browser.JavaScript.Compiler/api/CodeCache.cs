namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// Where compiled scripts are kept between visits (Browser-Plan JS9): images keyed by
/// <see cref="ScriptCompiler"/>'s key (the source's hash, the engine's version and the options that shape the code).
/// The browser implements it over its profile; <see cref="MemoryCodeCache"/> and <see cref="DiskCodeCache"/> are the
/// engine's own.
/// </summary>
/// <remarks>Called from any thread: a store comes from the timer that persists idle scripts.</remarks>
public interface ICodeCache
{
    /// <summary>The image stored under <paramref name="key"/>, or null.</summary>
    byte[] Load(string key);

    void Store(string key, byte[] image);
}

/// <summary>Images in memory, the least recently used dropped past <see cref="MaxBytes"/>, in front of an optional
/// slower cache (a <see cref="DiskCodeCache"/>) that a miss falls back to and every store also goes to.</summary>
public sealed class MemoryCodeCache(ICodeCache backing = null, long maxBytes = 64L << 20) : ICodeCache
{
    readonly LinkedList<(string Key, byte[] Image)> order = [];
    readonly Dictionary<string, LinkedListNode<(string Key, byte[] Image)>> entries = new(StringComparer.Ordinal);
    readonly Lock gate = new();
    long bytes;

    public long MaxBytes { get; } = maxBytes;

    public long Bytes
    {
        get
        {
            lock (gate)
                return bytes;
        }
    }

    public byte[] Load(string key)
    {
        lock (gate)
            if (entries.TryGetValue(key, out var node))
            {
                order.Remove(node);
                order.AddFirst(node);
                return node.Value.Image;
            }
        var image = backing?.Load(key);
        if (image is not null)
            Keep(key, image);
        return image;
    }

    public void Store(string key, byte[] image)
    {
        Keep(key, image);
        backing?.Store(key, image);
    }

    void Keep(string key, byte[] image)
    {
        lock (gate)
        {
            if (entries.Remove(key, out var old))
            {
                order.Remove(old);
                bytes -= old.Value.Image.Length;
            }
            if (image.Length > MaxBytes)
                return;
            entries[key] = order.AddFirst((key, image));
            bytes += image.Length;
            while (bytes > MaxBytes)
            {
                var last = order.Last;
                order.RemoveLast();
                entries.Remove(last.Value.Key);
                bytes -= last.Value.Image.Length;
            }
        }
    }
}

/// <summary>Images as files in a directory (a browser profile's), the least recently used deleted past
/// <see cref="MaxBytes"/>. A file is written beside its name and moved into place, so a reader in another process never
/// sees half of one.</summary>
public sealed class DiskCodeCache : ICodeCache
{
    const string Extension = ".jsc";
    readonly string directory;
    readonly Lock gate = new();

    public DiskCodeCache(string directory, long maxBytes = 256L << 20)
    {
        this.directory = directory;
        MaxBytes = maxBytes;
        Directory.CreateDirectory(directory);
    }

    public long MaxBytes { get; }

    string PathOf(string key) => Path.Combine(directory, key + Extension);

    public byte[] Load(string key)
    {
        string path = PathOf(key);
        try
        {
            var image = File.ReadAllBytes(path);
            // The access time orders eviction; mounts often keep atime off.
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return image;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Store(string key, byte[] image)
    {
        if (image.Length > MaxBytes)
            return;
        string path = PathOf(key);
        string temporary = path + "." + Environment.ProcessId + "." + Environment.CurrentManagedThreadId + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, image);
            File.Move(temporary, path, overwrite: true);
        }
        catch (IOException)
        {
            File.Delete(temporary);
            return;
        }
        Trim();
    }

    /// <summary>Deletes the least recently used files until the directory holds at most <see cref="MaxBytes"/>.</summary>
    void Trim()
    {
        lock (gate)
        {
            var files = new DirectoryInfo(directory).GetFiles("*" + Extension);
            long total = files.Sum(f => f.Length);
            if (total <= MaxBytes)
                return;
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= MaxBytes)
                    break;
                try
                {
                    f.Delete();
                    total -= f.Length;
                }
                catch (IOException)
                {
                }
            }
        }
    }
}

/// <summary>What the code cache did in this process: for measuring a repeat visit.</summary>
public sealed class CodeCacheStatistics
{
    public int Hits, Misses, Stored, LoadFailures, StoreFailures;
    /// <summary>Functions compiled after a hit because the image did not hold them (or their promotion).</summary>
    public int Fallbacks;
    public long StoredBytes;
    /// <summary>Why the last image could not be saved or stored, for diagnosis.</summary>
    public Exception LastStoreFailure;
    public double LoadMs, StoreMs;

    public override string ToString() =>
        $"code cache: {Hits} hits, {Misses} misses, {Stored} stored ({StoredBytes / 1024} KiB, {StoreMs:F0} ms), load {LoadMs:F0} ms, " +
        $"{Fallbacks} fallbacks, failures {LoadFailures} load {StoreFailures} store";
}
