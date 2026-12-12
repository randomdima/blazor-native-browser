using System.Diagnostics;
using BlazorNative.Components;
using BlazorNative.Dom;
using BlazorNative.Mirror;
using BlazorNative.Text;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorNative.Browser.Tests.Browser;

/// <summary>
/// The browser as a view of another app's page, as an os.net desktop tab runs it (Blazor Native's Mirror-Plan N6, N10;
/// Tech-Debt B2): a host page in this process whose frame starts the browser as a view, off screen. The page in the
/// browser's content frame is a frame document the browser supplies through its view's mirror, laid out by the host.
/// </summary>
public sealed class ViewTests : IDisposable
{
    private const int Width = 1280, Height = 800;
    private readonly TestServer _server = new TestServer();

    public ViewTests()
    {
        _server.Add("view.html", "text/html", """
            <!DOCTYPE html>
            <html>
            <head><title>In a view</title><link rel="stylesheet" href="css/view.css" /></head>
            <body><div class="block"></div><a id="next" href="next.html">Next</a><img id="dot" src="/dot.svg" alt="dot" /></body>
            </html>
            """)
            .Add("css/view.css", "text/css", "body { margin: 0; } .block { width: 200px; height: 100px; } a { display: block; height: 20px; } img { display: block; }")
            .Add("dot.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\" width=\"40\" height=\"40\"><circle cx=\"5\" cy=\"5\" r=\"5\" fill=\"#cf222e\"/></svg>")
            .Add("next.html", "text/html", "<!DOCTYPE html><html><head><title>Next</title></head><body><h1 id=\"heading\">The next page</h1></body></html>");
    }

    [Fact]
    public void APageShowsInTheContentFrameOfAViewAndALinkInItNavigatesAndBackReturns()
    {
        BlazorNativeHostBuilder builder = BlazorNativeHostBuilder.CreateDefault();
        builder.HostPageMarkup = $"""
            <!DOCTYPE html><html><head><style>html, body {"{"} margin: 0; {"}"} iframe {"{"} display: block; border: 0; width: {Width}px; height: {Height}px; {"}"}</style></head>
            <body><iframe src="/apps/browser/"></iframe></body></html>
            """;
        Uri start = _server["view.html"];
        builder.Views.Add("browser", _ =>
        {
            BlazorNativeHostBuilder guest = BlazorNativeHostBuilder.CreateDefault([$"--Browser:Url={start}"]);
            BrowserStartup.Configure(guest);
            using BlazorNativeHost app = guest.Build();
            return app.Run();
        });
        using BlazorNativeHost host = builder.Build();
        TextPort text = TextPort.Load(Path.Combine(AppContext.BaseDirectory, "fonts"));
        host.Start(text, new GlyphCache(text));
        var views = host.Services.GetRequiredService<BlazorNativeViews>();

        Until(host, () => Page(views)?.Document?.GetElementById("dot") != null, "the page in the content frame");
        MirrorApplier page = Page(views);
        MirrorApplier browser = views["browser"].Applier;
        Until(host, () => browser.View.Frames.ViewOf(Find(browser.Document, e => e.Tag == KnownAtoms.Iframe)) == page.View, "the frame showing the page");
        Element block = Find(page.Document, e => e.HasClass("block"));
        Assert.Equal((200, 100), (page.View.Layout.BoxOf(block).Width / 64, page.View.Layout.BoxOf(block).Height / 64));    // its sheet
        Until(host, () => page.View.Layout.BoxOf(page.Document.GetElementById("dot")).Height / 64 == 40, "the image laid out");
        Assert.Contains("/dot.svg", _server.Requests);
        Assert.Equal("In a view · Browser", browser.Title);

        // A link followed in the page: the browser navigates, and the frame shows the next page.
        Click(host, browser, page, page.Document.GetElementById("next"));
        Until(host, () => Page(views)?.Document?.GetElementById("heading") != null, "the next page after the link");
        Assert.Equal(MirrorState.Closed, page.State);
        Until(host, () => browser.Title == "Next · Browser", "the next page's title");

        // Back, the browser's own button in the view.
        Click(host, browser, null, Find(browser.Document, e => e.HasClass("back")));
        Until(host, () => Page(views)?.Document?.GetElementById("dot") != null, "the first page again after Back");
        Until(host, () => browser.Title == "In a view · Browser", "the first page's title again");
    }

    private static Element Find(Document document, Func<Element, bool> match)
    {
        var stack = new Stack<Element>([document.DocumentElement]);
        while (stack.TryPop(out Element element))
        {
            if (match(element))
                return element;
            for (Element child = element.FirstElementChild; child != null; child = child.NextElementSibling)
                stack.Push(child);
        }
        throw new InvalidOperationException("no such element");
    }

    /// <summary>The applier of the page the browser's content frame shows; null before one.</summary>
    private static MirrorApplier Page(BlazorNativeViews views) => views["browser"]?.Applier.FrameDocuments.SingleOrDefault(applier => applier.State == MirrorState.Open);

    /// <summary>A click on <paramref name="element"/> of the browser's document, or of the page in its frame, through the host's input.</summary>
    private static void Click(BlazorNativeHost host, MirrorApplier browser, MirrorApplier page, Element element)
    {
        Layout.LayoutRect view = host.Page.View.Layout.BoxOf(browser.Frame);
        Layout.LayoutRect box = (page ?? browser).View.Layout.BoxOf(element);
        Layout.LayoutRect frame = page != null ? browser.View.Layout.BoxOf(page.Frame) : default;
        int x = (view.X + frame.X + box.X + box.Width / 2) / 64, y = (view.Y + frame.Y + box.Y + box.Height / 2) / 64;
        host.Page.Interaction.PointerMove(x, y);
        host.Page.Interaction.PointerDown(Interaction.PrimaryButton, x, y);
        host.Page.Interaction.PointerUp(Interaction.PrimaryButton, x, y);
    }

    /// <summary>Host frames until <paramref name="done"/>, the browser running on its thread meanwhile.</summary>
    private static void Until(BlazorNativeHost host, Func<bool> done, string what)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            host.Pump();
            host.Page.BeforeUpdate?.Invoke();
            host.Page.Refresh();
            host.Page.View.Update(Width, Height);
            host.Page.AfterUpdate?.Invoke();
            if (done())
                return;
            Assert.True(clock.ElapsedMilliseconds < 20_000, $"timed out waiting for {what}");
            Thread.Sleep(5);
        }
    }

    public void Dispose() => _server.Dispose();
}
