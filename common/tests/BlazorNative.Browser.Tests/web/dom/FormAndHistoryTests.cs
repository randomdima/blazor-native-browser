using System.Text;
using BlazorNative.Browser.Tests.Web.Scripting;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// Browser-Plan WP3 as a page's script sees it: <c>location</c>, <c>history</c> and the session history of the page's
/// own entries, fragment navigations, links, and forms (their elements, validation, submission and reset).
/// </summary>
public sealed class FormAndHistoryTests
{
    private static async Task<TestPage> LoadedAsync(string markup)
    {
        TestPage page = await TestPage.LoadAsync(markup);
        await page.WaitForAsync("document.readyState === 'complete'");
        return page;
    }

    [Fact]
    public async Task LocationReadsTheUrlAndAFragmentNavigatesWithinTheDocument()
    {
        using TestPage page = await LoadedAsync("<!DOCTYPE html><body><p id=x>x</p></body>");
        Assert.Equal("http://test.invalid/page.html|http:|test.invalid||/page.html|||http://test.invalid|true", page.Text("""
            [location.href, location.protocol, location.host, location.port, location.pathname, location.search, location.hash, location.origin,
             document.location === location].join('|')
            """));
        page.Evaluate("""
            var log = [];
            addEventListener('hashchange', e => log.push('hash ' + e.oldURL.split('/').pop() + '>' + e.newURL.split('/').pop()));
            addEventListener('popstate', e => log.push('pop ' + JSON.stringify(e.state)));
            location.hash = 'x';
            log.push(location.hash + ' ' + history.length + ' ' + document.URL.split('/').pop());
            """);
        await page.WaitForAsync("log.length === 2");
        page.Evaluate("history.back()");
        await page.WaitForAsync("log.length === 4");
        Assert.Equal("#x 2 page.html#x|hash page.html>page.html#x|pop null|hash page.html#x>page.html", page.Text("log.join('|')"));
        Assert.Equal("", page.Text("location.hash"));
    }

    [Fact]
    public async Task PushStateKeepsStateAndTraversalRestoresIt()
    {
        using TestPage page = await LoadedAsync("<!DOCTYPE html><body></body>");
        Assert.Equal("3|/b|{\"n\":2,\"d\":true}|false", page.Text("""
            var log = [];
            addEventListener('popstate', e => log.push(location.pathname + ' ' + JSON.stringify(e.state)));
            history.pushState({ n: 1, list: [1, 2] }, '', 'a');
            var shared = { n: 2, d: true };
            history.pushState(shared, '', '/b');
            [history.length, location.pathname, JSON.stringify(history.state), history.state === shared].join('|')
            """));
        page.Evaluate("history.go(-1)");
        await page.WaitForAsync("log.length === 1");
        page.Evaluate("history.forward()");
        await page.WaitForAsync("log.length === 2");
        Assert.Equal("/a {\"n\":1,\"list\":[1,2]}|/b {\"n\":2,\"d\":true}", page.Text("log.join('|')"));
        Assert.Equal("SecurityError|DataCloneError|/c|3", page.Text("""
            var r = [];
            try { history.pushState(null, '', 'https://elsewhere.invalid/'); } catch (e) { r.push(e.name); }
            try { history.replaceState(function () {}, ''); } catch (e) { r.push(e.name); }
            history.replaceState('s', '', '/c');
            r.push(location.pathname, history.length);
            r.join('|')
            """));
    }

    [Fact]
    public async Task NavigationsToOtherDocumentsGoToTheNavigable()
    {
        using TestPage page = await LoadedAsync("<!DOCTYPE html><body><a id=l href='/next?q=1'>next</a><a id=f href='#top'>top</a></body>");
        page.Evaluate("location.href = 'other.html'; location.replace('/r'); document.getElementById('l').click(); location.reload()");
        Assert.Equal(["GET http://test.invalid/other.html False", "GET http://test.invalid/r True", "GET http://test.invalid/next?q=1 False"],
            page.Navigable.Navigations.Select(n => $"{n.Method} {n.Url} {n.Replace}"));
        Assert.Equal(1, page.Navigable.Reloads);
        page.Evaluate("document.getElementById('f').click()");
        Assert.Equal("#top 2", page.Text("location.hash + ' ' + history.length"));
        Assert.Equal(3, page.Navigable.Navigations.Count);
    }

