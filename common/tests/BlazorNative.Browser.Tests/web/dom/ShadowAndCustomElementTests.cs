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
}
