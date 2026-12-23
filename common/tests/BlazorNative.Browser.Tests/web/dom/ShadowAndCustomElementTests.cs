using BlazorNative.Browser.Tests.Web.Scripting;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// Browser-Plan WP6: shadow trees on Blazor Native's (its WE7), custom elements and their reactions, constructable sheets,
/// and what MDN's and GitHub's components read as they start.
/// </summary>
public sealed class ShadowAndCustomElementTests
{
    private static async Task<TestPage> LoadedAsync(string body = "")
    {
        TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body>" + body + "</body>");
        await page.WaitForAsync("document.readyState === 'complete'");
        return page;
    }

    [Fact]
    public async Task ShadowRootsSlotsAndRetargetedEvents()
    {
        using TestPage page = await LoadedAsync("<div id=host><span id=a slot=s>a</span><b id=b>b</b></div>");
        Assert.Equal("open|true||NotSupportedError|NotSupportedError|a|b|SLOT,DIV|true||BUTTON,DIV,#document-fragment,DIV|inner:BUTTON,BUTTON|outer:DIV,8", page.Text("""
            var r = [];
            var host = document.getElementById('host');
            var root = host.attachShadow({ mode: 'open' });
            r.push(root.mode, host.shadowRoot === root, root.activeElement);
            try { host.attachShadow({ mode: 'open' }); } catch (e) { r.push(e.name); }
            try { document.createElement('img').attachShadow({ mode: 'open' }); } catch (e) { r.push(e.name); }
            root.innerHTML = '<slot name=s id=s></slot><div id=inner><slot id=d></slot><button id=btn>go</button></div>';
            var s = root.getElementById ? root.querySelector('#s') : null;
            r.push(s.assignedNodes().map(n => n.id).join(), root.querySelector('#d').assignedElements().map(n => n.id).join());
            r.push([document.getElementById('a').assignedSlot.localName.toUpperCase(), root.host.tagName].join());
            r.push(document.getElementById('a').getRootNode() === document, document.querySelector('#btn'));
            var log = [];
            var btn = root.querySelector('#btn');
            btn.addEventListener('click', e => log.push('inner:' + e.target.tagName + ',' + e.currentTarget.tagName));
            document.body.addEventListener('click', e => log.push('outer:' + e.target.tagName + ',' + e.composedPath().length));
            var path;
            root.querySelector('#inner').addEventListener('click', e => path = e.composedPath().slice(0, 4).map(n => n.tagName || n.nodeName).join());
            btn.dispatchEvent(new MouseEvent('click', { bubbles: true, composed: true }));
            r.push(path, log.join('|'));
            r.join('|')
            """));
    }

    [Fact]
    public async Task ClosedRootsAndNonComposedEventsStayInside()
    {
        using TestPage page = await LoadedAsync("<div id=host></div>");
        Assert.Equal("|1|false", page.Text("""
            var host = document.getElementById('host');
            var root = host.attachShadow({ mode: 'closed' });
            root.innerHTML = '<p id=p>x</p>';
            var reached = 0, outside = false;
            root.addEventListener('ping', () => reached++);
            document.body.addEventListener('ping', () => outside = true);
            root.querySelector('#p').dispatchEvent(new Event('ping', { bubbles: true }));
            [host.shadowRoot, reached, outside].join('|')
            """));
    }

    [Fact]
    public async Task CustomElementsAreDefinedUpgradedAndToldOfChanges()
    {
        using TestPage page = await LoadedAsync("<x-early id=early tone=cold></x-early>");
        page.Evaluate("""
            window.log = [];
            class XEarly extends HTMLElement {
                static observedAttributes = ['tone'];
                constructor() { super(); log.push('constructed ' + this.id); }
                connectedCallback() { log.push('connected ' + this.id); }
                disconnectedCallback() { log.push('disconnected ' + this.id); }
                attributeChangedCallback(name, old, value) { log.push('attr ' + name + ' ' + old + '>' + value); }
            }
            customElements.whenDefined('x-early').then(c => log.push('defined ' + (c === XEarly)));
            customElements.define('x-early', XEarly);
            var early = document.getElementById('early');
            early.setAttribute('tone', 'warm');
            early.setAttribute('other', '1');
            var made = document.createElement('x-early'); made.id = 'made';
            document.body.append(made);
            made.remove();
            var direct = new XEarly(); direct.id = 'direct';
            log.push(direct instanceof XEarly, customElements.get('x-early') === XEarly, customElements.getName(XEarly));
            try { customElements.define('x-early', class extends HTMLElement {}); } catch (e) { log.push(e.name); }
            try { customElements.define('nodash', class extends HTMLElement {}); } catch (e) { log.push(e.name); }
            try { new HTMLElement(); } catch (e) { log.push(e.name); }
            setTimeout(() => {}, 0);
            """);
        await page.WaitForAsync("log.some(l => String(l).startsWith('defined'))");
        Assert.Equal("constructed early,attr tone null>cold,connected early,attr tone cold>warm,constructed ,connected made,disconnected made,constructed ,true,true,x-early,NotSupportedError,SyntaxError,TypeError,defined true",
            page.Text("log.join()"));
    }

