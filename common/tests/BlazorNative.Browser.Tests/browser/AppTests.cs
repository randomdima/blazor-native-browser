using System.Diagnostics;
using BlazorNative.Images;

namespace BlazorNative.Browser.Tests.Browser;

/// <summary>
/// The app itself, headless (Blazor Native's off-screen platform, through Vulkan): a page from a local server shown in the
/// content frame, an address typed and entered, the error page, Back. Its frames are kept in <c>build/test-results/browser/</c>.
/// </summary>
public sealed class AppTests : IDisposable
{
    private const uint Green = 0x2DA44E;
    private readonly TestServer _server = new TestServer();

    public AppTests()
    {
        _server.Add("index.html", "text/html", """
            <!DOCTYPE html>
            <html>
            <head>
                <meta charset="utf-8" />
                <title>Local test page</title>
                <link rel="stylesheet" href="css/style.css" />
            </head>
            <body>
                <h1>Hello from a local server</h1>
                <div class="block"></div>
                <p><img src="/dot.svg" alt="dot" /> An image by a root-relative URL, a sheet by a relative one.</p>
                <script>document.title = "Set by its script";</script>
            </body>
            </html>
            """)
            .Add("css/style.css", "text/css", "body { font-family: sans-serif; margin: 24px; } .block { width: 200px; height: 100px; background: #2da44e; }")
            .Add("dot.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\" width=\"40\" height=\"40\"><circle cx=\"5\" cy=\"5\" r=\"5\" fill=\"#cf222e\"/></svg>")
            .Add("bad.html", "text/html", "<html><head><title>Bad</title></head><body><p>open <b>bold</p></body></html>");
    }

    [Fact]
    public void ShowsAPageAndItsResources()
    {
        (string output, DecodedImage frame) = Run("loaded", _server["index.html"], input: null, seconds: 3);
        Assert.Contains($"browser: shown {_server["index.html"]} \"Set by its script\"", output);
        // The sheet's block, 200 x 100 CSS px at ratio 1, in the content frame below the toolbar.
        Assert.InRange(Count(frame, Green), 19_000, 20_100);
        Assert.Contains("/dot.svg", _server.Requests);
    }

