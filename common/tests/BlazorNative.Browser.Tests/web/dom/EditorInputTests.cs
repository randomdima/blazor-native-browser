using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Tests.Web.Scripting;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// Jsfiddle-Plan JF3: what a code editor reads and hears while a person types into it, on a laid-out page driven through
/// the engine's interaction: hit testing to elements and text offsets, text's rectangles, pointer capture, keys with their
/// input events, the clipboard's events and <c>execCommand</c>.
/// </summary>
[Collection(nameof(EditorInputTests))]
public class EditorInputTests
{
    private static Task<TestPage> LaidOutAsync(string body)
        => TestPage.LoadAsync($"<!doctype html><html><body style=\"margin:0;font:16px monospace\">{body}</body></html>", viewport: (800, 600));

    private static void Input(TestPage page, Action<BlazorNative.Interaction> input) => page.Thread.Invoke(() =>
    {
        input(page.Interaction);
        return 0;
    });

    private static (int X, int Y) Point(TestPage page, string script)
    {
        string[] xy = page.Text(script).Split(',');
        return ((int)double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture), (int)double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task ElementsAndCaretsAreFoundAtAPoint()
    {
        using TestPage page = await LaidOutAsync("""
            <div id="outer" style="width:300px;height:100px"><p id="p" style="margin:0">abcdef</p></div>
            <div id="over" style="position:absolute;left:400px;top:0;width:50px;height:50px"></div>
            <textarea id="t" style="position:absolute;left:0;top:200px;width:200px;height:60px;border:0;padding:0;font:16px monospace">xyz</textarea>
            """);
        Assert.Equal("P|P,DIV,BODY,HTML||0",
            page.Text("[document.elementFromPoint(2, 5).tagName, document.elementsFromPoint(2, 5).map(e => e.tagName).join(), document.elementFromPoint(-1, 5), document.elementsFromPoint(900, 5).length].join('|')"));

        // A change made since the last frame is seen at once.
        page.Evaluate("document.getElementById('over').appendChild(document.createElement('span')).style.cssText = 'display:block;width:50px;height:50px'");
        Assert.Equal("SPAN", page.Text("document.elementFromPoint(410, 10).tagName"));

        Assert.Equal("#text 0|#text 6|P 0", page.Text("""
            (() => {
                var r = document.getElementById('p').getBoundingClientRect(), y = r.y + r.height / 2;
                var a = document.caretPositionFromPoint(1, y), b = document.caretPositionFromPoint(250, y);
                var c = document.caretRangeFromPoint(1, y);
                return [a.offsetNode.nodeName + ' ' + a.offset, b.offsetNode.nodeName + ' ' + b.offset, c.startContainer.parentNode.tagName + ' ' + c.startOffset].join('|');
            })()
            """));
        // In a text control: its value's offset, the control the node; the range before the control, as Chromium gives it.
        Assert.Equal("TEXTAREA 3|BODY true", page.Text("""
            (() => {
                var p = document.caretPositionFromPoint(150, 210), r = document.caretRangeFromPoint(150, 210);
                return p.offsetNode.tagName + ' ' + p.offset + '|' + r.startContainer.tagName + ' ' + r.collapsed;
            })()
            """));
    }

    /// <summary>A pointer's move and the wheel are the person's input, though no activation (Memory-Plan ME26).</summary>
    [Fact]
    public async Task AMoveAndTheWheelAreInputButNoActivation()
    {
        using TestPage page = await LaidOutAsync("<p>text</p>");
        Assert.Equal(long.MinValue, page.Scripting.LastInput);
        Input(page, i => i.PointerMove(5, 5));
        long moved = page.Scripting.LastInput;
        Assert.NotEqual(long.MinValue, moved);
        Input(page, i => i.Wheel(0, 1, 5, 5));
        Assert.True(page.Scripting.LastInput > moved);
        Assert.Equal(long.MinValue, page.Scripting.LastActivation);
    }

    [Fact]
    public async Task ARangeOfTextHasTheRectanglesOfItsGlyphs()
    {
        using TestPage page = await LaidOutAsync("""<p id="p" style="margin:0;width:60px">aaaa bbbb</p>""");
        Assert.Equal("1|true|true|2|0|true", page.Text("""
            (() => {
                var t = document.getElementById('p').firstChild, r = document.createRange();
                r.setStart(t, 1); r.setEnd(t, 3);
                var one = r.getClientRects(), w = one[0].width, x = one[0].x;
                r.setStart(t, 2); r.setEnd(t, 7);
                var two = r.getClientRects();
                r.setStart(t, 4); r.setEnd(t, 4);
                var caret = r.getClientRects()[0];
                return [one.length, w > 10 && w < 30, Math.abs(x - w / 2) < 0.1, two.length, caret.width, Math.abs(caret.x - 2 * w) < 0.1].join('|');
            })()
            """));
    }

    [Fact]
    public async Task ACapturedPointerFollowsTheElementThatAskedForIt()
    {
        using TestPage page = await LaidOutAsync("""
            <div id="a" style="width:100px;height:100px"></div><div id="b" style="width:100px;height:100px"></div>
            """);
        page.Evaluate("""
            window.log = [];
            var a = document.getElementById('a');
            a.addEventListener('pointerdown', e => { a.setPointerCapture(e.pointerId); log.push('down ' + a.hasPointerCapture(1)); });
            for (const t of ['gotpointercapture', 'lostpointercapture', 'pointermove', 'pointerup'])
                document.addEventListener(t, e => log.push(t + ' ' + e.target.id + ' ' + e.buttons));
            try { a.setPointerCapture(7); } catch (e) { log.push(e.name); }
            """);
        Input(page, i =>
        {
            i.PointerMove(10, 10);
            i.PointerDown(0, 10, 10);
            i.PointerMove(10, 150);
            i.PointerUp(0, 10, 150);
        });
        Assert.Equal("NotFoundError|pointermove a 0|down true|gotpointercapture a 1|pointermove a 1|pointerup a 0|lostpointercapture a 0",
            page.Text("log.join('|')"));
    }

    [Fact]
    public async Task KeysCarryTheirNamesCodesAndTheEditsTheyMake()
    {
        using TestPage page = await LaidOutAsync("""<textarea id="t" style="width:200px;height:60px"></textarea>""");
        page.Evaluate("""
            window.log = [];
            var t = document.getElementById('t');
            for (const type of ['keydown', 'keypress', 'beforeinput', 'input', 'keyup'])
                t.addEventListener(type, e => log.push(type + ' ' + (e.key !== undefined ? e.key + ' ' + e.code + ' ' + e.keyCode + ' ' + e.which : e.inputType + ' ' + e.data)));
            t.addEventListener('beforeinput', e => { if (e.data === 'q') e.preventDefault(); });
            t.focus();
            """);
        Input(page, i =>
        {
            i.KeyDown(BlazorNative.UiKey.Other, BlazorNative.UiModifiers.Shift, 'A');
            i.KeyUp(BlazorNative.UiKey.Other, BlazorNative.UiModifiers.Shift, 'A');
            i.KeyDown(BlazorNative.UiKey.Other, BlazorNative.UiModifiers.None, ';');
            i.KeyDown(BlazorNative.UiKey.Other, BlazorNative.UiModifiers.None, 'q');
            i.KeyDown(BlazorNative.UiKey.Enter, BlazorNative.UiModifiers.None);
            i.KeyDown(BlazorNative.UiKey.Backspace, BlazorNative.UiModifiers.None);
        });
        Assert.Equal(string.Join("|",
            "keydown A KeyA 65 65", "keypress A KeyA 65 65", "beforeinput insertText A", "input insertText A", "keyup A KeyA 65 65",
            "keydown ; Semicolon 186 186", "keypress ; Semicolon 59 59", "beforeinput insertText ;", "input insertText ;",
            "keydown q KeyQ 81 81", "keypress q KeyQ 113 113", "beforeinput insertText q",
            "keydown Enter Enter 13 13", "keypress Enter Enter 13 13", "beforeinput insertLineBreak null", "input insertLineBreak null",
            "keydown Backspace Backspace 8 8", "beforeinput deleteContentBackward null", "input deleteContentBackward null"), page.Text("log.join('|')"));
        Assert.Equal("\"A;\"", page.Text("JSON.stringify(t.value)"));
    }

    /// <summary>
    /// Text typed as a window delivers it (Blazor Native's Wayland platform through xkbcommon): Shift pressed alone, with no
    /// character and before its modifier applies; the shifted key with its character on its press and its release; Shift
    /// released with the modifier still on; a held key's repeats as presses without releases.
    /// </summary>
    private static void TypeAsAWindowDoes(BlazorNative.Interaction i)
    {
        const BlazorNative.UiKey Other = BlazorNative.UiKey.Other;
        i.KeyDown(Other, BlazorNative.UiModifiers.None, 0);
        i.KeyDown(Other, BlazorNative.UiModifiers.Shift, 'H');
        i.KeyUp(Other, BlazorNative.UiModifiers.Shift, 'H');
        i.KeyUp(Other, BlazorNative.UiModifiers.Shift, 0);
        i.KeyDown(Other, BlazorNative.UiModifiers.None, 'i');
        i.KeyDown(Other, BlazorNative.UiModifiers.None, 'i');
        i.KeyUp(Other, BlazorNative.UiModifiers.None, 'i');
    }

    /// <summary>
    /// A person's typing at a window at ratio 2 (Jsfiddle-Plan §9, JF5's follow-up): a text field, a text area, and an
    /// editor's hidden 0 × 0 text area whose page draws the text itself in a content layer 2²⁴ px wide, as code editors
    /// make it, take the keys, and the editor's line is drawn. At ratio 2 the layer was 2³¹ layout units, wrapped to a
    /// negative size that clipped the line away (Blazor Native's LayoutUnits.MaxLength).
    /// </summary>
    [Fact]
    public async Task TypingAtAWindowAtRatioTwoReachesFieldsAndAnEditorAndIsDrawn()
    {
        using TestPage page = await TestPage.LoadAsync("""
            <!doctype html><html><body style="margin:0;font:16px monospace">
            <input id="t" style="height:34px;line-height:normal;padding:0;border:0;width:200px">
            <textarea id="a" style="display:block;width:200px;height:40px"></textarea>
            <div style="position:relative;width:300px;height:60px;overflow:hidden">
              <div style="position:absolute;overflow:hidden;left:0;top:0;width:16777216px;height:16777216px">
                <textarea id="h" style="position:absolute;left:0;top:0;width:0;height:0;padding:0;border:0"></textarea>
                <div id="line" style="position:absolute;left:4px;top:4px;white-space:pre"></div>
              </div>
            </div>
            </body></html>
            """, viewport: (800, 600), ratio: 2);
        page.Evaluate("""
            window.keys = [];
            var h = document.getElementById('h'), line = document.getElementById('line');
            h.addEventListener('keydown', e => keys.push(e.key));
            h.addEventListener('input', () => line.textContent = h.value);
            document.getElementById('t').focus();
            """);
        Input(page, TypeAsAWindowDoes);
        page.Evaluate("document.getElementById('a').focus()");
        Input(page, TypeAsAWindowDoes);
        page.Evaluate("h.focus()");
        Input(page, TypeAsAWindowDoes);
        Assert.Equal("Hii|Hii|Hii|Unidentified,H,i,i", page.Text("[document.getElementById('t').value, document.getElementById('a').value, h.value, keys].join('|')"));
        page.Thread.Invoke(() =>
        {
            page.Thread.Update();
            return 0;
        });
        Assert.Equal("2|true|LINE", page.Text("""
            (() => {
                var r = document.createRange(), rects;
                r.selectNodeContents(line);
                rects = r.getClientRects();
                var box = line.getBoundingClientRect();
                return [devicePixelRatio, rects.length > 0 && rects[0].width > 10, document.elementFromPoint(box.x + 2, box.y + box.height / 2).id.toUpperCase()].join('|');
            })()
            """));
    }

    [Fact]
    public async Task CopyAndPasteGoThroughTheClipboardEvents()
    {
        BlazorNative.Interaction.Clipboard = null;                                   // a fresh clipboard in the process
        using TestPage page = await LaidOutAsync("""<textarea id="t" style="width:200px;height:60px">hello world</textarea>""");
        page.Evaluate("""
            window.log = [];
            var t = document.getElementById('t');
            t.addEventListener('copy', e => { e.clipboardData.setData('text/plain', 'from the page'); e.preventDefault(); log.push('copy ' + e.clipboardData.types.join()); });
            t.addEventListener('paste', e => log.push('paste ' + e.clipboardData.getData('text') + ' ' + e.clipboardData.items.length + ' ' + e.clipboardData.items[0].kind));
            t.addEventListener('input', e => log.push('input ' + e.inputType + ' ' + e.data));
            t.focus();
            t.setSelectionRange(0, 5);
            """);
        Input(page, i => i.KeyDown(BlazorNative.UiKey.Other, BlazorNative.UiModifiers.Control, 'c'));
        Assert.Equal("from the page", await BlazorNative.Interaction.Clipboard.ReadTextAsync());
        Input(page, i => i.KeyDown(BlazorNative.UiKey.Other, BlazorNative.UiModifiers.Control, 'v'));
        Assert.Equal("copy text/plain|paste from the page 1 string|input insertFromPaste from the page", page.Text("log.join('|')"));
        Assert.Equal("from the page world", page.Text("t.value"));

        // Not canceled: the engine copies the selection itself, and a canceled paste inserts nothing.
        page.Evaluate("log = []; t.oncopy = null; t.setSelectionRange(0, 4); t.addEventListener('paste', e => e.preventDefault()); t.addEventListener('copy', e => e.stopImmediatePropagation(), true);");
        Input(page, i =>
        {
            i.KeyDown(BlazorNative.UiKey.Other, BlazorNative.UiModifiers.Control, 'c');
            i.KeyDown(BlazorNative.UiKey.Other, BlazorNative.UiModifiers.Control, 'v');
        });
        Assert.Equal("from", await BlazorNative.Interaction.Clipboard.ReadTextAsync());
        Assert.Equal("from the page world", page.Text("t.value"));
    }

    [Fact]
    public async Task ExecCommandEditsTheFocusedControlAndAnEditingHost()
    {
        BlazorNative.Interaction.Clipboard = null;
        using TestPage page = await LaidOutAsync("""
            <textarea id="t" style="width:200px;height:60px">abc</textarea><div id="e" contenteditable="true">one two</div>
            """);
        Assert.Equal("false", page.Text("document.queryCommandEnabled('copy')"));          // no activation yet: Chromium refuses a page's copy
        Input(page, i => i.KeyDown(BlazorNative.UiKey.ArrowDown, BlazorNative.UiModifiers.None));
        Assert.Equal("true,true,true,true,false|true,false|false", page.Text("""
            [['copy', 'cut', 'paste', 'insertText', 'bold'].map(c => document.queryCommandSupported(c)).join(),
             [document.queryCommandEnabled('copy'), document.queryCommandEnabled('paste')].join(), document.execCommand('bold')].join('|')
            """));
        Assert.Equal("true|beforeinput insertText XY,input insertText XY,beforeinput deleteContentBackward null|abXY|true", page.Text("""
            (() => {
                var t = document.getElementById('t'), log = [];
                t.addEventListener('beforeinput', e => log.push('beforeinput ' + e.inputType + ' ' + e.data));
                t.addEventListener('input', e => log.push('input ' + e.inputType + ' ' + e.data));
                t.focus();
                t.setSelectionRange(2, 2);
                var done = document.execCommand('insertText', false, 'XY');
                document.execCommand('delete');
                t.setSelectionRange(4, 4);
                document.execCommand('insertText', false, 'Y');
                t.setSelectionRange(3, 4);
                document.execCommand('forwardDelete');
                t.setSelectionRange(0, 2);
                document.execCommand('copy');
                return [done, log.slice(0, 3).join(), t.value, document.execCommand('paste') === false].join('|');
            })()
            """));
        Assert.Equal("ab", await BlazorNative.Interaction.Clipboard.ReadTextAsync());
        Assert.Equal("one 2two|insertText", page.Text("""
            (() => {
                var e = document.getElementById('e'), text = e.firstChild, last;
                document.activeElement.blur();
                e.addEventListener('input', ev => last = ev.inputType);
                getSelection().collapse(text, 4);
                document.execCommand('insertText', false, '2');
                return e.textContent + '|' + last;
            })()
            """));
    }

    [Fact]
    public async Task TheEventInterfacesForEditingConstruct()
    {
        using TestPage page = await LaidOutAsync("<p>x</p>");
        Assert.Equal("compositionupdate ab|paste true|a,b|2|url-text|true", page.Text("""
            (() => {
                var c = new CompositionEvent('compositionupdate', { data: 'ab' });
                var d = new DataTransfer();
                d.setData('a', '1'); d.items.add('2', 'B');
                d.setData('URL', '#c\nurl-text');
                var p = new ClipboardEvent('paste', { clipboardData: d });
                var i = new InputEvent('beforeinput', { inputType: 'insertFromPaste', dataTransfer: d });
                return [c.type + ' ' + c.data, p.type + ' ' + (p.clipboardData === d), d.types.slice(0, 2).join(), d.items.length - 1, d.getData('url'), i.dataTransfer === d].join('|');
            })()
            """));
    }

    /// <summary>An element focused by script before the page was shown loses the focus, with its blur, when the person focuses another.</summary>
    [Fact]
    public async Task FocusGivenBeforeThePageWasShownIsTakenAwayWithItsBlur()
    {
        using TestPage page = await LaidOutAsync("""
            <input id="a"><input id="b"><script>
            window.log = [];
            for (const t of ['focus', 'blur']) document.addEventListener(t, e => log.push(t + ' ' + e.target.id), true);
            document.getElementById('a').focus();
            </script>
            """);
        Assert.Equal("a", page.Text("document.activeElement.id"));
        page.Evaluate("document.getElementById('b').focus()");
        Assert.Equal("focus a|blur a|focus b|b", page.Text("log.join('|') + '|' + document.activeElement.id"));
    }
}
