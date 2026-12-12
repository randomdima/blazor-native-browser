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
            self.SetAttribute("hidden", "until-found");
        else if (on)
            self.SetAttribute("hidden", "");
        else
            self.RemoveAttribute("hidden");
    }

    /// <summary>
    /// click() (HTML §6.4.1): a synthetic click (not trusted) from the element, with a checkbox's or radio button's
    /// change before the listeners and back if one cancels it, then its <c>input</c> and <c>change</c>; a label clicks its
    /// control. Following a link from script is WP3's (navigation).
    /// </summary>
    public static void click(DomRealm dom, Element self)
    {
        if (self.IsDisabled || dom.ClickInProgress.Contains(self))
            return;
        dom.ClickInProgress.Add(self);
        try
        {
            FormControl control = FormControl.Of(self) is { Kind: ControlKind.Checkbox or ControlKind.Radio } c ? c : null;
            bool was = control?.Checked ?? false;
            if (control != null)
                control.Checked = control.Kind == ControlKind.Checkbox ? !was : true;
            PointerEventNative e = EventImpl.Make(dom, new PointerEventNative(), InterfaceIds.PointerEvent, "click", bubbles: true, cancelable: true, trusted: false);
            e.Composed = true;
            e.View = dom.Global;
            e.Detail = 1;
            e.PointerId = -1;
            bool proceed = EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, self), e);
            if (control != null)
            {
                if (!proceed)
                    control.Checked = was;
                else if (control.Checked != was)
                {
                    UiEvents.FireInput(dom, self);
                    UiEvents.Fire(dom, self, "change", bubbles: true);
                }
                return;
            }
            if (proceed && self.Tag == KnownAtoms.Label && HTMLLabelElementImpl.get_control(dom, self) is { } labelled)
                click(dom, labelled);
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
}

/// <summary>HTMLOrSVGOrMathMLElement (§3.2.8): <c>dataset</c>, <c>tabIndex</c>, <c>focus</c>, <c>blur</c>.</summary>
public static class HTMLOrSVGOrMathMLElementImpl
{
    public static DOMStringMapNative get_dataset(DomRealm dom, Element self) => Host.Make(dom, new DOMStringMapNative(self), InterfaceIds.DOMStringMap);

    public static int get_tabIndex(DomRealm dom, Element self)
        => Parsing.Integer(self.GetAttribute(KnownAtoms.Tabindex)) ?? (self.IsLink || self.CanBeDisabled || self.Tag is KnownAtoms.Iframe ? 0 : -1);

    public static void set_tabIndex(DomRealm dom, Element self, int value) => self.SetAttribute(KnownAtoms.Tabindex, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>focus() (§6.6.6): through the page's interaction when it is shown; else the focus is kept for script and its events fired here.</summary>
    public static void focus(DomRealm dom, Element self, Dict_FocusOptions options)
    {
        if (dom.Host != null && dom.Host.Focus(self))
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
        if (dom.Host?.View != null)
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
