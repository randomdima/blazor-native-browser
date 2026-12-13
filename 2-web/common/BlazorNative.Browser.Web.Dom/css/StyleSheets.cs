using BlazorNative.Browser.JavaScript;
using BlazorNative.Css;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// A constructed <c>CSSStyleSheet</c> (CSSOM §6.1.2; Browser-Plan WP6), what <c>adoptedStyleSheets</c> takes: its rules as
/// text, parsed by Blazor Native into a sheet for each atom table that adopts it. No <c>cssRules</c> yet (Tech-Debt W26).
/// </summary>
public sealed class CssStyleSheetNative : DomNative
{
    public readonly List<string> Rules = new List<string>();
    public string BaseUrl;
    public bool Disabled;
    private CssStyleSheet _parsed;
    private AtomTable _atoms;

    /// <summary>The sheet as the engine reads it, for <paramref name="atoms"/>; null while disabled.</summary>
    public CssStyleSheet Sheet(AtomTable atoms)
    {
        if (Disabled)
            return null;
        if (_parsed == null || _atoms != atoms)
            (_parsed, _atoms) = (CssStyleSheet.Parse(string.Join('\n', Rules), "constructed sheet", CssOrigin.Author, atoms, new Diagnostics(), BaseUrl), atoms);
        return _parsed;
    }

    /// <summary>The rules changed: parsed again when next read, and every shadow root adopting it restyled.</summary>
    public void Changed()
    {
        _parsed = null;
        foreach (ShadowRoot root in Adopters)
            Shadows.Refresh(root);
    }

    /// <summary>The shadow roots that adopted it, held weakly.</summary>
    internal readonly List<WeakReference<ShadowRoot>> AdoptedBy = new List<WeakReference<ShadowRoot>>();

    private IEnumerable<ShadowRoot> Adopters
    {
        get
        {
            AdoptedBy.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (WeakReference<ShadowRoot> weak in AdoptedBy.ToArray())
            {
                if (weak.TryGetTarget(out ShadowRoot root) && Array.IndexOf(Shadows.StateOf(root).Adopted, this) >= 0)
                    yield return root;
            }
        }
    }
}

public static class CSSStyleSheetImpl
{
    public static CssStyleSheetNative Construct(DomRealm dom, Dict_CSSStyleSheetInit options)
        => new CssStyleSheetNative { BaseUrl = options.BaseURL ?? dom.Host?.Url?.AbsoluteUri, Disabled = options.Disabled };

    /// <summary>replaceSync (CSSOM §6.1.2.1): the rules replaced by the text's, <c>@import</c>s dropped as the standard asks.</summary>
    public static void replaceSync(DomRealm dom, CssStyleSheetNative self, string text)
    {
        self.Rules.Clear();
        self.Rules.Add(text);
        self.Changed();
    }

    public static JsValue replace(DomRealm dom, CssStyleSheetNative self, string text)
    {
        replaceSync(dom, self, text);
        PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
        capability.Resolve(new JsValue(self.Wrapper));
        return new JsValue(capability.Promise);
    }

    /// <summary>insertRule (CSSOM §6.1.2.1) over the rules kept as texts: the text at <paramref name="index"/>, its index returned.</summary>
    public static uint insertRule(DomRealm dom, CssStyleSheetNative self, string rule, uint index)
    {
        if (index > self.Rules.Count)
            throw DomError.IndexSize(dom, $"Failed to execute 'insertRule' on 'CSSStyleSheet': The index provided ({index}) is larger than the maximum index ({self.Rules.Count}).");
        self.Rules.Insert((int)index, rule);
        self.Changed();
        return index;
    }

    public static void deleteRule(DomRealm dom, CssStyleSheetNative self, uint index)
    {
        if (index >= self.Rules.Count)
            throw DomError.IndexSize(dom, $"Failed to execute 'deleteRule' on 'CSSStyleSheet': The index provided ({index}) is larger than the maximum index ({self.Rules.Count - 1}).");
        self.Rules.RemoveAt((int)index);
        self.Changed();
    }
}

/// <summary>
/// <c>document.fonts</c> (CSS Font Loading 3 §3) at its minimum: the fonts are Blazor Native's, loaded with the page's
/// sheets, so the set is always loaded; <c>ready</c> is settled, <c>load</c> resolves, <c>check</c> is true. Enough that
/// a font loader waiting on it does not time out (Tech-Debt W26: the set's entries and FontFace).
/// </summary>
public sealed class FontFaceSetNative : DomNative
{
    public JsObject Ready;
}

public static class FontFaceSetImpl
{
    internal static FontFaceSetNative Of(DomRealm dom) => dom.Fonts ??= Host.Make(dom, new FontFaceSetNative(), InterfaceIds.FontFaceSet);

    public static JsValue get_ready(DomRealm dom, FontFaceSetNative self)
    {
        if (self.Ready == null)
        {
            PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
            capability.Resolve(new JsValue(self.Wrapper));
            self.Ready = capability.Promise;
        }
        return new JsValue(self.Ready);
    }

    public static string get_status(DomRealm dom, FontFaceSetNative self) => "loaded";

    public static JsValue load(DomRealm dom, FontFaceSetNative self, string font, string text)
    {
        PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
        capability.Resolve(new JsValue(dom.Realm.NewArray()));
        return new JsValue(capability.Promise);
    }

    public static bool check(DomRealm dom, FontFaceSetNative self, string font, string text) => true;
}

public static class FontFaceSourceImpl
{
    public static FontFaceSetNative get_fonts(DomRealm dom, Document self) => FontFaceSetImpl.Of(dom);
}
