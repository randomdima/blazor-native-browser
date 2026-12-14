namespace BlazorNative.Browser.App.Model;

/// <summary>The browser's settings from its configuration (<c>--Browser:Home</c>, <c>--Browser:Url</c>; the environment's <c>Browser__Home</c>, <c>Browser__Url</c>).</summary>
public sealed class BrowserSettings
{
    /// <summary>Where Home goes; <c>about:home</c> by default.</summary>
    public Uri Home { get; init; } = new Uri("about:home");

    /// <summary>The page opened at start; null for <see cref="Home"/>.</summary>
    public Uri Start { get; init; }

    /// <summary>
    /// With <c>--Browser:TabCycles=N</c> the browser opens ten tabs at the home page and closes them, N times, as Browser-Plan
    /// BR2's gate does, and logs each close (with <c>--Browser:MeasureTabs=true</c>, the realms alive and the heap).
    /// </summary>
    public int TabCycles { get; init; }

    /// <summary>Where files the browser does not show are saved (<c>--Browser:Downloads</c>); the user's Downloads folder by default.</summary>
    public string Downloads { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>
    /// Where the browser keeps what it caches between runs (<c>--Browser:Profile</c>), the JavaScript code cache in its
    /// <c>code-cache</c> folder: by default <c>$XDG_CACHE_HOME/blazor-native/browser</c> (<c>~/.cache</c> when unset), on
    /// Windows <c>%LOCALAPPDATA%\BlazorNative\browser</c>; null where there is no such folder (os.net), the cache then in memory only.
    /// </summary>
    public string Profile { get; init; } = DefaultProfile();

    private static string DefaultProfile()
    {
        if (OperatingSystem.IsWindows())
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return local is { Length: > 0 } ? Path.Combine(local, "BlazorNative", "browser") : null;
        }
        string cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (cache is not { Length: > 0 } || !Path.IsPathRooted(cache))
        {
            string home = Environment.GetEnvironmentVariable("HOME");
            if (home is not { Length: > 0 } || !Path.IsPathRooted(home))
                return null;
            cache = Path.Combine(home, ".cache");
        }
        return Path.Combine(cache, "blazor-native", "browser");
    }
}

/// <summary>Told of each navigation's end (the native startup writes it to stdout).</summary>
public interface IBrowserLog
{
    void Navigated(Browser browser);

    /// <summary>Tabs were closed, <paramref name="open"/> left open (BR2's gate, <see cref="BrowserSettings.TabCycles"/>).</summary>
    void TabClosed(int open)
    {
    }
}
