using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>HTMLElement (HTML §3.2.8) and its mixins' members that are not reflection.</summary>
public static class HTMLElementImpl
{
    public static Union_Boolean_or_UnrestrictedDouble_or_DOMString_Nullable get_hidden(DomRealm dom, Element self)
    {
        string value = self.GetAttribute("hidden");
        if (value != null && string.Equals(value, "until-found", StringComparison.OrdinalIgnoreCase))
            return new Union_Boolean_or_UnrestrictedDouble_or_DOMString_Nullable { Which = 2, V2 = "until-found" };
        return new Union_Boolean_or_UnrestrictedDouble_or_DOMString_Nullable { Which = 0, V0 = value != null };
    }

    public static void set_hidden(DomRealm dom, Element self, Union_Boolean_or_UnrestrictedDouble_or_DOMString_Nullable value)
    {
        bool on = value.Which switch
        {
            0 => value.V0,
            1 => value.V1 != 0 && !double.IsNaN(value.V1),
            2 => value.V2.Length > 0,
            _ => false,
        };
        if (value.Which == 2 && string.Equals(value.V2, "until-found", StringComparison.OrdinalIgnoreCase))
            Mutations.SetAttribute(self, "hidden", "until-found");
        else if (on)
            Mutations.SetAttribute(self, "hidden", "");
        else
            Mutations.RemoveAttribute(self, "hidden");
    }

    /// <summary>
    /// click() (HTML §6.4.1): a synthetic click (not trusted) from the element, whose dispatch carries out the activation
    /// behaviour (<see cref="EventTargetImpl.Dispatch"/>): a checkbox toggled, a link followed, a form submitted.
    /// </summary>
    public static void click(DomRealm dom, Element self)
    {
        if (Forms.IsDisabled(self) || dom.ClickInProgress.Contains(self))
            return;
        dom.ClickInProgress.Add(self);
        try
        {
            PointerEventNative e = EventImpl.Make(dom, new PointerEventNative(), InterfaceIds.PointerEvent, "click", bubbles: true, cancelable: true, trusted: false);
            e.Composed = true;
            e.View = dom.Global;
            e.Detail = 1;
            e.PointerId = -1;
            EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, self), e);
        }
        finally
        {
            dom.ClickInProgress.Remove(self);
        }
    }

    /// <summary>innerText (§3.2.8.1) approximated by the text content: its rules need the rendering (Tech-Debt W13).</summary>
    public static string get_innerText(DomRealm dom, Element self) => Tree.DescendantText(self);

    public static void set_innerText(DomRealm dom, Element self, string value)
    {
        DocumentFragment fragment = self.Document.CreateDocumentFragment();
        string[] lines = value.Replace("\r\n", "\n").Split('\n', '\r');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                fragment.InsertBefore(self.Document.CreateElement(KnownAtoms.Br), null);
            if (lines[i].Length > 0)
                fragment.InsertBefore(self.Document.CreateText(lines[i]), null);
        }
        Tree.ReplaceAll(fragment, self);
    }

    public static Element get_offsetParent(DomRealm dom, Element self) => Geometry.OffsetParent(dom, self);
    public static int get_offsetTop(DomRealm dom, Element self) => Geometry.Offset(dom, self).Top;
    public static int get_offsetLeft(DomRealm dom, Element self) => Geometry.Offset(dom, self).Left;
    public static int get_offsetWidth(DomRealm dom, Element self) => Geometry.Offset(dom, self).Width;
    public static int get_offsetHeight(DomRealm dom, Element self) => Geometry.Offset(dom, self).Height;

    /// <summary>An img and a link with an href drag by default; any other element when its draggable attribute is "true" (§6.11.7).</summary>
    public static bool get_draggable(DomRealm dom, Element self) => self.GetAttribute("draggable") is { } v
        ? Ascii.Lower(v) == "true"
        : self.Tag == KnownAtoms.Img || self.Tag == KnownAtoms.A && self.GetAttribute(KnownAtoms.Href) != null;

    public static void set_draggable(DomRealm dom, Element self, bool value) => Mutations.SetAttribute(self, "draggable", value ? "true" : "false");
}

