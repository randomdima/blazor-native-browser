using BlazorNative.Browser.App.Components;
using BlazorNative.Browser.App.Model;
using BlazorNative.Browser.App.Native;
using BlazorNative.Browser.Web.Network;
using BlazorNative.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// browser [--Browser:Url=URL] [--Browser:Home=URL] [--Browser:Downloads=DIR] [--Browser:Profile=DIR] [--Browser:CodeCache=false] [--Browser:Scripts=false] [--Browser:CollectLeftPages=false] [--Environment:NAME=VALUE]… [--Seconds=N]: the browser's native startup
// (Browser-Plan BR0). It opens URL, else the home page (about:home); --Seconds ends it after N seconds (headless runs),
// then logs what the JavaScript code cache did. --Environment:NAME=VALUE sets an environment variable before anything
// reads it: the engine's measuring switches (BNB_JS_TIER0=0, …) where processes start with none, os.net's.
BlazorNativeHostBuilder builder = BlazorNativeHostBuilder.CreateDefault(args);
foreach (var variable in builder.Configuration.GetSection("Environment").GetChildren())
    Environment.SetEnvironmentVariable(variable.Key, variable.Value);
BrowserStartup.Configure(builder);
int seconds = builder.Configuration.GetValue("Seconds", 0);
int exit;
// Compiled code kept for a page loaded again, let go after a while (Memory-Plan ME27).
KeptCodeImages kept = builder.Configuration.GetValue("Browser:CollectLeftPages", true) ? new KeptCodeImages() : null;
try
{
    exit = builder.Build().Run(seconds);
}
finally
{
    // Where apps share a process (os.net) a thread or timer left would keep the browser loaded (Memory-Plan ME12).
    kept?.Dispose();
    BlazorNative.Browser.JavaScript.Compiler.ScriptCompiler.StopBackgroundWork();
}
if (seconds > 0)
    Console.WriteLine("browser: " + BlazorNative.Browser.JavaScript.Compiler.ScriptCompiler.CodeCacheStatistics);
return exit;

/// <summary>The browser's services: the network layer and the loader over it, the content area on the engine, the JS seam and the page's options.</summary>
public static class BrowserStartup
{
    public static void Configure(BlazorNativeHostBuilder builder)
    {
        builder.RootComponents.AddDocument<BrowserPage>();
        IConfiguration configuration = builder.Configuration;
        var settings = new BrowserSettings
        {
            Home = Address.Parse(configuration["Browser:Home"]) ?? new Uri("about:home"),
            Start = Address.Parse(configuration["Browser:Url"]),
        };
        settings = new BrowserSettings
        {
            Home = settings.Home,
            Start = settings.Start,
            Downloads = configuration["Browser:Downloads"] is { Length: > 0 } downloads ? downloads : settings.Downloads,
            TabCycles = configuration.GetValue("Browser:TabCycles", 0),
            Profile = configuration["Browser:Profile"] is { Length: > 0 } profile ? profile : settings.Profile,
        };
        builder.Services.AddSingleton(settings);
        // Compiled scripts kept between visits and runs (Browser-Plan B9): every realm's compilations in the process use
        // it unless --Browser:CodeCache=false (on by default since Tech-Debt J27's fix).
        bool cacheCode = configuration.GetValue("Browser:CodeCache", true);
        var codeCache = new BrowserCodeCache(cacheCode && settings.Profile is { } folder ? Path.Combine(folder, "code-cache") : null);
        if (cacheCode)
            BlazorNative.Browser.JavaScript.Compiler.ScriptCompiler.DefaultCodeCache = codeCache;
        // Canvas text in a page not shown yet, whose scripts run on the parser's thread (Browser-Plan WP7): the app's fonts,
        // a port per thread, as a port belongs to one thread at a time.
        var canvasFonts = new ThreadLocal<BlazorNative.Layout.ITextPort>(() => BlazorNative.Text.TextPort.Load(BlazorNative.App.UiHost.DefaultFonts));
        BlazorNative.Browser.Web.Dom.HTMLCanvasElementImpl.FallbackFonts = () => canvasFonts.Value;
        builder.Services.AddSingleton(codeCache);
        builder.Services.AddSingleton(_ => new WebNetwork());
        builder.Services.AddSingleton(services =>
        {
            var data = new BrowsingData(settings);
            WebNetwork network = services.GetRequiredService<WebNetwork>();
            data.Cleared += () =>
            {
                network.Cookies.Clear();
                network.Cache.Clear();
                BlazorNative.Browser.Web.Dom.StorageAreas.ClearLocal();
                codeCache.Clear();
            };
            return data;
        });
        builder.Services.AddSingleton<IPageLoader, NetworkPageLoader>();
        // --Browser:Scripts=false runs no script, as a browser with JavaScript off.
        if (configuration.GetValue("Browser:Scripts", true))
            builder.Services.AddSingleton<IPageScripts, PageScripts>();
        else
            builder.Services.AddSingleton<IPageScripts, NoPageScripts>();
        // What pages left and loads leave given back once the pages are idle (Memory-Plan ME1, ME15), unless --Browser:CollectLeftPages=false.
        builder.Services.AddSingleton(services => new LeftPageCollector(services.GetRequiredService<IPageScripts>(), configuration.GetValue("Browser:CollectLeftPages", true)));
        builder.Services.AddSingleton<IContentAreas, NativeContentAreas>();
        bool measureTabs = configuration.GetValue("Browser:MeasureTabs", false);
        builder.Services.AddSingleton<IBrowserLog>(services => new ConsoleBrowserLog(measureTabs ? services.GetRequiredService<IPageScripts>() as PageScripts : null,
            services.GetService<UiWindow>()));
    }
}

