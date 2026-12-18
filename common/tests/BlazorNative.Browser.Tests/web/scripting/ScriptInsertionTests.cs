namespace BlazorNative.Browser.Tests.Web.Scripting;

/// <summary>
/// Tech-Debt W35: script elements that script inserts (HTML §4.12.1.1 for scripts not parser-inserted): inline ones run at
/// insertion, external ones as they arrive or in insertion order, with <c>load</c> and <c>error</c>, each at most once.
/// </summary>
public sealed class ScriptInsertionTests
{
    [Fact]
    public async Task InlineScriptsRunAtInsertionOnceAndOnlyWhenScriptMadeThem()
    {
        using TestPage page = await TestPage.LoadAsync("""
            <!DOCTYPE html>
            <script>window.log = [];</script>
            <script id="empty"></script>
            <script>document.write('<script>log.push("written " + (document.currentScript !== null))<\/script>');</script>
            <template id="t"><script>log.push('template clone');</script></template>
            """);
        Assert.Equal("written true", page.Text("log.join()"));
        Assert.Equal("a|a self|a again|empty|template clone|b", page.Text("""
            log = [];
            var s = document.createElement('script');
            s.text = "log.push('a'); if (document.currentScript === s) log.push('a self');";
            document.body.appendChild(s);
            document.head.appendChild(s);                   // moved: already started
            document.body.appendChild(s.cloneNode(true));   // a clone keeps the flag
            var late = document.createElement('script');
            document.body.appendChild(late);
            late.textContent = "log.push('a again');";      // no text when connected: runs when its children change
            late.textContent = "log.push('never');";
            document.getElementById('empty').appendChild(document.createTextNode("log.push('empty')"));
            document.body.appendChild(document.importNode(document.getElementById('t').content, true));
            var div = document.createElement('div');
            div.innerHTML = "<script>log.push('innerHTML')<\/script>";
            document.body.appendChild(div);
            document.body.insertAdjacentHTML('beforeend', "<script>log.push('insertAdjacentHTML')<\/script>");
            var range = document.createRange();
            range.selectNode(document.body);
            document.body.appendChild(range.createContextualFragment("<script>log.push('b')<\/script>"));
            for (var type of ['text/plain', 'module', 'text/javascript']) {
                var t = document.createElement('script');
                t.type = type;
                if (type === 'text/javascript') t.noModule = true;
                t.text = type === 'module' ? "log.push('module')" : "log.push('" + type + "')";
                document.body.appendChild(t);
            }
            var detached = document.createElement('script');
            detached.text = "log.push('detached')";
            var typed = document.createElement('script');
            typed.type = 'text/plain';
            typed.textContent = "log.push('child removed')";
            var child = typed.appendChild(document.createElement('span'));
            document.body.appendChild(typed);
            typed.type = '';
            child.remove();                                 // a removal prepares nothing
            log.join('|')
            """));
        await page.WaitForAsync("log.length === 7");
        Assert.Equal("a,a self,a again,empty,template clone,b,module", page.Text("log.join()"));
    }

    [Fact]
    public async Task ExternalScriptsRunAsTheyArriveOrInOrderWithLoadAndError()
    {
        var files = new Dictionary<string, (string, int)>
        {
            ["slow.js"] = ("log.push('slow ' + (document.currentScript && document.currentScript.id));", 150),
            ["fast.js"] = ("log.push('fast');", 0),
            ["first.js"] = ("log.push('first');", 150),
            ["second.js"] = ("log.push('second');", 0),
        };
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><script>window.log = [];</script>", files);
        Assert.Equal("true|false|true", page.Text("""
            function add(src, id, async) {
                var s = document.createElement('script');
                s.id = id;
                if (async !== undefined) s.async = async;
                s.onload = () => log.push('load ' + id);
                s.onerror = () => log.push('error ' + id);
                s.src = src;
                document.head.appendChild(s);
                return s;
            }
            var a = add('slow.js', 'slow');
            add('fast.js', 'fast');
            var b = add('first.js', 'first', false);
            add('second.js', 'second', false);
            add('missing.js', 'missing');
            var empty = document.createElement('script');
            empty.src = '';
            empty.onerror = () => log.push('error empty');
            document.head.appendChild(empty);
            [a.async, b.async, a.hasAttribute('async') === false].join('|')
            """));
        await page.WaitForAsync("log.length === 10");
        string[] log = page.Text("log.join()").Split(',');
        Assert.True(Array.IndexOf(log, "fast") < Array.IndexOf(log, "slow slow"), string.Join(",", log));
        Assert.True(Array.IndexOf(log, "first") < Array.IndexOf(log, "second"), string.Join(",", log));
        foreach (string id in new[] { "slow", "fast", "first", "second" })
            Assert.Equal(Array.IndexOf(log, "load " + id) - 1, Array.IndexOf(log, log.First(l => l.StartsWith(id, StringComparison.Ordinal))));
        Assert.Contains("error missing", log);
        Assert.Contains("error empty", log);
    }

