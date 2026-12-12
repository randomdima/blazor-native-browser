using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// The engine's input as the DOM's trusted events (UI Events, Pointer Events, HTML's focus and control events): each
/// event the engine raises at the page's document (<see cref="IDocumentEventHost"/>) is dispatched to the page's
/// listeners, pointer events with their mouse events after them and a key with its <c>keypress</c>; a canceled one
/// prevents the engine's default action. The page's document is the browser's frame, apart from its own Razor
/// document, so the two never share listeners.
/// </summary>
public sealed class UiEvents(DomRealm dom) : IDocumentEventHost
{
    /// <summary>Runs a dispatch as script (the page's event loop: the realm current, a microtask checkpoint after); the caller's own when null.</summary>
    public Action<Action> RunScript { get; set; }

    public void Dispatch(UiEventArgs e)
    {
        if (e.Target == null)
            return;
        bool proceed = true;
        void Run()
        {
            proceed = DispatchNow(e);
        }
        if (RunScript != null)
            RunScript(Run);
        else
            Run();
        if (!proceed)
            e.PreventDefault();
    }

    private bool DispatchNow(UiEventArgs e)
    {
        JsObject target = Host.WrapperOf(dom, e.Target);
        switch (e.Type)
        {
            case UiEventType.PointerDown:
                return Pointer(e, target, "pointerdown", "mousedown");
            case UiEventType.PointerUp:
                return Pointer(e, target, "pointerup", "mouseup");
            case UiEventType.PointerMove:
                return Pointer(e, target, "pointermove", "mousemove");
            case UiEventType.PointerOver:
                return Pointer(e, target, "pointerover", "mouseover");
            case UiEventType.PointerOut:
                return Pointer(e, target, "pointerout", "mouseout");
            case UiEventType.PointerEnter:
                return Pointer(e, target, "pointerenter", "mouseenter", bubbles: false);
            case UiEventType.PointerLeave:
                return Pointer(e, target, "pointerleave", "mouseleave", bubbles: false);
            case UiEventType.GotPointerCapture:
                return Pointer(e, target, "gotpointercapture", null);
            case UiEventType.LostPointerCapture:
                return Pointer(e, target, "lostpointercapture", null);
            case UiEventType.Click:
                return Click(e, target);
            case UiEventType.Wheel:
                WheelEventNative wheel = Mouse(new WheelEventNative(), InterfaceIds.WheelEvent, e, "wheel", true, true);
                (wheel.DeltaX, wheel.DeltaY) = (e.DeltaX * 100, e.DeltaY * 100);
                return EventTargetImpl.Dispatch(dom, target, wheel);
            case UiEventType.KeyDown:
                bool down = EventTargetImpl.Dispatch(dom, target, Key(e, "keydown"));
                if (down && (e.Text >= ' ' || e.Key == UiKey.Enter) && (e.Modifiers & (UiModifiers.Control | UiModifiers.Alt | UiModifiers.Meta)) == 0)
                    down = EventTargetImpl.Dispatch(dom, target, Key(e, "keypress"));
                if (down && e.Key == UiKey.Enter && e.Target.Tag == KnownAtoms.Input && FormSubmission.BlocksImplicitSubmission(FormControlsImpl.InputType(e.Target)))
                    FormSubmission.ImplicitSubmit(dom, e.Target);
                return down;
            case UiEventType.KeyUp:
                return EventTargetImpl.Dispatch(dom, target, Key(e, "keyup"));
            case UiEventType.Focus:
                return FireFocus(dom, e.Target, "focus", null);
            case UiEventType.Blur:
                return FireFocus(dom, e.Target, "blur", null);
            case UiEventType.FocusIn:
                return FireFocus(dom, e.Target, "focusin", null);
            case UiEventType.FocusOut:
                return FireFocus(dom, e.Target, "focusout", null);
            case UiEventType.Change:
                if (FormControl.Of(e.Target) is { Kind: ControlKind.Checkbox or ControlKind.Radio })
                    ControlState.Of(e.Target).DirtyChecked = true;
                return Fire(dom, e.Target, "change", bubbles: true);
            case UiEventType.Input:
                ControlState state = ControlState.Of(e.Target);
                if (FormControl.Of(e.Target) is { IsText: true })
                    (state.DirtyValue, state.UserEdited) = (true, true);
                else
                    state.DirtyChecked = true;
                return FireInput(dom, e.Target, "insertText");
        }
        return true;
    }

    /// <summary>
    /// A trusted click: dispatched, then the activation behaviour the bindings carry out (a link followed through the
    /// page's navigable, a form submitted or reset), the engine's own default then prevented; a checkbox's, a radio
    /// button's and a label's the engine carries out itself.
    /// </summary>
    private bool Click(UiEventArgs e, JsObject target)
    {
        bool proceed = Pointer(e, target, "click", null, detail: 1);
        if (FormSubmission.ActivationTarget(e.Target, bubbles: true) is not { } activation || FormSubmission.IsEngineActivated(activation))
            return proceed;
        if (proceed)
            FormSubmission.Activate(dom, activation, e.Target);
        return false;
    }

