using BlazorNative.Browser.App.Components;
using BlazorNative.Browser.App.Model;
using BlazorNative.Browser.App.Native;
using BlazorNative.Browser.Web.Network;
using BlazorNative.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// browser [--Browser:Url=URL] [--Browser:Home=URL] [--Browser:Scripts=false] [--Seconds=N]: the browser's native startup
// (Browser-Plan BR0). It opens URL, else the home page (about:home); --Seconds ends it after N seconds (headless runs).
BlazorNativeHostBuilder builder = BlazorNativeHostBuilder.CreateDefault(args);
BrowserStartup.Configure(builder);
int seconds = builder.Configuration.GetValue("Seconds", 0);
return builder.Build().Run(seconds);

/// <summary>The browser's services: the network layer and the loader over it, the content area on the engine, the JS seam and the page's options.</summary>
public static class BrowserStartup
{
    public static void Configure(BlazorNativeHostBuilder builder)
    {
        builder.RootComponents.AddDocument<BrowserPage>();
        IConfiguration configuration = builder.Configuration;
        builder.Services.AddSingleton(new BrowserSettings
        {
            Home = Address.Parse(configuration["Browser:Home"]) ?? new Uri("about:home"),
            Start = Address.Parse(configuration["Browser:Url"]),
        });
        builder.Services.AddSingleton(_ => new WebNetwork());
        builder.Services.AddSingleton<IPageLoader, NetworkPageLoader>();
        // --Browser:Scripts=false runs no script, as a browser with JavaScript off.
        if (configuration.GetValue("Browser:Scripts", true))
            builder.Services.AddSingleton<IPageScripts, PageScripts>();
        else
            builder.Services.AddSingleton<IPageScripts, NoPageScripts>();
        builder.Services.AddSingleton<IContentArea, NativeContentArea>();
        builder.Services.AddSingleton<IBrowserLog, ConsoleBrowserLog>();
    }
}

/// <summary>Navigations on stdout, one line each: what a headless run and os.net's log show.</summary>
public sealed class ConsoleBrowserLog : IBrowserLog
{
    public void Navigated(Browser browser)
    {
        string line = browser.State == PageState.Shown
            ? $"browser: shown {browser.Url} \"{browser.Title}\" in {browser.LoadTime.TotalMilliseconds:F0} ms{(browser.LoadedFrom is CacheOutcome.Hit or CacheOutcome.Revalidated ? $" (cache: {browser.LoadedFrom})" : "")}"
            : $"browser: failed {browser.Url}: {browser.Error?.Heading}: {browser.Error?.Message}";
        Console.WriteLine(line);
        foreach (string diagnostic in browser.Error?.Diagnostics ?? [])
            Console.WriteLine($"browser:   {diagnostic}");
    }
}