    [Fact]
    public void EnterNavigatesAMalformedPageShowsAndBackReturns()
    {
        string input = $"wait 1200; click 600,22; key End; key Shift+Home; type {_server["bad.html"]}; key Enter; wait 1000; click 24,22; wait 1000";
        (string output, DecodedImage frame) = Run("back", _server["index.html"], input, seconds: 5);
        string[] lines = output.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.StartsWith("browser: shown", StringComparison.Ordinal) || line.StartsWith("browser: failed", StringComparison.Ordinal) || line.StartsWith("browser:   ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, lines.Length);
        Assert.StartsWith($"browser: shown {_server["index.html"]}", lines[0]);
        Assert.StartsWith($"browser: shown {_server["bad.html"]} \"Bad\"", lines[1]);            // Blazor Native's HTML parser recovers
        Assert.StartsWith($"browser: shown {_server["index.html"]}", lines[2]);
        Assert.InRange(Count(frame, Green), 19_000, 20_100);
    }

    /// <summary>
    /// Browser-Plan NET1 in the app: a page shows before its slow image arrives, which then shows, as does a background
    /// image only paint asks for (Blazor Native's asynchronous port, Web-Pages-Plan WE1); Back shows the page from the HTTP
    /// cache, its sheet not asked for again.
    /// </summary>
    [Fact]
    public void APageShowsBeforeItsSlowImageAndBackComesFromTheCache()
    {
        (string, string) cached = ("Cache-Control", "max-age=600");
        _server.Add("progressive.html", "text/html", """
            <!DOCTYPE html>
            <html>
            <head><title>Progressive</title><link rel="stylesheet" href="progressive.css" /></head>
            <body><div class="bg"></div><img src="slow.svg" alt="" /></body>
            </html>
            """, headers: cached)
            .Add("progressive.css", "text/css", "body { margin: 0; } .bg { width: 100px; height: 50px; background-image: url(bg.svg); }", headers: cached)
            .Add("bg.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"50\"><rect width=\"100\" height=\"50\" fill=\"#0969da\"/></svg>", headers: cached)
            .Add("slow.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"60\" height=\"60\"><rect width=\"60\" height=\"60\" fill=\"#cf222e\"/></svg>", delayMilliseconds: 1500, headers: cached);
        string input = $"wait 2500; click 600,22; key End; key Shift+Home; type {_server["index.html"]}; key Enter; wait 1200; click 24,22; wait 1500";
        (string output, DecodedImage frame) = Run("progressive", _server["progressive.html"], input, seconds: 7);
        string[] shown = output.Split('\n').Where(line => line.StartsWith("browser: shown", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, shown.Length);
        int milliseconds = int.Parse(System.Text.RegularExpressions.Regex.Match(shown[0], @" in (\d+) ms").Groups[1].Value);
        Assert.True(milliseconds < 1200, $"the page waited for its slow image: {shown[0]}");
        Assert.EndsWith("(cache: Hit)", shown[2].TrimEnd('\r'));
        Assert.Single(_server.Requests, path => path == "/progressive.html");
        Assert.Single(_server.Requests, path => path == "/progressive.css");
        Assert.InRange(Count(frame, 0x0969DA), 4_800, 5_100);      // the background, 100 × 50
        Assert.InRange(Count(frame, 0xCF222E), 3_400, 3_700);      // the slow image, 60 × 60

        // On a first visit alone too: the slow image placed after the page showed, with no input to wake the app.
        _server.Add("slow.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"60\" height=\"60\"><rect width=\"60\" height=\"60\" fill=\"#cf222e\"/></svg>", delayMilliseconds: 1500);
        (output, frame) = Run("progressive-first", new Uri(_server["progressive.html"] + "?again"), input: null, seconds: 4);
        Assert.Contains("\"Progressive\" in", output);
        Assert.InRange(Count(frame, 0xCF222E), 3_400, 3_700);
    }

    [Fact]
    public void AScriptWritesIntoThePageAndATimerChangesIt()
    {
        _server.Add("scripted.html", "text/html", """
            <!DOCTYPE html>
            <html><head><title>Scripted</title><link rel="stylesheet" href="css/style.css" /></head>
            <body>
                <script>document.write('<div class="block"></div>');</script>
                <p id="status">before the timer</p>
                <script>
                setTimeout(() => {
                    document.getElementById('status').textContent = 'changed by the timer';
                    requestAnimationFrame(() => console.log('frame after the change'));
                }, 300);
                </script>
            </body></html>
            """);
        (string output, DecodedImage frame) = Run("scripted", _server["scripted.html"], input: null, seconds: 3);
        Assert.Contains($"browser: shown {_server["scripted.html"]} \"Scripted\"", output);
        Assert.Contains($"browser: scripts {_server["scripted.html"]}: 2 run", output);
        Assert.Contains("browser: console.log: frame after the change", output);
        Assert.InRange(Count(frame, Green), 19_000, 20_100);              // the written block, styled by the page's sheet
    }

    /// <summary>
    /// Browser-Plan WP2's gate: TodoMVC's vanilla ES5 app (Speedometer 3's copy, MIT, in <c>sites/todomvc-es5</c>) on the
    /// generated DOM bindings, driven headless: three items added by typing and Enter, the second toggled by its checkbox,
    /// the first deleted by its button (shown on hover). A probe the server adds to the page logs the list after each
    /// step; the last frame of each run is kept to be looked at (build/test-results/browser/todomvc-*.png).
    /// </summary>
    [Fact]
    public void TodoMvcAddsTogglesAndDeletesItems()
    {
        string site = Path.Combine(Repository, "common", "tests", "BlazorNative.Browser.Tests", "sites", "todomvc-es5");
        foreach (string file in Directory.EnumerateFiles(site))
        {
            string name = Path.GetFileName(file);
            string type = Path.GetExtension(file) switch { ".html" => "text/html", ".css" => "text/css", ".js" => "text/javascript", _ => "text/plain" };
            string text = File.ReadAllText(file);
            if (name == "index.html")
                text = text.Replace("</body>", "<script src=\"probe.js\"></script></body>");
            _server.Add("todo/" + name, type, text);
        }
        _server.Add("todo/probe.js", "text/javascript", """
            var last = '';
            setInterval(function () {
                var items = Array.prototype.map.call(document.querySelectorAll('.todo-list li'), function (li) {
                    return (li.classList.contains('completed') ? '[x] ' : '[ ] ') + li.querySelector('label').textContent;
                });
                var state = items.join(', ') + ' | ' + document.querySelector('.todo-count').textContent;
                if (state !== last)
                    console.log('todo: ' + (last = state));
            }, 50);
            """);
        const string add = "wait 1500; click 640,209; type Buy milk; key Enter; wait 300; type Write the bindings; key Enter; wait 300; type Walk the dog; key Enter; wait 600";
        const string toggle = add + "; click 388,331; wait 600";
        const string delete = toggle + "; click 880,271; wait 300; click 880,271; wait 800";
        Uri url = _server["todo/index.html"];

        (string added, _) = Run("todomvc-added", url, add, seconds: 6);
        Assert.Contains("browser: console.log: todo: [ ] Buy milk, [ ] Write the bindings, [ ] Walk the dog | 3 items left", added);
        (string toggled, _) = Run("todomvc-toggled", url, toggle, seconds: 7);
        Assert.Contains("browser: console.log: todo: [ ] Buy milk, [x] Write the bindings, [ ] Walk the dog | 2 items left", toggled);
        (string deleted, _) = Run("todomvc-deleted", url, delete, seconds: 8);
        Assert.Contains("browser: console.log: todo: [x] Write the bindings, [ ] Walk the dog | 1 item left", deleted);
        Assert.DoesNotContain("Uncaught", deleted);
    }

    [Fact]
    public void TheErrorPageIsDrawn()
    {
        _server.Add("data.zip", "application/zip", "PK");
        (string output, DecodedImage frame) = Run("error", _server["data.zip"], input: null, seconds: 3);
        Assert.Contains("browser: failed", output);
        Assert.Equal(0xF6F8FAu, Pixel(frame, 640, 700));                    // the error page's background
    }

    private static (string Output, DecodedImage Frame) Run(string name, Uri url, string input, int seconds)
    {
        string results = Path.Combine(Repository, "build", "test-results", "browser");
        Directory.CreateDirectory(results);
        string png = Path.Combine(results, name + ".png");
        File.Delete(png);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = AppDirectory };
        start.ArgumentList.Add(Path.Combine(AppDirectory, "browser.dll"));
        start.ArgumentList.Add($"--Browser:Url={url}");
        start.ArgumentList.Add($"--Seconds={seconds}");
        start.Environment["BLAZOR_NATIVE_PLATFORM"] = "Headless";
        start.Environment["BLAZOR_NATIVE_HEADLESS_PNG"] = png;
        start.Environment["BLAZOR_NATIVE_RATIO"] = "1";
        if (input != null)
            start.Environment["BLAZOR_NATIVE_HEADLESS_INPUT"] = input;
        using Process app = Process.Start(start)!;
        Task<string> error = app.StandardError.ReadToEndAsync();
        string output = app.StandardOutput.ReadToEnd();
        Assert.True(app.WaitForExit(TimeSpan.FromSeconds(seconds + 60)), "the browser did not end");
        Assert.True(app.ExitCode == 0, $"the browser exited with {app.ExitCode} (3: no Vulkan device)\n{output}\n{error.Result}");
        File.WriteAllText(Path.Combine(results, name + ".log"), output);
        return (output, PngDecoder.Decode(File.ReadAllBytes(png)));
    }

    private static uint Pixel(DecodedImage image, int x, int y)
    {
        int at = (y * image.Width + x) * 4;
        return (uint)(image.Rgba[at] << 16 | image.Rgba[at + 1] << 8 | image.Rgba[at + 2]);
    }

    private static int Count(DecodedImage image, uint rgb) => CountWhere(image, (r, g, b) => (uint)(r << 16 | g << 8 | b) == rgb);

    private static int CountWhere(DecodedImage image, Func<int, int, int, bool> match)
    {
        int count = 0;
        for (int at = 0; at < image.Rgba.Length; at += 4)
        {
            if (match(image.Rgba[at], image.Rgba[at + 1], image.Rgba[at + 2]))
                count++;
        }
        return count;
    }

    /// <summary>The repository's root, above the test assembly's build folder.</summary>
    private static string Repository
    {
        get
        {
            for (string dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
            {
                if (File.Exists(Path.Combine(dir, "BlazorNative.Browser.proj")))
                    return dir;
            }
            throw new InvalidOperationException("not inside the repository");
        }
    }

    /// <summary>The app's own build, in the configuration the tests were built in (build/host/NAME/CONFIGURATION/TFM/).</summary>
    private static string AppDirectory
    {
        get
        {
            string here = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            string framework = Path.GetFileName(here), configuration = Path.GetFileName(Path.GetDirectoryName(here));
            return Path.Combine(Repository, "build", "bin", "BlazorNative.Browser.App", configuration!, framework!);
        }
    }

    public void Dispose() => _server.Dispose();
}
