namespace BlazorNative.Browser.Tests.Web.Scripting;

/// <summary>Browser-Plan BR1: a page's module scripts on JS4's modules, with import maps, as MDN's and GitHub's pages use them.</summary>
public sealed class ModuleScriptTests
{
    [Fact]
    public async Task ModulesRunDeferredInOrderThroughTheImportMap()
    {
        var files = new Dictionary<string, (string, int)>
        {
            ["lib/greet.js"] = ("export const greet = name => 'hello ' + name;", 30),
            ["main.js"] = ("import { greet } from 'app/greet.js'; log.push('main ' + greet(document.readyState));", 0),
            ["late.js"] = ("log.push('late');", 0),
        };
        using TestPage page = await TestPage.LoadAsync("""
            <!DOCTYPE html>
            <script>window.log = []; document.addEventListener('DOMContentLoaded', () => log.push('loaded'));</script>
            <script type="importmap">{ "imports": { "app/": "/lib/" } }</script>
            <script type="module" src="main.js"></script>
            <script type="module">import { greet } from 'app/greet.js'; log.push('inline ' + greet('x') + ' ' + import.meta.url.includes('page.html'));</script>
            <script nomodule>log.push('nomodule ran');</script>
            <script>log.push('classic');</script>
            <script type="module">import 'bare-unknown';</script>
            """, files);
        await page.WaitForAsync("log.includes('loaded')");
        Assert.Equal("classic,main hello interactive,inline hello x true,loaded", page.Text("log.join()"));
        Assert.Contains(page.Console, line => line.Contains("bare-unknown", StringComparison.Ordinal));
    }

    /// <summary>A document unloaded while its parse waits for a deferred module ends its parse, where its disposed loop's work signal made the wait spin (found by W35's web-platform-tests).</summary>
    [Fact]
    public async Task AParseWaitingForAModuleEndsWhenItsDocumentIsUnloaded()
    {
        var never = new TaskCompletionSource<string>();
        var parser = new BlazorNative.Html.HtmlDocumentParser("test");
        var scripting = new BlazorNative.Browser.Web.Scripting.PageScripting(new Uri("http://test.invalid/page.html"), parser, new BlazorNative.Browser.Web.Scripting.ScriptEnvironment
        {
            FetchScript = (_, _) => never.Task,
        });
        parser.Append("<!DOCTYPE html><script type=module src=slow.js></script>".AsSpan());
        parser.Close();
        await scripting.ParseAsync(CancellationToken.None);
        Task finishing = scripting.FinishParsingAsync(CancellationToken.None);
        await Task.Delay(50);
        scripting.Dispose();
        await Assert.ThrowsAsync<OperationCanceledException>(() => finishing.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
