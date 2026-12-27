using BlazorNative.Browser.Tests.Web.Scripting;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// Browser-Plan WP5: Web Storage, MessageChannel and structured clone with transfer, MutationObserver,
/// requestIdleCallback, and dedicated workers on their own threads.
/// </summary>
/// <remarks>The pages share one origin's <c>localStorage</c> with every test of the process: each test uses keys of its own.</remarks>
public sealed class StorageAndMessagingTests
{
    private static async Task<TestPage> LoadedAsync(Dictionary<string, (string Text, int DelayMs)> files = null)
    {
        TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><p id=p>a</p></body>", files);
        await page.WaitForAsync("document.readyState === 'complete'");
        return page;
    }

    [Fact]
    public async Task StorageKeepsItemsAsNamedPropertiesAndBroadcastsChanges()
    {
        using TestPage writer = await LoadedAsync();
        using TestPage reader = await LoadedAsync();
        reader.Evaluate("window.seen = []; addEventListener('storage', e => seen.push(e.key + ':' + e.oldValue + '>' + e.newValue + ':' + (e.storageArea === localStorage)))");
        Assert.Equal("1|v|true|9vv||0|QuotaExceededError", writer.Text("""
            var r = [];
            localStorage.clear();
            localStorage.setItem('wp5-a', 'v'); r.push(localStorage.length, localStorage['wp5-a'], 'wp5-a' in localStorage);
            localStorage['9'] = '9v'; r.push(localStorage.getItem('9') + localStorage.getItem('wp5-a'));
            delete localStorage['9']; r.push(localStorage.getItem('9'));
            sessionStorage.setItem('s', 'x'); sessionStorage.removeItem('s'); r.push(sessionStorage.length);
            try { localStorage.setItem('big', 'x'.repeat(6 * 1024 * 1024)); } catch (e) { r.push(e.name); }
            r.join('|')
            """));
        // The area is shared with tests running beside this one: only this one's keys (clear() broadcasts a null key).
        await reader.WaitForAsync("seen.filter(s => /^(wp5-a|9):/.test(s)).length >= 3");
        Assert.Equal("wp5-a:null>v:true,9:null>9v:true,9:9v>null:true", reader.Text("seen.filter(s => /^(wp5-a|9):/.test(s)).slice(0, 3).join()"));
        writer.Evaluate("localStorage.clear()");
    }

