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