/// <summary>Navigations on stdout, one line each: what a headless run and os.net's log show.</summary>
/// <param name="measured">With <c>--Browser:MeasureTabs=true</c>: the scripts whose live realms each tab's close and each navigation report, with the managed heap after a full collection (Browser-Plan BR2's gate).</param>
/// <param name="window">The window whose first frame presented after a page is shown is logged as the page drawn: the
/// scripts a page runs once shown can hold the UI thread past "shown" (Jsfiddle-Plan JF6).</param>
public sealed class ConsoleBrowserLog(PageScripts measured = null, UiWindow window = null) : IBrowserLog
{
    private Action<BlazorNative.App.FrameCosts> _drawn;

    public void TabClosed(int open)
    {
        if (measured != null)
            Console.WriteLine($"browser: tab closed, {open} open: {Measure()}");
    }

    /// <summary>The realms alive and the managed heap after full collections.</summary>
    private string Measure()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
        return $"{measured.LiveRealms} realms alive, managed heap {GC.GetTotalMemory(forceFullCollection: true) / 1024} KiB";
    }

    public void Navigated(Browser browser)
    {
        string line = browser.State == PageState.Shown
            ? $"browser: shown {browser.Url} \"{browser.Title}\" in {browser.LoadTime.TotalMilliseconds:F0} ms{(browser.LoadedFrom is CacheOutcome.Hit or CacheOutcome.Revalidated ? $" (cache: {browser.LoadedFrom})" : "")}"
            : $"browser: failed {browser.Url}: {browser.Error?.Heading}: {browser.Error?.Message}";
        Console.WriteLine(line);
        foreach (string diagnostic in browser.Error?.Diagnostics ?? [])
            Console.WriteLine($"browser:   {diagnostic}");
        // The pages left before this one must be gone with their realms (Tech-Debt J38).
        if (measured != null)
            Console.WriteLine($"browser: navigated: {Measure()}");
        if (browser.State == PageState.Shown && window?.Page is { } page)
            LogDrawn(page, browser.Url, System.Diagnostics.Stopwatch.GetTimestamp() - (long)(browser.LoadTime.TotalSeconds * System.Diagnostics.Stopwatch.Frequency));
    }

    private void LogDrawn(BlazorNative.App.UiPage page, Uri url, long opened)
    {
        if (_drawn != null)
            page.Presented -= _drawn;
        _drawn = _ =>
        {
            page.Presented -= _drawn;
            _drawn = null;
            Console.WriteLine($"browser: drawn {url} {System.Diagnostics.Stopwatch.GetElapsedTime(opened).TotalMilliseconds:F0} ms after it was opened");
        };
        page.Presented += _drawn;
    }
}