    [Fact]
    public async Task ConstructedSheetsAndWhatComponentsReadAtStartup()
    {
        using TestPage page = await LoadedAsync("<div id=host></div>");
        Assert.Equal("1|1|\\31 a\\.b|true|false|true|aGk=|hi|InvalidCharacterError|true|object|true|true", page.Text("""
            var r = [];
            var sheet = new CSSStyleSheet();
            sheet.replaceSync('p { color: red }');
            r.push(sheet.insertRule('div { color: blue }', 1));
            var root = document.getElementById('host').attachShadow({ mode: 'open' });
            root.adoptedStyleSheets = [sheet];
            r.push(root.adoptedStyleSheets.length);
            r.push(CSS.escape('1a.b'), CSS.supports('display', 'flex'), CSS.supports('display', 'nonsense'), CSS.supports('(color: red) and (display: block)'));
            r.push(btoa('hi'), atob('aGk'));
            try { btoa('Ā'); } catch (e) { r.push(e.name); }
            r.push(typeof matchMedia('(min-width: 1px)').matches === 'boolean', typeof document.fonts.ready.then === 'function' ? 'object' : 'no');
            var io = new IntersectionObserver(() => {}); io.observe(document.body); io.disconnect();
            r.push(typeof ResizeObserver === 'function', document.createElement('template').content instanceof DocumentFragment);
            r.join('|')
            """));
    }
    /// <summary>A shadow tree's <c>style</c> sheets follow its changes: a style's text set, a style replaced with its
    /// parent's children, a sheet shared by two roots of the same text; other children replaced keep them.</summary>
    [Fact]
    public async Task ShadowSheetsFollowTheirStyleElements()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><div id=h1></div><div id=h2></div></body>", viewport: (800, 600));
        Assert.Equal("rgb(1, 2, 3)|rgb(1, 2, 3)|rgb(1, 2, 3)|rgb(4, 5, 6)|rgb(1, 2, 3)|rgb(7, 8, 9)|rgb(0, 0, 0)", page.Text("""
            var css = 'p { color: rgb(1, 2, 3) }', r = [];
            var roots = ['h1', 'h2'].map(id => document.getElementById(id).attachShadow({ mode: 'open' }));
            roots.forEach(root => root.innerHTML = '<style>' + css + '</style><div id=box><p id=p>x</p><span id=s>a</span></div>');
            var color = root => getComputedStyle(root.getElementById('p')).color;
            r.push(color(roots[0]), color(roots[1]));
            roots[0].getElementById('s').textContent = 'b';
            r.push(color(roots[0]));
            roots[0].querySelector('style').textContent = 'p { color: rgb(4, 5, 6) }';
            r.push(color(roots[0]), color(roots[1]));
            roots[1].getElementById('box').innerHTML = '<style>p { color: rgb(7, 8, 9) }</style><p id=p>y</p>';
            r.push(color(roots[1]));
            roots[0].innerHTML = '<p id=p>z</p>';
            r.push(color(roots[0]));
            r.join('|')
            """));
    }

    /// <summary><c>:defined</c> (Blazor Native's WE8): a custom element matches once it is upgraded; GitHub queries it.</summary>
    [Fact]
    public async Task DefinedMatchesOnceUpgraded()
    {
        using TestPage page = await LoadedAsync("<x-late id=late></x-late><p id=p></p>");
        Assert.Equal("false|true|1|true", page.Text("""
            var r = [document.getElementById('late').matches(':defined'), document.getElementById('p').matches(':defined')];
            r.push(document.querySelectorAll(':not(:defined)').length);
            customElements.define('x-late', class extends HTMLElement {});
            r.push(document.getElementById('late').matches(':defined'));
            r.join('|')
            """));
    }

    /// <summary>
    /// A clone's custom elements are upgraded once the whole clone exists, as [CEReactions] run them (a constructor sees its
    /// children and parent), and none in a document with no browsing context.
    /// </summary>
    [Fact]
    public async Task ClonesAreUpgradedOnceCompleteAndNotInDocumentsWithoutABrowsingContext()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>");
        Assert.Equal("ctor 2 DIV|attr 1 2|imported|ctor 2 DIV|attr 1 2|cloned|HTMLElement|false", page.Text("""
            var log = [];
            customElements.define('x-c', class extends HTMLElement {
                constructor() { super(); log.push('ctor ' + this.childNodes.length + ' ' + (this.parentNode && this.parentNode.nodeName)); }
                static get observedAttributes() { return ['data']; }
                attributeChangedCallback(n, o, v) { log.push('attr ' + v + ' ' + this.childNodes.length); } });
            var t = document.createElement('template');
            t.innerHTML = '<div><x-c data="1"><i></i><b></b></x-c></div>';
            var imported = document.importNode(t.content, true); log.push('imported');
            imported.firstChild.cloneNode(true); log.push('cloned');
            var other = document.implementation.createHTMLDocument('');
            var made = other.createElement('x-c');
            log.push(made.constructor.name, other.importNode(imported.firstChild, true).firstChild.matches(':defined') && log.length > 7);
            log.join('|')
            """));
    }

    /// <summary>A template's contents belong to an inert document: cloning them there upgrades nothing; a template's clone clones them.</summary>
    [Fact]
    public async Task TemplateContentsAreInertAndClonedWithTheirTemplate()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><template id=t><x-t a=1></x-t></template></body>");
        Assert.Equal("false|0|1|0|1|true|1", page.Text("""
            var made = 0;
            customElements.define('x-t', class extends HTMLElement { constructor() { super(); made++; } });
            var t = document.getElementById('t'), r = [t.content.ownerDocument === document, made];
            t.content.cloneNode(true); r.push(t.content.childNodes.length, made);
            var copy = t.cloneNode(true); r.push(copy.content.childNodes.length, copy.content.ownerDocument === t.content.ownerDocument);
            document.body.append(document.importNode(t.content, true)); r.push(made);
            r.join('|')
            """));
    }

    /// <summary>
    /// A move is a removal then an insertion (DOM §4.4 adopt): a connected custom element is told it left before it is
    /// told it is connected again, by <c>appendChild</c>, <c>insertBefore</c> and <c>adoptNode</c>; and a child that a
    /// <c>connectedCallback</c> adds is called once, when it is added.
    /// </summary>
    [Fact]
    public async Task MovesDisconnectBeforeTheyConnectAndCallbacksAddingChildrenCallThemOnce()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><div id=a></div><div id=b></div></body>");
        Assert.Equal("c:a d c:b d c:b d frag c:a d adopted false c:b", page.Text("""
            var log = [], a = document.getElementById('a'), b = document.getElementById('b');
            customElements.define('x-v', class extends HTMLElement { connectedCallback() { log.push('c:' + this.parentNode.id); } disconnectedCallback() { log.push('d'); } });
            var e = document.createElement('x-v');
            a.appendChild(e); b.appendChild(e); b.insertBefore(e, null);
            var f = document.createDocumentFragment(); f.appendChild(e); log.push('frag'); a.appendChild(f);
            document.adoptNode(e); log.push('adopted ' + e.isConnected); b.appendChild(e);
            log.join(' ')
            """));
        Assert.Equal("outer inner outer inner", page.Text("""
            var calls = [];
            customElements.define('x-in', class extends HTMLElement { connectedCallback() { calls.push('inner'); } });
            customElements.define('x-out', class extends HTMLElement { connectedCallback() { calls.push('outer'); if (!this.firstChild) this.appendChild(document.createElement('x-in')); } });
            var g = document.createDocumentFragment(); g.appendChild(document.createElement('x-out')); document.body.appendChild(g);
            document.body.appendChild(document.createElement('x-out'));
            calls.join(' ')
            """));
    }
}