    [Fact]
    public async Task ABundlersChunkLoaderLoadsItsChunksThroughScriptElements()
    {
        var files = new Dictionary<string, (string, int)>
        {
            ["chunk-1.js"] = ("(self.chunks = self.chunks || []).push([1, { greet: name => 'hello ' + name }]);", 40),
            ["chunk-2.js"] = ("(self.chunks = self.chunks || []).push([2, { shout: text => text.toUpperCase() }]);", 10),
        };
        using TestPage page = await TestPage.LoadAsync("""
            <!DOCTYPE html>
            <script>
            var installed = {};
            function loadChunk(id) {
                return new Promise((resolve, reject) => {
                    var script = document.createElement('script');
                    script.charset = 'utf-8';
                    script.src = 'chunk-' + id + '.js';
                    script.onerror = () => reject(new Error('chunk ' + id + ' failed'));
                    script.onload = () => {
                        for (var [chunk, exports] of self.chunks) installed[chunk] = exports;
                        resolve(installed[id]);
                    };
                    document.head.appendChild(script);
                });
            }
            Promise.all([loadChunk(1), loadChunk(2)])
                .then(([a, b]) => window.result = b.shout(a.greet('chunks')))
                .then(() => loadChunk(3)).catch(e => window.failure = e.message);
            </script>
            """, files);
        await page.WaitForAsync("window.failure !== undefined");
        Assert.Equal("HELLO CHUNKS|chunk 3 failed", page.Text("result + '|' + failure"));
    }

    [Fact]
    public async Task ModuleScriptsInsertedByScriptRunWithLoadAndError()
    {
        var files = new Dictionary<string, (string, int)>
        {
            ["lib.js"] = ("export const value = 'lib';", 20),
            ["main.js"] = ("import { value } from './lib.js'; log.push('main ' + value + ' ' + (document.currentScript === null));", 0),
            ["broken.js"] = ("import './absent.js'; log.push('never');", 0),
        };
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><script>window.log = [];</script>", files);
        page.Evaluate("""
            for (var src of ['main.js', 'broken.js']) {
                var m = document.createElement('script');
                m.type = 'module';
                m.src = src;
                m.onload = (e) => log.push('load ' + e.target.src.split('/').pop());
                m.onerror = (e) => log.push('error ' + e.target.src.split('/').pop());
                document.body.appendChild(m);
            }
            var inline = document.createElement('script');
            inline.type = 'module';
            inline.textContent = "import { value } from './lib.js'; log.push('inline ' + value);";
            document.body.appendChild(inline);
            """);
        await page.WaitForAsync("log.length === 4");
        string log = page.Text("log.sort().join()");
        Assert.Equal("error broken.js,inline lib,load main.js,main lib true", log);
    }

    [Fact]
    public async Task AScriptInsertedIntoAFramesDocumentRunsInTheFramesRealmUnlessItIsSandboxed()
    {
        var files = new Dictionary<string, (string, int)> { ["frame.js"] = ("window.external1 = Array === top.Array ? 'page' : 'frame';", 0) };
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><iframe id=f></iframe><iframe id=sandboxed sandbox=allow-same-origin></iframe>", files);
        await page.WaitForAsync("document.readyState === 'complete'");
        Assert.Equal("frame|undefined|undefined", page.Text("""
            var f = document.getElementById('f'), d = f.contentDocument;
            var s = d.createElement('script');
            s.text = "window.inline1 = Array === top.Array ? 'page' : 'frame';";
            d.body.appendChild(s);
            var e = d.createElement('script');
            e.src = 'frame.js';
            d.body.appendChild(e);
            var sd = document.getElementById('sandboxed').contentDocument, ss = sd.createElement('script');
            ss.text = 'window.sandboxRan = true;';
            sd.body.appendChild(ss);
            f.contentWindow.inline1 + '|' + window.inline1 + '|' + document.getElementById('sandboxed').contentWindow.sandboxRan
            """));
        await page.WaitForAsync("document.getElementById('f').contentWindow.external1 !== undefined");
        Assert.Equal("frame", page.Text("document.getElementById('f').contentWindow.external1"));
    }
}