    private T Mouse<T>(T m, int id, UiEventArgs e, string type, bool bubbles, bool cancelable) where T : MouseEventNative
    {
        EventImpl.Make(dom, m, id, type, bubbles, cancelable);
        m.Composed = true;
        m.View = dom.Global;
        (m.ClientX, m.ClientY, m.ScreenX, m.ScreenY) = (e.X, e.Y, e.X, e.Y);
        m.Button = (short)Math.Max(0, e.Button);
        m.Buttons = (ushort)(e.Type == UiEventType.PointerDown ? 1 << Math.Max(0, e.Button) : 0);
        (m.CtrlKey, m.ShiftKey, m.AltKey, m.MetaKey) = Modifiers(e.Modifiers);
        return m;
    }

    private static (bool, bool, bool, bool) Modifiers(UiModifiers m)
        => ((m & UiModifiers.Control) != 0, (m & UiModifiers.Shift) != 0, (m & UiModifiers.Alt) != 0, (m & UiModifiers.Meta) != 0);

    /// <summary>A pointer event, then its compatibility mouse event unless the pointer event was canceled (Pointer Events §11).</summary>
    private bool Pointer(UiEventArgs e, JsObject target, string pointerType, string mouseType, bool bubbles = true, int detail = 0)
    {
        bool cancelable = bubbles && pointerType is not ("pointerover" or "pointerout" or "gotpointercapture" or "lostpointercapture");
        PointerEventNative p = Mouse(new PointerEventNative(), InterfaceIds.PointerEvent, e, pointerType, bubbles, cancelable);
        (p.PointerId, p.PointerType, p.IsPrimary, p.Detail) = (1, e.Touch ? "touch" : "mouse", true, detail);
        p.Pressure = e.Type == UiEventType.PointerDown || p.Buttons != 0 ? 0.5f : 0;
        bool proceed = EventTargetImpl.Dispatch(dom, target, p);
        if (mouseType == null || !proceed && pointerType == "pointerdown")
            return proceed;
        MouseEventNative m = Mouse(new MouseEventNative(), InterfaceIds.MouseEvent, e, mouseType, bubbles, cancelable);
        m.Detail = mouseType is "mousedown" or "mouseup" ? 1 : 0;
        return EventTargetImpl.Dispatch(dom, target, m) && proceed;
    }

    private KeyboardEventNative Key(UiEventArgs e, string type)
    {
        KeyboardEventNative k = EventImpl.Make(dom, new KeyboardEventNative(), InterfaceIds.KeyboardEvent, type, bubbles: true, cancelable: true);
        k.Composed = true;
        k.View = dom.Global;
        (k.CtrlKey, k.ShiftKey, k.AltKey, k.MetaKey) = Modifiers(e.Modifiers);
        (string key, string code, uint keyCode) = e.Key switch
        {
            UiKey.Tab => ("Tab", "Tab", 9u),
            UiKey.Enter => ("Enter", "Enter", 13u),
            UiKey.Escape => ("Escape", "Escape", 27u),
            UiKey.Space => (" ", "Space", 32u),
            UiKey.Backspace => ("Backspace", "Backspace", 8u),
            UiKey.Delete => ("Delete", "Delete", 46u),
            UiKey.ArrowLeft => ("ArrowLeft", "ArrowLeft", 37u),
            UiKey.ArrowUp => ("ArrowUp", "ArrowUp", 38u),
            UiKey.ArrowRight => ("ArrowRight", "ArrowRight", 39u),
            UiKey.ArrowDown => ("ArrowDown", "ArrowDown", 40u),
            UiKey.Home => ("Home", "Home", 36u),
            UiKey.End => ("End", "End", 35u),
            UiKey.PageUp => ("PageUp", "PageUp", 33u),
            UiKey.PageDown => ("PageDown", "PageDown", 34u),
            _ when e.Text != 0 => Printable(e.Text),
            _ => ("Unidentified", "", 0u),
        };
        (k.Key, k.Code, k.KeyCode, k.Which) = (key, code, keyCode, keyCode);
        if (type == "keypress")
        {
            uint charCode = e.Key == UiKey.Enter ? 13u : (uint)e.Text;
            (k.CharCode, k.KeyCode, k.Which) = (charCode, charCode, charCode);
        }
        return k;
    }

    private static (string, string, uint) Printable(int text)
    {
        string key = char.ConvertFromUtf32(text);
        char c = key.Length == 1 ? key[0] : '\0';
        return c switch
        {
            >= 'a' and <= 'z' => (key, "Key" + char.ToUpperInvariant(c), (uint)char.ToUpperInvariant(c)),
            >= 'A' and <= 'Z' => (key, "Key" + c, c),
            >= '0' and <= '9' => (key, "Digit" + c, c),
            _ => (key, "", 0u),
        };
    }

    public static bool Fire(DomRealm dom, Element target, string type, bool bubbles = false, bool cancelable = false)
        => EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, target), EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, type, bubbles, cancelable));

    public static bool FireInput(DomRealm dom, Element target, string inputType = "")
    {
        InputEventNative e = EventImpl.Make(dom, new InputEventNative(), InterfaceIds.InputEvent, "input", bubbles: true);
        (e.Composed, e.InputType, e.View) = (true, inputType, dom.Global);
        return EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, target), e);
    }

    public static bool FireFocus(DomRealm dom, Element target, string type, Element related)
    {
        FocusEventNative e = EventImpl.Make(dom, new FocusEventNative(), InterfaceIds.FocusEvent, type, bubbles: type is "focusin" or "focusout");
        (e.Composed, e.View) = (true, dom.Global);
        e.RelatedTarget = related == null ? null : Host.WrapperOf(dom, related);
        return EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, target), e);
    }
}