    private const string Form = """
        <!DOCTYPE html><body>
        <form id=f action="/submit" method=post>
          <input name=user value="Jane Doe" required>
          <input name=mail type=email value="jane@example.invalid">
          <input type=radio name=size value=s><input type=radio name=size value=m checked>
          <input type=checkbox name=terms checked>
          <textarea name=note>line one
        line two</textarea>
          <select name=pick><option>a<option selected value=b>B</select>
          <fieldset disabled><input name=off value=no></fieldset>
          <input name=nameless_disabled disabled value=x>
          <button id=go name=go value=1>Go</button>
          <button id=other name=other value=2>Other</button>
        </form>
        <input form=f name=outside value=yes>
        </body>
        """;

    [Fact]
    public async Task AFormListsItsControlsAndNamesThem()
    {
        using TestPage page = await LoadedAsync(Form);
        Assert.Equal("13|true|true|m|true|RadioNodeList|outside|true|post|http://test.invalid/submit|application/x-www-form-urlencoded", page.Text("""
            var f = document.forms[0];
            [f.elements.length, f.user === f.elements.user, f[0] === f.user, f.size.value, f.elements.size instanceof RadioNodeList,
             f.elements.namedItem('size').constructor.name, f.elements[f.elements.length - 1].name, document.querySelector('[name=outside]').form === f,
             f.method, f.action, f.enctype].join('|')
            """));
        Assert.Equal("true|false|true", page.Text("""
            var off = document.querySelector('[name=off]');
            [off.matches('fieldset input'), off.willValidate, document.querySelector('[name=user]').willValidate].join('|')
            """));
    }

    [Fact]
    public async Task ConstraintsAreValidated()
    {
        using TestPage page = await LoadedAsync(Form);
        Assert.Equal("true|valueMissing|typeMismatch|patternMismatch|rangeUnderflow stepMismatch|customError mine|false 2", page.Text("""
            var f = document.forms[0], user = f.user, mail = f.mail, r = [], invalid = 0;
            f.addEventListener('invalid', () => invalid++, true);
            r.push(f.checkValidity());
            user.value = '';
            r.push(user.validity.valueMissing ? 'valueMissing' : 'no');
            mail.value = 'not an address';
            r.push(mail.validity.typeMismatch ? 'typeMismatch' : 'no');
            var code = document.createElement('input'); code.pattern = '[0-9]{3}'; code.value = '12a';
            r.push(code.validity.patternMismatch ? 'patternMismatch' : 'no');
            var n = document.createElement('input'); n.type = 'number'; n.min = '2'; n.step = '2'; n.value = '1';
            r.push((n.validity.rangeUnderflow ? 'rangeUnderflow ' : '') + (n.validity.stepMismatch ? 'stepMismatch' : ''));
            n.setCustomValidity('mine');
            r.push((n.validity.customError ? 'customError ' : '') + n.validationMessage);
            r.push(f.checkValidity() + ' ' + invalid);
            r.join('|')
            """));
    }

    /// <summary>A pattern is the realm's RegExp in <c>v</c> mode (HTML §4.10.5.3.6): set operations work, and a pattern invalid there constrains nothing.</summary>
    [Fact]
    public async Task APatternIsCompiledInVMode()
    {
        using TestPage page = await LoadedAsync("<!DOCTYPE html><body><input id=a pattern='[\\p{L}--[a-z]]+'><input id=b pattern='[a-z-]+'></body>");
        Assert.Equal("false|true|false", page.Text("""
            var a = document.getElementById('a'), b = document.getElementById('b'), r = [];
            a.value = 'ÄB'; r.push(a.validity.patternMismatch);
            a.value = 'ab'; r.push(a.validity.patternMismatch);
            b.value = '!!'; r.push(b.validity.patternMismatch);
            r.join('|')
            """));
    }

