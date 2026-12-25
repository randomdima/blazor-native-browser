using BlazorNative.Browser.App.Model;
using BlazorNative.Browser.App.Native;

namespace BlazorNative.Browser.Tests.Browser;

/// <summary>The browser's JavaScript code cache (Browser-Plan B9): images kept on disk under the profile, and cleared with the browsing data.</summary>
public class CodeCacheWiringTests
{
    [Fact]
    public void ImagesGoToTheProfileAndClearingBrowsingDataForgetsThem()
    {
        string folder = Path.Combine(Path.GetTempPath(), "bnb-code-cache-" + Guid.NewGuid().ToString("N"), "code-cache");
        try
        {
            var cache = new BrowserCodeCache(folder);
            cache.Store("key", [1, 2, 3]);
            Assert.Equal([1, 2, 3], new BrowserCodeCache(folder).Load("key"));     // another run reads it from disk
            Assert.NotSame(cache.Load("key"), cache.Load("key"));                  // and none is kept in memory beside it

            var data = new BrowsingData(new BrowserSettings());
            data.Cleared += cache.Clear;
            data.Page("settings", "?clear");
            Assert.Null(cache.Load("key"));
            Assert.Null(new BrowserCodeCache(folder).Load("key"));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }

    [Fact]
    public void WithoutAProfileImagesStayInMemory()
    {
        var cache = new BrowserCodeCache(null);
        cache.Store("key", [4]);
        Assert.Equal([4], cache.Load("key"));
        cache.Clear();
        Assert.Null(cache.Load("key"));
    }
}