    [Fact]
    public async Task ChannelsCloneAndTransfer()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            window.log = [];
            var c = new MessageChannel();
            c.port1.onmessage = e => {
                var d = e.data;
                log.push(d.map.get('k'), d.set.has(2), d.date.getTime(), d.re.flags, d.big === 10n, d.bytes[1], d.view.getUint8(0),
                    d.blob.size, d.self === d, e.ports.length);
                e.ports[0].postMessage('via transferred');
            };
            var inner = new MessageChannel();
            inner.port1.onmessage = e => log.push(e.data);
            var buf = new Uint8Array([7, 8, 9]).buffer;
            var data = { map: new Map([['k', 'v']]), set: new Set([2]), date: new Date(5), re: /x/gi, big: 10n,
                bytes: new Uint8Array(buf), view: new DataView(buf, 2), blob: new Blob(['abc']) };
            data.self = data;
            c.port2.postMessage(data, [buf, inner.port2]);
            log.push('detached ' + buf.byteLength);
            try { c.port2.postMessage(1, [c.port2]); } catch (e) { log.push(e.name); }
            try { structuredClone(() => 1); } catch (e) { log.push(e.name); }
            log.push(structuredClone(new Map([[1, { a: 2 }]])).get(1).a);
            """);
        await page.WaitForAsync("log.length >= 15");
        Assert.Equal("detached 0,DataCloneError,DataCloneError,2,v,true,5,gi,true,8,9,3,true,1,via transferred", page.Text("log.join()"));
    }

    [Fact]
    public async Task MutationObserversGetRecordsAtTheMicrotask()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            window.log = [];
            var p = document.getElementById('p');
            var mo = new MutationObserver((records, observer) => {
                log.push(observer === mo);
                for (var r of records)
                    log.push(r.type + ':' + (r.attributeName || '') + ':' + r.oldValue + ':' + r.addedNodes.length + '/' + r.removedNodes.length);
            });
            mo.observe(document.body, { childList: true, subtree: true, attributes: true, attributeOldValue: true, characterData: true, characterDataOldValue: true });
            p.id = 'q';
            p.firstChild.data = 'b';
            p.appendChild(document.createElement('i'));
            p.textContent = 'c';
            log.push('sync ' + log.length);
            var other = new MutationObserver(() => {});
            other.observe(p, { attributes: true });
            p.className = 'x';
            log.push('taken ' + other.takeRecords().length);
            try { other.observe(p, {}); } catch (e) { log.push(e.name); }
            setTimeout(() => {}, 0);
            """);
        await page.WaitForAsync("log.length >= 9");
        Assert.Equal("sync 0,taken 1,TypeError,true,attributes:id:p:0/0,characterData::a:0/0,childList::null:1/0,childList::null:1/2,attributes:class:null:0/0",
            page.Text("log.join()"));
    }

    [Fact]
    public async Task IdleCallbacksRunWithADeadline()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            window.log = [];
            var cancelled = requestIdleCallback(() => log.push('cancelled'));
            requestIdleCallback(d => log.push(d.timeRemaining() > 0 && d.timeRemaining() <= 50, d.didTimeout));
            cancelIdleCallback(cancelled);
            """);
        await page.WaitForAsync("log.length >= 2");
        Assert.Equal("true,false", page.Text("log.join()"));
    }

    [Fact]
    public async Task ADedicatedWorkerRunsOnItsOwnThreadAndExchangesMessages()
    {
        var files = new Dictionary<string, (string, int)>
        {
            ["worker.js"] = ("""
                importScripts('helper.js');
                onmessage = e => postMessage({ doubled: double(new Uint8Array(e.data)[0]), name: self.name, document: typeof document, window: typeof window, href: location.pathname });
                """, 0),
            ["helper.js"] = ("function double(x) { return x * 2; }", 0),
            ["broken.js"] = ("throw new Error('broken worker');", 0),
        };
        using TestPage page = await LoadedAsync(files);
        page.Evaluate("""
            window.log = [];
            var w = new Worker('worker.js', { name: 'wk' });
            w.onmessage = e => { log.push(JSON.stringify(e.data)); w.terminate(); };
            var buf = new Uint8Array([21]).buffer;
            w.postMessage(buf, [buf]);
            var broken = new Worker('broken.js');
            broken.onerror = e => { log.push('error ' + /broken worker/.test(e.message)); e.preventDefault(); };
            var missing = new Worker('missing.js');
            missing.onerror = e => log.push('missing ' + e.type);
            """);
        await page.WaitForAsync("log.length >= 3");
        string log = page.Text("log.sort().join('|')");
        Assert.Equal("error true|missing error|{\"doubled\":42,\"name\":\"wk\",\"document\":\"undefined\",\"window\":\"undefined\",\"href\":\"/worker.js\"}", log);
    }
    /// <summary>A worker's script, and a script it imports, from blob URLs (File API §8; Speedometer-Plan SM1).</summary>
    [Fact]
    public async Task AWorkerRunsFromABlobUrl()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            window.log = [];
            var helper = URL.createObjectURL(new Blob(['self.double = x => x * 2;'], { type: 'text/javascript' }));
            var w = new Worker(URL.createObjectURL(new Blob(['importScripts("' + helper + '"); postMessage(double(21));'])));
            w.onmessage = e => { log.push(e.data); w.terminate(); };
            w.onerror = e => log.push('error ' + e.message);
            """);
        await page.WaitForAsync("log.length >= 1");
        Assert.Equal("42", page.Text("log.join()"));
    }

    /// <summary>A SharedArrayBuffer is shared with a worker (its memory, not a copy), and <c>terminate()</c> stops a worker in an endless loop.</summary>
    [Fact]
    public async Task AWorkerSharesMemoryAndTerminateStopsItsLoop()
    {
        var files = new Dictionary<string, (string, int)>
        {
            ["spin.js"] = ("""
                onmessage = e => {
                    const counter = new Int32Array(e.data);
                    postMessage('spinning');
                    for (;;) Atomics.add(counter, 0, 1);
                };
                """, 0),
        };
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>", files);
        await page.WaitForAsync("document.readyState === 'complete'");
        page.Evaluate("""
            window.shared = new SharedArrayBuffer(4);
            window.counter = new Int32Array(shared);
            window.spinner = new Worker('spin.js');
            window.state = 'started';
            spinner.onmessage = () => { state = 'spinning'; };
            spinner.postMessage(shared);
            """);
        await page.WaitForAsync("state === 'spinning' && Atomics.load(counter, 0) > 1000");
        page.Evaluate("spinner.terminate()");
        await Task.Delay(300);
        string stopped = page.Text("Atomics.load(counter, 0)");
        await Task.Delay(300);
        Assert.Equal(stopped, page.Text("Atomics.load(counter, 0)"));
    }

    /// <summary>A worker blocked in <c>Atomics.wait</c> ends with its page, as does an <c>AbortSignal.timeout</c> or a
    /// <c>waitAsync</c> still to come: each kept the realm, and its thread or timer the app (Memory-Plan ME12).</summary>
    [Fact]
    public async Task APageLeftEndsItsBlockedWorkersAndTimers()
    {
        var files = new Dictionary<string, (string, int)>
        {
            ["block.js"] = ("onmessage = e => { postMessage('blocking'); Atomics.wait(new Int32Array(e.data), 0, 0); };", 0),
        };
        WeakReference realm = await LeavePageWaiting(files);
        for (int i = 0; i < 50 && realm.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(20);
        }
        Assert.False(realm.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LeavePageWaiting(Dictionary<string, (string, int)> files)
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>", files);
        await page.WaitForAsync("document.readyState === 'complete'");
        page.Evaluate("""
            window.shared = new SharedArrayBuffer(8);
            window.state = 'started';
            window.blocked = new Worker('block.js');
            blocked.onmessage = () => { state = 'blocking'; };
            blocked.postMessage(shared);
            window.signal = AbortSignal.timeout(3600000);
            window.waits = [Atomics.waitAsync(new Int32Array(shared), 1, 0), Atomics.waitAsync(new Int32Array(shared), 1, 0, 3600000)];
            """);
        await page.WaitForAsync("state === 'blocking'");
        return new WeakReference(page.Scripting.Realm);
    }
}