    [Fact]
    public async Task ASubmitButtonPostsTheEntryListUrlEncoded()
    {
        using TestPage page = await LoadedAsync(Form);
        page.Evaluate("""
            var submits = [];
            document.forms[0].addEventListener('submit', e => submits.push(e.submitter.id));
            document.getElementById('go').click();
            """);
        await WaitForNavigationAsync(page);
        var post = page.Navigable.Navigations.Single();
        Assert.Equal("POST http://test.invalid/submit application/x-www-form-urlencoded", $"{post.Method} {post.Url} {post.Body.Value.MediaType}");
        Assert.Equal("user=Jane+Doe&mail=jane%40example.invalid&size=m&terms=on&note=line+one%0D%0Aline+two&pick=b&go=1&outside=yes",
            Encoding.UTF8.GetString(post.Body.Value.Content));
        Assert.Equal("go", page.Text("submits.join()"));
    }

    [Fact]
    public async Task GetMultipartAndCanceledSubmissions()
    {
        using TestPage page = await LoadedAsync(Form);
        page.Evaluate("""
            var f = document.forms[0];
            f.addEventListener('submit', e => { if (e.submitter && e.submitter.id === 'other') e.preventDefault(); });
            document.getElementById('other').click();
            f.method = 'get';
            f.requestSubmit();
            """);
        await WaitForNavigationAsync(page);
        Assert.Equal("GET http://test.invalid/submit?user=Jane+Doe&mail=jane%40example.invalid&size=m&terms=on&note=line+one%0D%0Aline+two&pick=b&outside=yes",
            page.Navigable.Navigations.Select(n => $"{n.Method} {n.Url}").Single());
        page.Evaluate("f.method = 'post'; f.enctype = 'multipart/form-data'; f.submit()");
        await WaitForNavigationAsync(page, 2);
        var multipart = page.Navigable.Navigations[1];
        string body = Encoding.UTF8.GetString(multipart.Body.Value.Content);
        string boundary = multipart.Body.Value.MediaType.Split("boundary=")[1];
        Assert.StartsWith("multipart/form-data; boundary=", multipart.Body.Value.MediaType);
        Assert.Contains($"--{boundary}\r\nContent-Disposition: form-data; name=\"note\"\r\n\r\nline one\r\nline two\r\n", body);
        Assert.EndsWith($"--{boundary}--\r\n", body);
    }

    [Fact]
    public async Task ResetRestoresDefaultsAndAttributesFollowUntilDirty()
    {
        using TestPage page = await LoadedAsync(Form);
        Assert.Equal("changed|Jane Doe|true|b|new default|typed|typed", page.Text("""
            var f = document.forms[0], r = [];
            f.user.value = 'changed'; f.terms.checked = false; f.pick.value = 'a';
            r.push(f.user.value);
            f.reset();
            r.push(f.user.value, f.terms.checked, f.pick.value);
            f.user.setAttribute('value', 'new default');
            r.push(f.user.value);
            f.user.value = 'typed';
            f.user.defaultValue = 'ignored';
            r.push(f.user.value, f.user.value);
            r.join('|')
            """));
    }

    [Fact]
    public async Task StructuredCloneKeepsIdentityAndCycles()
    {
        using TestPage page = await LoadedAsync("<!DOCTYPE html><body></body>");
        Assert.Equal("true|true|2020|RangeError boom|3", page.Text("""
            var o = { a: [1, 2, 3], d: new Date(Date.UTC(2020, 0, 1)), e: new RangeError('boom') };
            o.self = o; o.b = o.a;
            var c = structuredClone(o);
            [c.self === c, c.b === c.a && c.a !== o.a, c.d.getUTCFullYear(), c.e.name + ' ' + c.e.message, c.a.length].join('|')
            """));
    }

    private static async Task WaitForNavigationAsync(TestPage page, int count = 1)
    {
        for (int i = 0; i < 500 && page.Navigable.Navigations.Count < count; i++)
            await Task.Delay(10);
        Assert.Equal(count, page.Navigable.Navigations.Count);
    }
}
