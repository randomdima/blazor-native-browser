namespace BlazorNative.Browser.App.Model;

/// <summary>The browser's settings from its configuration (<c>--Browser:Home</c>, <c>--Browser:Url</c>; the environment's <c>Browser__Home</c>, <c>Browser__Url</c>).</summary>
public sealed class BrowserSettings
{
    /// <summary>Where Home goes; <c>about:home</c> by default.</summary>
    public Uri Home { get; init; } = new Uri("about:home");

    /// <summary>The page opened at start; null for <see cref="Home"/>.</summary>
    public Uri Start { get; init; }
}

/// <summary>Told of each navigation's end (the native startup writes it to stdout).</summary>
public interface IBrowserLog
{
    void Navigated(Browser browser);
}
