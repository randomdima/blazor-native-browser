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
        AddTodoMvc();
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

    /// <summary>TodoMVC's files served under <c>todo/</c>, with a probe that logs the list after each change and each fragment change.</summary>
    private void AddTodoMvc()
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
            addEventListener('hashchange', function () { console.log('todo: hash ' + location.hash); });
            setInterval(function () {
                var items = Array.prototype.map.call(document.querySelectorAll('.todo-list li'), function (li) {
                    return (li.classList.contains('completed') ? '[x] ' : '[ ] ') + li.querySelector('label').textContent;
                });
                var state = items.join(', ') + ' | ' + document.querySelector('.todo-count').textContent;
                if (state !== last)
                    console.log('todo: ' + (last = state));
            }, 50);
            """);
    }

    /// <summary>
    /// Browser-Plan WP5's gate on a framework SPA: TodoMVC's Vue 3 production build (Speedometer's, in
    /// <c>sites/todomvc-vue</c>) served locally and driven headless: three items typed and added by Enter, the second
    /// toggled. Vue needed <c>SVGElement</c>, and its <c>noscript</c> stays hidden (Blazor Native's WE6). The frames are kept
    /// to be looked at (build/test-results/browser/todomvc-vue-*.png). The code cache is on and emptied first: the first
    /// run records the bundle's images and saves them when the page is left, the second loads them and compiles the
    /// toggle's handler, which the first never ran, through the cached script's fallback (Tech-Debt J27's case).
    /// </summary>
    [Fact]
    public void TodoMvcVueAddsAndTogglesItems()
    {
        string codeCache = Path.Combine(Repository, "build", "test-results", "browser", "profile", "code-cache");
        if (Directory.Exists(codeCache))
            Directory.Delete(codeCache, recursive: true);
        string site = Path.Combine(Repository, "common", "tests", "BlazorNative.Browser.Tests", "sites", "todomvc-vue");
        foreach (string file in Directory.EnumerateFiles(site))
        {
            string name = Path.GetFileName(file);
            string type = Path.GetExtension(file) switch { ".html" => "text/html", ".css" => "text/css", ".js" => "text/javascript", _ => "text/plain" };
            string text = File.ReadAllText(file);
            if (name == "index.html")
                text = text.Replace("</body>", "<script src=\"probe.js\"></script></body>");
            _server.Add("vue/" + name, type, text);
        }
        _server.Add("vue/probe.js", "text/javascript", """
            var last = '';
            setInterval(function () {
                var items = Array.prototype.map.call(document.querySelectorAll('.todo-list li'), function (li) {
                    return (li.querySelector('.toggle').checked ? '[x] ' : '[ ] ') + li.querySelector('label').textContent;
                });
                var count = document.querySelector('.todo-count');
                var state = items.join(', ') + ' | ' + (count ? count.textContent.trim() : '');
                if (state !== last)
                    console.log('todo: ' + (last = state));
            }, 50);
            """);
        const string add = "wait 3500; click 640,209; type Buy milk; key Enter; wait 300; type Write the bindings; key Enter; wait 300; type Walk the dog; key Enter; wait 800";
        (string added, _) = Run("todomvc-vue-added", _server["vue/index.html"], add, seconds: 7, "--Browser:CodeCache=true");
        Assert.Contains("browser: console.log: todo: [ ] Buy milk, [ ] Write the bindings, [ ] Walk the dog | 3 items left", added);
        Assert.True(Directory.Exists(codeCache) && Directory.EnumerateFiles(codeCache).Any(), "the first run saved no code cache images");
        (string toggled, _) = Run("todomvc-vue-toggled", _server["vue/index.html"], add + "; click 388,331; wait 800", seconds: 8, "--Browser:CodeCache=true");
        Assert.Contains("browser: console.log: todo: [ ] Buy milk, [x] Write the bindings, [ ] Walk the dog | 2 items left", toggled);
        Assert.DoesNotContain("Uncaught", toggled);
    }

    /// <summary>
    /// Browser-Plan WP5's platform in the app: a dedicated worker fetched over HTTP echoes a transferred buffer, a cookie
    /// set by <c>document.cookie</c> reaches the server and reads back, <c>localStorage</c> holds a value, and a
    /// <c>MutationObserver</c> sees the page's change.
    /// </summary>
    [Fact]
    public void WorkersCookiesStorageAndObserversRunInTheApp()
    {
        _server.Add("platform.html", "text/html", """
            <!DOCTYPE html><title>Platform</title><p id="p"></p>
            <script>
            document.cookie = 'flavour=plain; path=/';
            localStorage.setItem('kept', 'yes');
            new MutationObserver(function (records) { console.log('platform: observed ' + records[0].type + ' ' + records[0].addedNodes.length); })
                .observe(document.body, { childList: true });
            document.body.appendChild(document.createElement('div'));
            var worker = new Worker('worker.js');
            worker.onmessage = function (e) {
                console.log('platform: worker ' + e.data.sum + ' ' + e.data.length + ', cookie ' + document.cookie + ', stored ' + localStorage.getItem('kept'));
                fetch('echo-cookie').then(function (r) { return r.text(); }).then(function (t) { console.log('platform: server saw ' + t); });
            };
            var bytes = new Uint8Array([1, 2, 3, 4]);
            worker.postMessage(bytes.buffer, [bytes.buffer]);
            console.log('platform: sent, left ' + bytes.byteLength);
            </script>
            """)
            .Add("worker.js", "text/javascript", """
            onmessage = function (e) {
                var view = new Uint8Array(e.data), sum = 0;
                for (var i = 0; i < view.length; i++) sum += view[i];
                postMessage({ sum: sum, length: view.length });
            };
            """);
        (string output, _) = Run("platform", _server["platform.html"], input: null, seconds: 4);
        Assert.Contains("browser: console.log: platform: observed childList 1", output);
        Assert.Contains("browser: console.log: platform: sent, left 0", output);
        Assert.Contains("browser: console.log: platform: worker 10 4, cookie flavour=plain, stored yes", output);
        Assert.Contains("browser: console.log: platform: server saw flavour=plain", output);
    }

    /// <summary>
    /// Browser-Plan WP3's gate on a target site: TodoMVC's filters are links to fragments that its router follows on
    /// <c>hashchange</c>; following one stays in the document, adds an entry, and the toolbar's Back returns to the last.
    /// </summary>
    [Fact]
    public void TodoMvcFiltersByFragmentAndBackReturns()
    {
        AddTodoMvc();
        const string input = "wait 1500; click 640,209; type Buy milk; key Enter; wait 300; type Write the bindings; key Enter; wait 300; type Walk the dog; key Enter; wait 600; "
            + "click 388,331; wait 600; click 712,441; wait 800; click 24,22; wait 1000";
        (string output, _) = Run("todomvc-filtered", _server["todo/index.html"], input, seconds: 9);
        string[] lines = output.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.StartsWith("browser: console.log: todo: ", StringComparison.Ordinal)).ToArray();
        int completed = Array.IndexOf(lines, "browser: console.log: todo: hash #/completed");
        Assert.True(completed > 0, output);
        Assert.Equal("browser: console.log: todo: [x] Write the bindings | 2 items left", lines[completed + 1]);
        Assert.Equal("browser: console.log: todo: hash ", lines[completed + 2]);
        Assert.Equal("browser: console.log: todo: [ ] Buy milk, [x] Write the bindings, [ ] Walk the dog | 2 items left", lines[completed + 3]);
        Assert.Equal(1, _server.Requests.Count(path => path == "/todo/index.html"));
    }

    /// <summary>
    /// Browser-Plan WP3's gate: a form typed into and submitted by its button, POSTed urlencoded to the local server,
    /// whose answer the browser shows. A first click on Send with the required field empty is refused.
    /// </summary>
    [Fact]
    public void AFormPostsAndTheResponseIsShown()
    {
        _server.Add("form.html", "text/html", """
            <!DOCTYPE html><html><head><title>Form</title><style>
            body { margin: 0; font-family: sans-serif; }
            input, textarea, button { position: absolute; left: 20px; width: 300px; height: 30px; }
            #user { top: 20px; } #note { top: 70px; height: 50px; } button { top: 140px; width: 120px; }
            </style></head><body>
            <form action="/echo" method="post">
              <input id=user name=user required>
              <textarea id=note name=note>first line</textarea>
              <input type=hidden name=_charset_>
              <button name=go value=sent>Send</button>
            </form>
            <script>document.forms[0].addEventListener('submit', e => console.log('submit by ' + e.submitter.name));</script>
            </body></html>
            """);
        string input = "wait 1200; click 80,201; wait 300; click 170,81; type Jane Doe; wait 200; click 80,201; wait 1200";
        (string output, DecodedImage frame) = Run("form-post", _server["form.html"], input, seconds: 5);
        Assert.Contains("input 'user': Please fill out this field.", output);
        Assert.Contains("browser: console.log: submit by go", output);
        Assert.Contains($"browser: shown {_server["echo"]} \"Echo POST\"", output);
        Assert.Contains("browser: console.log: echo: Echo POST |  | application/x-www-form-urlencoded | user=Jane+Doe&note=first+line&_charset_=UTF-8&go=sent", output);
        Assert.True(CountWhere(frame, (r, g, b) => r == 0xDD && g == 0xF4 && b == 0xFF) > 2_000, "the echo's body is drawn");
    }

    /// <summary>
    /// Jsfiddle-Plan JF4's gate in the app: a form clicked in the page POSTs into the frame its target names, which shows
    /// the server's answer and runs its script while the tab stays on the page; another frame's script messages the page,
    /// which answers it; both frames are drawn.
    /// </summary>
    [Fact]
    public void AFormPostsIntoANamedFrameAndFramesMessageThePage()
    {
        _server.Add("framed.html", "text/html", """
            <!DOCTYPE html><html><head><title>Framed</title><style>
            body { margin: 0; font-family: sans-serif; }
            button { position: absolute; left: 20px; top: 20px; width: 120px; height: 30px; }
            iframe { position: absolute; top: 70px; width: 500px; height: 300px; border: 0; }
            #result { left: 0; } #child { left: 520px; }
            </style></head><body>
            <form action="/echo" method="post" target="result"><input type=hidden name=user value="Jane Doe"><button>Send</button></form>
            <iframe name=result id=result></iframe>
            <iframe id=child src="framed-child.html"></iframe>
            <script>
            addEventListener('message', e => {
                console.log('page got ' + e.data + ' from child ' + (e.source === document.getElementById('child').contentWindow) + ' ' + e.origin);
                e.source.postMessage('pong', '*');
            });
            document.getElementById('result').addEventListener('load', () => console.log('result loaded ' + frames.result.location.pathname));
            </script>
            </body></html>
            """)
            .Add("framed-child.html", "text/html", """
                <!DOCTYPE html><html><body style="margin: 0; background: #2da44e">
                <script>
                addEventListener('message', e => console.log('child got ' + e.data + ' from parent ' + (e.source === parent)));
                parent.postMessage('ping', '*');
                </script></body></html>
                """);
        string input = "wait 1500; click 80,80; wait 1500";
        (string output, DecodedImage frame) = Run("framed", _server["framed.html"], input, seconds: 4);
        Assert.Contains($"browser: console.log: page got ping from child true {_server.Root.GetLeftPart(UriPartial.Authority)}", output);
        Assert.Contains("browser: console.log: child got pong from parent true", output);
        Assert.Contains("browser: console.log: echo: Echo POST |  | application/x-www-form-urlencoded | user=Jane+Doe", output);
        Assert.Contains("browser: console.log: result loaded /echo", output);
        Assert.DoesNotContain($"browser: shown {_server["echo"]}", output);
        Assert.True(CountWhere(frame, (r, g, b) => r == 0xDD && g == 0xF4 && b == 0xFF) > 2_000, "the echo's body is drawn in its frame");
        Assert.InRange(Count(frame, Green), 140_000, 150_100);
    }

    /// <summary>
    /// A frame inserted by script once the page is shown is laid out by its <c>load</c> (Speedometer-Plan, W46): its
    /// viewport and body have the iframe's size there, as the page's frame callbacks right after read them. The frame's
    /// view used to get its size at the host's next update only, so script at <c>load</c> read 0 × 0.
    /// </summary>
    [Fact]
    public void AFrameIsLaidOutByItsLoad()
    {
        _server.Add("framer.html", "text/html", """
            <!DOCTYPE html><html><head><style>body { margin: 0; } iframe { width: 500px; height: 300px; border: 0; }</style></head><body>
            <script>
            setTimeout(() => {
                const frame = document.createElement('iframe');
                document.body.append(frame);
                frame.onload = () => requestAnimationFrame(() => console.log('frame callback ' + frame.contentDocument.body.getBoundingClientRect().width));
                frame.src = 'framer-child.html';
            }, 300);
            </script></body></html>
            """)
            .Add("framer-child.html", "text/html", """
                <!DOCTYPE html><html><body style="margin: 0"><div style="height: 40px"></div>
                <script>addEventListener('load', () => console.log('child load ' + innerWidth + 'x' + innerHeight + ' body ' + document.body.getBoundingClientRect().width + ' ' + getComputedStyle(document.body).width));</script>
                </body></html>
                """, delayMilliseconds: 500);
        (string output, _) = Run("framer", _server["framer.html"], null, seconds: 4);
        Assert.Contains("browser: console.log: child load 500x300 body 500 500px", output);
        Assert.Contains("browser: console.log: frame callback 500", output);
    }

    /// <summary>
    /// Browser-Plan WP3's gate: a page's <c>pushState</c> entries and the toolbar's Back and Forward are one session
    /// history: Back stays in the document, fires <c>popstate</c> with the entry's state, and the page draws it.
    /// </summary>
    [Fact]
    public void PushStateAndTheToolbarsBackShareOneHistory()
    {
        _server.Add("history.html", "text/html", """
            <!DOCTYPE html><html><head><title>History</title><style>
            body { margin: 20px; font-family: sans-serif; } .step1 { background: #2da44e; } .step2 { background: #cf222e; }
            #box { width: 200px; height: 100px; }
            </style></head><body><h1 id=h>start</h1><div id=box></div>
            <script>
            function show(state) {
                document.getElementById('h').textContent = state ? 'step ' + state.step : 'start';
                document.getElementById('box').className = state ? 'step' + state.step : '';
            }
            addEventListener('popstate', e => { console.log('popstate ' + JSON.stringify(e.state) + ' ' + location.search + ' ' + history.length); show(e.state); });
            addEventListener('load', () => setTimeout(() => {
                history.pushState({ step: 1 }, '', '?step=1'); show(history.state);
                history.pushState({ step: 2 }, '', '?step=2'); show(history.state);
                console.log('pushed ' + history.length);
            }, 100));
            </script></body></html>
            """);
        // Back twice (to step 1, then the start), Forward once (step 1 again).
        string input = "wait 1500; click 24,22; wait 400; click 24,22; wait 400; click 62,22; wait 800";
        (string output, DecodedImage frame) = Run("pushstate-back", _server["history.html"], input, seconds: 5);
        string[] lines = output.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        Assert.Contains("browser: console.log: pushed 3", lines);
        Assert.Equal(2, lines.Count(line => line == "browser: console.log: popstate {\"step\":1} ?step=1 3"));
        Assert.Contains("browser: console.log: popstate null  3", lines);
        Assert.Equal(1, _server.Requests.Count(path => path == "/history.html"));    // every step stayed in the document
        Assert.InRange(Count(frame, Green), 19_000, 20_100);                // step 1's box, drawn after Forward
    }

    /// <summary>A script's <c>location.assign</c> and a link it clicks navigate the tab, each an entry; <c>pagehide</c> fires as each page goes.</summary>
    [Fact]
    public void ScriptNavigatesTheTab()
    {
        _server.Add("go.html", "text/html", """
            <!DOCTYPE html><title>Go</title><a id=l href="index.html">index</a>
            <script>addEventListener('pageshow', () => setTimeout(() => location.search ? document.getElementById('l').click() : location.assign('go.html?again'), 200));
            addEventListener('pagehide', () => console.log('pagehide ' + location.search));</script>
            """);
        (string output, _) = Run("script-navigates", _server["go.html"], "wait 2500", seconds: 4);
        string[] shown = output.Split('\n').Where(line => line.StartsWith("browser: shown", StringComparison.Ordinal)).ToArray();
        Assert.True(shown.Length == 3, output);
        Assert.StartsWith($"browser: shown {_server["go.html"]} ", shown[0]);
        Assert.StartsWith($"browser: shown {_server["go.html?again"]} ", shown[1]);
        Assert.StartsWith($"browser: shown {_server["index.html"]} ", shown[2]);
        Assert.Contains("browser: console.log: pagehide ?again", output);
    }

    [Fact]
    public void TheErrorPageIsDrawn()
    {
        _server.Add("broken.html", "text/html", "", status: 500);
        (string output, DecodedImage frame) = Run("error", _server["broken.html"], input: null, seconds: 3);
        Assert.Contains("browser: failed", output);
        Assert.Equal(0xF6F8FAu, Pixel(frame, 640, 700));                    // the error page's background
    }

    /// <summary>
    /// Browser-Plan BR2's gate: ten tabs opened at a page with script (a large heap of its own, a timer, animation frames,
    /// an observer, storage) and closed, five times; after each round the closed tabs' realms are gone and the managed heap
    /// is where it was after the first.
    /// </summary>
    [Fact]
    public void TenTabsOpenAndCloseWithoutGrowth()
    {
        _server.Add("heavy.html", "text/html", """
            <!DOCTYPE html><title>Heavy</title><p id="p">heavy page</p>
            <script>
            var junk = []; for (let i = 0; i < 50000; i++) junk.push({ i, s: 'x' + i });
            setInterval(() => { document.getElementById('p').textContent = 'tick ' + Date.now(); }, 50);
            requestAnimationFrame(function again() { requestAnimationFrame(again); });
            localStorage.setItem('k', 'v');
            new MutationObserver(() => {}).observe(document.body, { childList: true, subtree: true, characterData: true });
            </script>
            """);
        Uri heavy = _server["heavy.html"];
        (string output, _) = Run("tabs", heavy, input: null, seconds: 40, $"--Browser:Home={heavy}", "--Browser:TabCycles=5", "--Browser:MeasureTabs=true");
        Assert.Contains("browser: 5 tab cycles done", output);
        var rounds = output.Split('\n').Where(line => line.StartsWith("browser: tab closed, 1 open: ", StringComparison.Ordinal))
            .Select(line => System.Text.RegularExpressions.Regex.Match(line, @"(\d+) realms alive, managed heap (\d+) KiB"))
            .Select(m => (Realms: int.Parse(m.Groups[1].Value), HeapKiB: long.Parse(m.Groups[2].Value))).ToList();
        Assert.Equal(6, rounds.Count);                                      // before the first round, then after each
        Assert.All(rounds, r => Assert.Equal(1, r.Realms));
        Assert.InRange(rounds[^1].HeapKiB - rounds[1].HeapKiB, -2048, 1024);
    }

    private static (string Output, DecodedImage Frame) Run(string name, Uri url, string input, int seconds, params string[] arguments)
    {
        string results = Path.Combine(Repository, "build", "test-results", "browser");
        Directory.CreateDirectory(results);
        string png = Path.Combine(results, name + ".png");
        File.Delete(png);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = AppDirectory };
        start.ArgumentList.Add(Path.Combine(AppDirectory, "browser.dll"));
        start.ArgumentList.Add($"--Browser:Url={url}");
        start.ArgumentList.Add($"--Seconds={seconds}");
        start.ArgumentList.Add($"--Browser:Downloads={Path.Combine(results, "downloads")}");
        start.ArgumentList.Add($"--Browser:Profile={Path.Combine(results, "profile")}");
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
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
