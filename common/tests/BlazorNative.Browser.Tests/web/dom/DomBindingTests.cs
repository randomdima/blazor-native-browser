using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Tests.Web.Scripting;
using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// The DOM's bindings generated from Web IDL (Browser-Plan WP2) as a page's script sees them: wrappers and prototypes,
/// reflection, the tree's mutations and their errors, events and handlers, markup, selectors and styles.
/// </summary>
public sealed class DomBindingTests
{
    private static string Text(JsValue v) => Conversions.ToString(v);

    [Fact]
    public async Task EachNodeHasOneWrapperOfItsInterface()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><div id=a></div><a id=l href=x></a></body>");
        Assert.Equal("true true true true true true", Text(page.Evaluate("""
            [document.body === document.body,
             document.getElementById('a') === document.querySelector('#a'),
             document.body instanceof HTMLBodyElement && document.body instanceof Element && document.body instanceof EventTarget,
             Object.getPrototypeOf(HTMLElement.prototype) === Element.prototype,
             document.createElement('div') instanceof HTMLDivElement && document.getElementById('l') instanceof HTMLAnchorElement,
             Object.prototype.toString.call(document.body) === '[object HTMLBodyElement]'].join(' ')
            """)));
        Assert.Equal("1 3 HTMLSpanElement TypeError", Text(page.Evaluate("""
            var e; try { Node.prototype.appendChild.call({}, document.body); } catch (x) { e = x; }
            [Node.ELEMENT_NODE, document.body.TEXT_NODE, document.createElement('span').constructor.name, e.name].join(' ')
            """)));
    }

    [Fact]
    public async Task AttributesAreReflectedAndListedLive()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><a id=l href='/x?y#z' class='a b' data-item-id=7>link</a></body>");
        Assert.Equal("l|a b|http://test.invalid/x?y#z|7|2|true|a b c|hidden", Text(page.Evaluate("""
            var a = document.getElementById('l');
            a.classList.add('c');
            a.dataset.state = 'hidden';
            [a.id, a.getAttribute('class').replace(' c', ''), a.href, a.dataset.itemId, a.classList.length - 1, a.classList.contains('b'),
             a.className, a.getAttribute('data-state')].join('|')
            """)));
        Assert.Equal("x|false|true", Text(page.Evaluate("""
            var a = document.getElementById('l');
            a.id = 'x';
            a.classList.toggle('a');
            [document.querySelector('a').id, a.classList.contains('a'), 'itemId' in a.dataset].join('|')
            """)));
    }

    [Fact]
    public async Task InvalidMutationsThrowDomExceptionsByName()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><div id=a><p id=b></p></div></body>");
        Assert.Equal("HierarchyRequestError 3 true|NotFoundError 8|InvalidCharacterError", Text(page.Evaluate("""
            var a = document.getElementById('a'), b = document.getElementById('b'), r = [];
            try { b.appendChild(a); } catch (e) { r.push(e.name + ' ' + e.code + ' ' + (e instanceof DOMException && e instanceof Error)); }
            try { a.removeChild(document.body); } catch (e) { r.push(e.name + ' ' + e.code); }
            try { document.createElement('a b'); } catch (e) { r.push(e.name); }
            r.join('|')
            """)));
    }

    [Fact]
    public async Task EventsCaptureBubbleStopAndRunHandlers()
    {
        using TestPage page = await TestPage.LoadAsync("""
            <!DOCTYPE html><body><div id=outer><button id=b onclick="log.push('attribute:' + event.type)">b</button></div>
            <script>var log = [];</script></body>
            """);
        Assert.Equal("capture outer:1|target b:2|handler b|bubble outer:3|bubble window|true", Text(page.Evaluate("""
            var outer = document.getElementById('outer'), b = document.getElementById('b');
            outer.addEventListener('change', function (e) { log.push('capture outer:' + e.eventPhase); }, true);
            outer.addEventListener('change', function (e) { log.push('bubble outer:' + e.eventPhase); });
            b.setAttribute('onchange', "log.push('attribute:' + event.type)");
            b.addEventListener('change', function (e) { log.push('target b:' + e.eventPhase); }, { once: true });
            b.onchange = null;
            b.onchange = function () { log.push('handler b'); };
            window.addEventListener('change', function () { log.push('bubble window'); });
            var ok = b.dispatchEvent(new Event('change', { bubbles: true, cancelable: true }));
            log.concat([ok]).join('|')
            """)));
        Assert.Equal("attribute:click|false|true", Text(page.Evaluate("""
            log = [];
            var b = document.getElementById('b');
            b.addEventListener('click', function (e) { e.preventDefault(); e.stopImmediatePropagation(); });
            b.addEventListener('click', function () { log.push('never'); });
            var e = new MouseEvent('click', { bubbles: true, cancelable: true });
            var ok = b.dispatchEvent(e);
            [log.join(','), ok, e.defaultPrevented].join('|')
            """)));
    }

    [Fact]
    public async Task MarkupIsParsedAndSerializedAndQueried()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><ul id=list></ul></body>");
        Assert.Equal("2|<li data-id=\"1\">one &amp; <b>two</b></li><li data-id=\"2\">three</li>|2|1|three", Text(page.Evaluate("""
            var list = document.getElementById('list'), children = list.children;
            list.innerHTML = '<li data-id="1">one &amp; <b>two</b></li><li data-id=2>three</li>';
            var parsed = new DOMParser().parseFromString('<p>x</p><p>y</p>', 'text/html');
            var seen = [];
            document.querySelectorAll('li').forEach(function (li) { seen.push(li.dataset.id); });
            [children.length, list.innerHTML, seen.length, parsed.body.childNodes.length - 1, list.querySelector('[data-id="2"]').textContent].join('|')
            """)));
        Assert.Equal("x,y|0", Text(page.Evaluate("""
            var list = document.getElementById('list');
            var parsed = new DOMParser().parseFromString('<li>x</li><li>y</li>', 'text/html');
            list.replaceChildren(...parsed.body.childNodes);
            [Array.prototype.map.call(list.childNodes, function (n) { return n.textContent; }).join(','), parsed.body.childNodes.length].join('|')
            """)));
    }

    [Fact]
    public async Task InlineStyleIsReadAndWrittenPerProperty()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><main id=m style='color: red'></main></body>");
        Assert.Equal("red|color: red; display: none;|none|2|display: block;", Text(page.Evaluate("""
            var m = document.getElementById('m'), r = [m.style.color];
            m.style.display = 'none';
            r.push(m.getAttribute('style'), m.style.getPropertyValue('display'), m.style.length);
            m.style.color = '';
            m.style.width = 'banana';
            m.style.display = 'block';
            r.push(m.style.cssText);
            r.join('|')
            """)));
    }

    /// <summary>
    /// A computed style is a CSSStyleProperties (CSSOM §9): its properties read by name, dashed and camel-cased, as
    /// <c>getPropertyValue</c> reads them. A test page has no view, so the values themselves are empty here.
    /// </summary>
    [Fact]
    public async Task ComputedStyleIsReadByPropertyName()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><p id=p>x</p></body>");
        Assert.Equal("true|true|true|true|true|NoModificationAllowedError", Text(page.Evaluate("""
            var s = getComputedStyle(document.getElementById('p')), r = [s instanceof CSSStyleProperties, 'color' in s, 'whiteSpace' in s];
            r.push(s.whiteSpace === s.getPropertyValue('white-space'), s['white-space'] === s.whiteSpace);
            try { s.color = 'red'; r.push('set'); } catch (e) { r.push(e.name); }
            r.join('|')
            """)));
    }

    /// <summary>
    /// CSSOM §9's resolved values: a rendered box's <c>width</c>, <c>height</c>, margins and paddings are their used
    /// values in px, by <c>box-sizing</c>, followed after a change; an inline's or a hidden element's width stays computed
    /// (Speedometer-Plan SM2: a chart library sizes itself from its parent's computed width).
    /// </summary>
    [Fact]
    public async Task ComputedBoxSizesAreTheirUsedValues()
    {
        using TestPage page = await TestPage.LoadAsync("""
            <!doctype html><html><body style="margin:0">
            <div id=a style="padding:0 10px;margin:0 auto;width:50%"><p id=c style="margin:5px 0;height:2em;font-size:10px">x</p></div>
            <div id=b style="box-sizing:border-box;padding:4px;border:3px solid">y</div><span id=s>z</span><div id=n style="display:none;width:auto"></div>
            </body></html>
            """, viewport: (800, 600));
        Assert.Equal("400px|10px|190px|10px|5px|20px|800px|auto|auto|300px", Text(page.Evaluate("""
            var g = id => getComputedStyle(document.getElementById(id)), a = g('a');
            var r = [a.width, a.paddingLeft, a.marginLeft, a.paddingRight, g('c').marginTop, g('c').height, g('b').width, g('s').width, g('n').width];
            document.getElementById('a').style.width = '300px';
            r.push(a.width);
            r.join('|')
            """)));
    }

    [Fact]
    public async Task ClickOnACheckboxTogglesItBeforeItsListenersAndFiresChange()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><input type=checkbox id=c></body>");
        Assert.Equal("click:true|input|change|true|click:false|true", Text(page.Evaluate("""
            var c = document.getElementById('c'), log = [];
            c.addEventListener('click', function () { log.push('click:' + c.checked); });
            c.addEventListener('input', function () { log.push('input'); });
            c.addEventListener('change', function () { log.push('change'); });
            c.click();
            log.push(c.checked);
            c.addEventListener('click', function (e) { e.preventDefault(); });
            c.click();
            log.push(c.checked);
            log.join('|')
            """)));
    }
    /// <summary>What BR1's target sites read at startup: dialog, Web Crypto's random numbers, User Timing, <c>navigator.languages</c>, <c>performance.timing</c>.</summary>
    [Fact]
    public async Task WhatTheTargetSitesReadAtStartup()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><dialog id=d></dialog></body>");
        page.Evaluate("""
            window.log = [];
            var d = document.getElementById('d');
            d.addEventListener('close', () => log.push('closed ' + d.returnValue));
            d.showModal(); log.push(d instanceof HTMLDialogElement, d.open);
            d.close('done'); log.push(d.open);
            var bytes = crypto.getRandomValues(new Uint8Array(16)); log.push(bytes.length, /^[0-9a-f-]{36}$/.test(crypto.randomUUID()));
            try { crypto.getRandomValues(new Float32Array(1)); } catch (e) { log.push(e.name); }
            performance.mark('a'); var m = performance.measure('m', 'a'); log.push(m.entryType, performance.getEntriesByName('a').length);
            log.push(navigator.languages.length > 0, performance.timing.navigationStart > 0);
            setTimeout(() => {}, 0);
            """);
        await page.WaitForAsync("log.length >= 11");
        Assert.Equal("true,true,false,16,true,TypeError,measure,1,true,true,closed done", page.Text("log.join()"));
    }
    /// <summary>An uncaught value that is error-like but not an Error (a DOMException, a library's object) is logged by its name and message, not as [object Object].</summary>
    [Fact]
    public async Task UncaughtErrorLikeValuesAreLoggedByTheirMessage()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>");
        page.Evaluate("""
            setTimeout(() => { throw { name: 'ParseFailure', message: 'bad input' }; }, 0);
            setTimeout(() => { document.querySelector('::nonsense'); }, 0);
            setTimeout(() => { window.done = true; }, 10);
            """);
        await page.WaitForAsync("window.done === true");
        Assert.Contains(page.Console, line => line.Contains("Uncaught ParseFailure: bad input (not an Error:", StringComparison.Ordinal));
        Assert.Contains(page.Console, line => line.Contains("Uncaught SyntaxError: '::nonsense' is not a valid selector.", StringComparison.Ordinal));
    }

    /// <summary>
    /// Interfaces scripts patch or test before they run (polyfills, decorators, feature checks): those of nodes the engine
    /// cannot make, the video element with no playback, the CSS event interfaces, and <c>document.scripts</c>.
    /// </summary>
    [Fact]
    public async Task InterfacesPolyfillsPatchExistWithTheirPrototypes()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><head><script>window.n = document.scripts.length;</script></head><body><video id=v width=320 poster=p.png></video><script></script></body>");
        Assert.Equal("true|true|function|1|2|true|true|320|http://test.invalid/p.png|0|true", Text(page.Evaluate("""
            var v = document.getElementById('v');
            [Object.getPrototypeOf(CDATASection.prototype) === Text.prototype,
             Object.getPrototypeOf(ProcessingInstruction.prototype) === CharacterData.prototype,
             typeof Object.getOwnPropertyDescriptor(ProcessingInstruction.prototype, 'target').get,
             n, document.scripts.length, document.scripts[0] instanceof HTMLScriptElement,
             v instanceof HTMLVideoElement && v instanceof HTMLMediaElement && document.createElement('video') instanceof HTMLVideoElement,
             v.width, v.poster, v.videoWidth, Array.from(document.scripts).length === 2].join('|')
            """)));
        Assert.Equal("a|1.5|::before|AnimationEvent|width|0|TransitionEvent|true", Text(page.Evaluate("""
            var a = new AnimationEvent('animationend', { animationName: 'a', elapsedTime: 1.5, pseudoElement: '::before' });
            var t = new TransitionEvent('transitionend', { propertyName: 'width', bubbles: true });
            [a.animationName, a.elapsedTime, a.pseudoElement, a.constructor.name, t.propertyName, t.elapsedTime, t.constructor.name, t.bubbles].join('|')
            """)));
    }

    /// <summary>A listener called by host code that entered no realm (a fetch's completion, the engine's notifications) runs in its own.</summary>
    [Fact]
    public async Task AListenerDispatchedFromHostCodeRunsInItsRealm()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>");
        page.Evaluate("document.addEventListener('ping', () => window.r = (5).toFixed(1) + 'abc'.length)");
        var document = (JsObject)page.Evaluate("document").O;
        DomRealm dom = DomRealm.Of(page.Scripting.Realm);
        page.Thread.Invoke(() =>
        {
            Realm previous = Realm.CurrentOrNull;
            Realm.Current = null;
            try
            {
                return EventTargetImpl.Dispatch(dom, document, EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, "ping"));
            }
            finally
            {
                Realm.Current = previous;
            }
        });
        Assert.Equal("5.03", page.Text("window.r"));
        Assert.DoesNotContain(page.Console, line => line.Contains("Uncaught", StringComparison.Ordinal));
    }

    /// <summary>An idle callback that asks again runs in the next idle period, after a frame: not once a task, which spun 865,191 times in 2 s.</summary>
    [Fact]
    public async Task AnIdleCallbackThatAsksAgainRunsOncePerFrame()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>");
        page.Evaluate("""
            window.idle = 0; window.drawn = 0;
            (function again(d) { idle++; if (d.timeRemaining() > 50) idle = -1e9; requestIdleCallback(again); })({ timeRemaining: () => 0 });
            (function frame() { drawn++; requestAnimationFrame(frame); })();
            """);
        await Task.Delay(300);
        string[] counts = page.Text("[idle, drawn].join()").Split(',');
        (int idle, int frames) = (int.Parse(counts[0]), int.Parse(counts[1]));
        Assert.InRange(idle, 2, frames + 2);
    }

    [Fact]
    public async Task ComputedStyleGivesCustomProperties()
    {
        using TestPage page = await TestPage.LoadAsync("""
            <!DOCTYPE html><html><head><style>:root { --ratio:  16 ; } #a { --w: 9px; } #a.x { --ratio: 4; }</style></head>
            <body><div id=a class=x><p id=p style="--inline: calc(1px + 2px)">t</p></div></body></html>
            """, viewport: (800, 600));
        Assert.Equal("16|4|9px|4|calc(1px + 2px)||", Text(page.Evaluate("""
            var g = id => getComputedStyle(document.getElementById(id));
            [getComputedStyle(document.documentElement).getPropertyValue('--ratio'), g('a').getPropertyValue('--ratio'),
             g('p').getPropertyValue('--w'), g('p').getPropertyValue('--ratio'), g('p').getPropertyValue('--inline'),
             g('p').getPropertyValue('--none'), g('p').getPropertyValue('--W')].join('|')
            """)));
    }

    /// <summary><c>document.all</c> is the one falsy object ([[IsHTMLDDA]]): a sanitizer tells a missing value from it by <c>!== document.all</c>.</summary>
    [Fact]
    public async Task DocumentAllIsAnUndefinedLikeCollection()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><p id=x></p></body>");
        Assert.Equal("undefined|true|true|false|true|P|P||true|[object HTMLAllCollection]", Text(page.Evaluate("""
            var a = document.all, u;
            [typeof a, !a, a == undefined, a === undefined, !u && u !== a, a.x.nodeName, a.item('x').nodeName, a.namedItem('none'),
             a === document.all && a.length === document.getElementsByTagName('*').length, Object.prototype.toString.call(a)].join('|')
            """)));
    }

    /// <summary>A legacy platform object's names come and go without its shape changing, so no cached lookup may answer
    /// for it; an element's setters are found through its shape's lookups.</summary>
    [Fact]
    public async Task KeyedAccessSeesALegacyObjectsNamesComeAndGo()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><p></p><p></p><form></form></body>");
        Assert.Equal("undefined,undefined|v|undefined|data-a=2|undefined,p1|undefined|undefined,s,s|null|c3,c3|4|undefined,undefined|INPUT,INPUT", page.Text("""
            var get = (o, k) => o[k], set = (o, k, v) => { o[k] = v; }, r = [], ps = document.getElementsByTagName('p');
            function many(f) { var v; for (var i = 0; i < 5; i++) v = f(); return v; }
            var late = o => o.late;
            r.push([many(() => get(ps[0].dataset, 'a')), many(() => get(ps[1].dataset, 'a'))].map(String).join());
            ps[0].dataset.a = 'v'; r.push(get(ps[0].dataset, 'a')); r.push(String(get(ps[1].dataset, 'a')));
            for (var i = 0; i < 5; i++) set(ps[1].dataset, 'a', '2'); r.push('data-a=' + ps[1].getAttribute('data-a'));
            var before = many(() => get(ps, 'n1')); ps[1].id = 'n1'; r.push(String(before) + ',' + (get(ps, 'n1') === ps[1] ? 'p1' : 'stale'));
            ps[1].id = ''; r.push(String(get(ps, 'n1')));
            var st = many(() => get(localStorage, 'kk')); for (var i = 0; i < 5; i++) set(localStorage, 'kk', 's'); r.push([String(st), get(localStorage, 'kk'), localStorage.getItem('kk')].join());
            localStorage.removeItem('kk'); r.push(String(localStorage.getItem('kk')));
            for (var i = 0; i < 4; i++) { set(ps[0], 'className', 'c' + i); set(ps[1], 'className', 'c' + i); } r.push(ps[0].className + ',' + ps[1].getAttribute('class'));
            for (var i = 0; i < 5; i++) set(ps[0], 'expando', i); r.push(get(ps[0], 'expando'));
            var form = document.querySelector('form'); r.push([many(() => get(form, 'late')), many(() => late(form))].map(String).join());
            var input = document.createElement('input'); input.name = 'late'; form.appendChild(input);
            r.push([get(form, 'late')?.tagName, late(form)?.tagName].join());
            r.join('|')
            """));
    }
}
