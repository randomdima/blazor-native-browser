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
}