/// <summary>HTMLOrSVGOrMathMLElement (§3.2.8): <c>dataset</c>, <c>tabIndex</c>, <c>focus</c>, <c>blur</c>.</summary>
public static class HTMLOrSVGOrMathMLElementImpl
{
    public static DOMStringMapNative get_dataset(DomRealm dom, Element self) => Host.Make(dom, new DOMStringMapNative(self), InterfaceIds.DOMStringMap);

    public static int get_tabIndex(DomRealm dom, Element self)
        => Parsing.Integer(self.GetAttribute(KnownAtoms.Tabindex)) ?? (self.IsLink || self.CanBeDisabled || self.Tag is KnownAtoms.Iframe ? 0 : -1);

    public static void set_tabIndex(DomRealm dom, Element self, int value) => Mutations.SetAttribute(self, KnownAtoms.Tabindex, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>focus() (§6.6.6): through the page's interaction when it is shown; else the focus is kept for script and its events fired here.</summary>
    /// <summary>
    /// focus() (§6.6.6): through the page's interaction once it is shown, which refuses an element that is not focusable or
    /// not rendered; before, the bindings keep the focus themselves, with its events.
    /// </summary>
    public static void focus(DomRealm dom, Element self, Dict_FocusOptions options)
    {
        if (dom.Host != null && dom.Host.Focus(self) || dom.Host?.View != null)
            return;
        if (!self.IsConnected || dom.ScriptFocus == self || self.IsDisabled)
            return;
        Element old = dom.ScriptFocus;
        if (old != null)
        {
            dom.ScriptFocus = null;
            UiEvents.FireFocus(dom, old, "blur", self);
            UiEvents.FireFocus(dom, old, "focusout", self);
        }
        dom.ScriptFocus = self;
        UiEvents.FireFocus(dom, self, "focus", old);
        UiEvents.FireFocus(dom, self, "focusin", old);
    }

    public static void blur(DomRealm dom, Element self)
    {
        if (dom.Host?.View != null && dom.ScriptFocus != self)
        {
            dom.Host.Blur(self);
            return;
        }
        if (dom.ScriptFocus != self)
            return;
        dom.ScriptFocus = null;
        UiEvents.FireFocus(dom, self, "blur", null);
        UiEvents.FireFocus(dom, self, "focusout", null);
    }
}

/// <summary>ElementContentEditable (HTML §6.8.1): the attribute's states as script reads them; the engine does not edit such elements yet (Tech-Debt W30).</summary>
public static class ElementContentEditableImpl
{
    private static string EditableState(Element e) => e.GetAttribute("contenteditable") is not { } v ? null : Ascii.Lower(v) switch
    {
        "" or "true" => "true",
        "false" => "false",
        "plaintext-only" => "plaintext-only",
        _ => null,
    };

    public static string get_contentEditable(DomRealm dom, Element self) => EditableState(self) ?? "inherit";

    public static void set_contentEditable(DomRealm dom, Element self, string value)
    {
        switch (Ascii.Lower(value))
        {
            case "inherit":
                Mutations.RemoveAttribute(self, "contenteditable");
                break;
            case "true" or "false" or "plaintext-only":
                Mutations.SetAttribute(self, "contenteditable", Ascii.Lower(value));
                break;
            default:
                throw DomError.Syntax(dom, $"'{value}' is not 'true', 'false', 'plaintext-only' or 'inherit'.");
        }
    }

    /// <summary>Whether the nearest element with a contenteditable state says true or plaintext-only.</summary>
    public static bool get_isContentEditable(DomRealm dom, Element self)
    {
        for (Element e = self; e != null; e = e.Parent as Element)
        {
            if (EditableState(e) is { } state)
                return state != "false";
        }
        return false;
    }

}
