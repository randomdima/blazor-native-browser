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
    /// <summary>The one pointer's id: the engine has one pointer, a mouse or the primary touch (Pointer Events §4.1.3: the mouse's is 1).</summary>
    public const int PointerId = 1;

    /// <summary>Runs a dispatch as script (the page's event loop: the realm current, a microtask checkpoint after); the caller's own when null.</summary>
    public Action<Action> RunScript { get; set; }

    /// <summary>The element script focused before the page was shown, whose focus the engine has just taken over: its focusin is not fired again.</summary>
    private Element _handedOver;

    /// <summary>The edit a key's <c>beforeinput</c> announced, which the engine's <see cref="UiEventType.Input"/> then reports.</summary>
    private (string InputType, string Data)? _edit;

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
        if (e.Type is UiEventType.PointerDown or UiEventType.PointerUp or UiEventType.PointerMove or UiEventType.Wheel or UiEventType.KeyDown or UiEventType.KeyUp)
            dom.InputAt = System.Diagnostics.Stopwatch.GetTimestamp();
        // Activation-triggering input (HTML §6.4.1): a key that is not Escape nor a modifier alone, a press.
        if (e.Type == UiEventType.PointerDown || e.Type == UiEventType.KeyDown && e.Key != UiKey.Escape && (e.Key != UiKey.Other || e.Text != 0))
            dom.ActivatedAt = System.Diagnostics.Stopwatch.GetTimestamp();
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
                return KeyDown(e, target);
            case UiEventType.KeyUp:
                return EventTargetImpl.Dispatch(dom, target, Key(e, "keyup"));
            case UiEventType.Focus:
                if (dom.ScriptFocus is { } before)
                {
                    // Focused by script before the page was shown: handed to the engine as it is shown (its events
                    // fired then already), or losing the focus to another element now.
                    dom.ScriptFocus = null;
                    if (before == e.Target)
                    {
                        _handedOver = before;
                        return true;
                    }
                    FireFocus(dom, before, "blur", e.Target);
                    FireFocus(dom, before, "focusout", e.Target);
                }
                return FireFocus(dom, e.Target, "focus", null);
            case UiEventType.Blur:
                return FireFocus(dom, e.Target, "blur", null);
            case UiEventType.FocusIn:
                if (_handedOver == e.Target)
                {
                    _handedOver = null;
                    return true;
                }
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
                (string inputType, string data) = _edit ?? ("insertText", null);
                _edit = null;
                return FireInput(dom, e.Target, inputType, data);
        }
        return true;
    }

    /// <summary>
    /// A key going down (UI Events §5.3, Input Events 2): <c>keydown</c>; <c>keypress</c> for a key that types; then, in an
    /// editable text control, <c>beforeinput</c> for the edit the engine is about to make, which a listener can cancel; and
    /// Ctrl+C, X and V as the clipboard's events (Clipboard API §7.1), the engine's own clipboard work left to it or prevented.
    /// </summary>
    private bool KeyDown(UiEventArgs e, JsObject target)
    {
        _edit = null;
        bool down = EventTargetImpl.Dispatch(dom, target, Key(e, "keydown"));
        bool command = (e.Modifiers & (UiModifiers.Control | UiModifiers.Alt | UiModifiers.Meta)) != 0;
        if (down && (e.Text >= ' ' || e.Key == UiKey.Enter) && !command)
            down = EventTargetImpl.Dispatch(dom, target, Key(e, "keypress"));
        if (!down)
            return false;
        bool shortcut = (e.Modifiers & (UiModifiers.Control | UiModifiers.Meta)) != 0 && (e.Modifiers & UiModifiers.Alt) == 0;
        switch (shortcut ? e.Text : 0)
        {
            case 'c' or 'C' or 'x' or 'X':
                bool proceed = Editing.CopyKey(dom, e.Target, cut: e.Text is 'x' or 'X', out _edit);
                return proceed;
            case 'v' or 'V':
                Editing.PasteKey(dom, e.Target);
                return false;
        }
        if (Editing.EditableControl(e.Target) is { } control && Editing.EditOf(e.Key, e.Modifiers, e.Text, control) is { } edit)
        {
            if (!Editing.FireBeforeInput(dom, e.Target, edit.InputType, edit.Data))
                return false;
            _edit = edit;
        }
        if (e.Key == UiKey.Enter && e.Target.Tag == KnownAtoms.Input && FormSubmission.BlocksImplicitSubmission(FormControlsImpl.InputType(e.Target)))
            FormSubmission.ImplicitSubmit(dom, e.Target);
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
        if (e.Type == UiEventType.PointerDown)
            _buttons |= ButtonsBit(e.Button);
        else if (e.Type == UiEventType.PointerUp)
            _buttons &= (ushort)~ButtonsBit(e.Button);
        m.Buttons = _buttons;
        (m.CtrlKey, m.ShiftKey, m.AltKey, m.MetaKey) = Modifiers(e.Modifiers);
        return m;
    }

    /// <summary>The buttons held down, as <c>buttons</c> reports them during a drag (UI Events §3.4.1): a press sets its bit, a release clears it.</summary>
    private ushort _buttons;

    /// <summary>A button's bit in <c>buttons</c>: primary 1, secondary 2, auxiliary (middle) 4, back 8, forward 16.</summary>
    private static ushort ButtonsBit(int button) => button switch { 0 => 1, 1 => 4, 2 => 2, 3 => 8, 4 => 16, _ => 0 };

    private static (bool, bool, bool, bool) Modifiers(UiModifiers m)
        => ((m & UiModifiers.Control) != 0, (m & UiModifiers.Shift) != 0, (m & UiModifiers.Alt) != 0, (m & UiModifiers.Meta) != 0);

    /// <summary>A pointer event, then its compatibility mouse event unless the pointer event was canceled (Pointer Events §11).</summary>
    private bool Pointer(UiEventArgs e, JsObject target, string pointerType, string mouseType, bool bubbles = true, int detail = 0)
    {
        bool cancelable = bubbles && pointerType is not ("pointerover" or "pointerout" or "gotpointercapture" or "lostpointercapture");
        PointerEventNative p = Mouse(new PointerEventNative(), InterfaceIds.PointerEvent, e, pointerType, bubbles, cancelable);
        (p.PointerId, p.PointerType, p.IsPrimary, p.Detail) = (PointerId, e.Touch ? "touch" : "mouse", true, detail);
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

    /// <summary>
    /// A typed character's <c>key</c>, and the <c>code</c> and <c>keyCode</c> of the key that types it on a US layout (UI
    /// Events KeyboardEvent code values §4.1, keyCode as Chromium gives it): platforms report the character, not the
    /// physical key (Tech-Debt W22). Others have no code and keyCode 0.
    /// </summary>
    private static (string, string, uint) Printable(int text)
    {
        string key = char.ConvertFromUtf32(text);
        char c = key.Length == 1 ? key[0] : '\0';
        return c switch
        {
            >= 'a' and <= 'z' => (key, "Key" + char.ToUpperInvariant(c), (uint)char.ToUpperInvariant(c)),
            >= 'A' and <= 'Z' => (key, "Key" + c, c),
            >= '0' and <= '9' => (key, "Digit" + c, c),
            ')' => (key, "Digit0", 48u),
            '!' => (key, "Digit1", 49u),
            '@' => (key, "Digit2", 50u),
            '#' => (key, "Digit3", 51u),
            '$' => (key, "Digit4", 52u),
            '%' => (key, "Digit5", 53u),
            '^' => (key, "Digit6", 54u),
            '&' => (key, "Digit7", 55u),
            '*' => (key, "Digit8", 56u),
            '(' => (key, "Digit9", 57u),
            ';' or ':' => (key, "Semicolon", 186u),
            '=' or '+' => (key, "Equal", 187u),
            ',' or '<' => (key, "Comma", 188u),
            '-' or '_' => (key, "Minus", 189u),
            '.' or '>' => (key, "Period", 190u),
            '/' or '?' => (key, "Slash", 191u),
            '`' or '~' => (key, "Backquote", 192u),
            '[' or '{' => (key, "BracketLeft", 219u),
            '\\' or '|' => (key, "Backslash", 220u),
            ']' or '}' => (key, "BracketRight", 221u),
            '\'' or '"' => (key, "Quote", 222u),
            _ => (key, "", 0u),
        };
    }

    public static bool Fire(DomRealm dom, Element target, string type, bool bubbles = false, bool cancelable = false)
        => EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, target), EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, type, bubbles, cancelable));

    public static bool FireInput(DomRealm dom, Element target, string inputType = "", string data = null)
    {
        InputEventNative e = EventImpl.Make(dom, new InputEventNative(), InterfaceIds.InputEvent, "input", bubbles: true);
        (e.Composed, e.InputType, e.Data, e.View) = (true, inputType, data, dom.Global);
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
