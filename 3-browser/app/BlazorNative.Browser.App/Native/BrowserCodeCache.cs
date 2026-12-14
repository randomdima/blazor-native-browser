using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// The browser's JavaScript code cache (Browser-Plan B9, the engine's JS9): images in memory in front of files in the
/// profile's <c>code-cache</c> folder, or in memory only without a profile. <see cref="Clear"/> forgets both, for the
/// settings page's "clear browsing data".
/// </summary>
public sealed class BrowserCodeCache : ICodeCache
{
    private readonly string _folder;
    private volatile MemoryCodeCache _cache;

    /// <param name="folder">Where the images are kept on disk; null for memory only.</param>
    public BrowserCodeCache(string folder)
    {
        _folder = folder;
        _cache = Fresh();
    }

    public byte[] Load(string key) => _cache.Load(key);

    public void Store(string key, byte[] image) => _cache.Store(key, image);

    /// <summary>Drops the images in memory and deletes the folder's; a store already on its way may still land in the new folder.</summary>
    public void Clear()
    {
        if (_folder != null)
        {
            try
            {
                if (Directory.Exists(_folder))
                    Directory.Delete(_folder, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        _cache = Fresh();
    }

    private MemoryCodeCache Fresh()
    {
        if (_folder == null)
            return new MemoryCodeCache();
        try
        {
            return new MemoryCodeCache(new DiskCodeCache(_folder));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new MemoryCodeCache();           // a folder that cannot be made: this run keeps its images in memory
        }
    }
}
