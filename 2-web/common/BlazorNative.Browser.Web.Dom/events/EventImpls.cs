using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

public static class EventImpl
{
    /// <summary>An event made by the browser (not by script): initialized, trusted when the user agent dispatches it.</summary>
    public static T Make<T>(DomRealm dom, T e, int id, string type, bool bubbles = false, bool cancelable = false, bool trusted = true) where T : EventNative
    {
        Host.Make(dom, e, id);
        e.Init(type, bubbles, cancelable);
        e.IsTrusted = trusted;
        return e;
    }

    internal static T Init<T>(T e, string type, Dict_EventInit init) where T : EventNative
    {
        e.Init(type, init.Bubbles, init.Cancelable);
        e.Composed = init.Composed;
        return e;
    }

    public static EventNative Construct(DomRealm dom, string type, Dict_EventInit init) => Init(new EventNative(), type, init);

    public static string get_type(DomRealm dom, EventNative self) => self.Type;
    public static JsObject get_target(DomRealm dom, EventNative self) => self.Target;
    public static JsObject get_srcElement(DomRealm dom, EventNative self) => self.Target;
    public static JsObject get_currentTarget(DomRealm dom, EventNative self) => self.CurrentTarget;
    /// <summary>composedPath (DOM §2.2): the path, less what closed shadow trees hide from the current target.</summary>
    public static JsObject[] composedPath(DomRealm dom, EventNative self)
    {
        if (!self.Dispatching || self.Path == null)
            return [];
        Node from = (self.CurrentTarget as PlatformObject)?.Native as Node;
        return [.. self.Path.Where(p => p is not PlatformObject { Native: Node node } || !Shadows.ClosedHidden(node, from))];
    }
    public static ushort get_eventPhase(DomRealm dom, EventNative self) => self.Phase;
    public static void stopPropagation(DomRealm dom, EventNative self) => self.StopPropagation = true;
    public static bool get_cancelBubble(DomRealm dom, EventNative self) => self.StopPropagation;

    public static void set_cancelBubble(DomRealm dom, EventNative self, bool value)
    {
        if (value)
            self.StopPropagation = true;
    }

    public static void stopImmediatePropagation(DomRealm dom, EventNative self) => self.StopPropagation = self.StopImmediate = true;
    public static bool get_bubbles(DomRealm dom, EventNative self) => self.Bubbles;
    public static bool get_cancelable(DomRealm dom, EventNative self) => self.Cancelable;
    public static bool get_returnValue(DomRealm dom, EventNative self) => !self.Canceled;

    public static void set_returnValue(DomRealm dom, EventNative self, bool value)
    {
        if (!value)
            Cancel(self);
    }

    public static void preventDefault(DomRealm dom, EventNative self) => Cancel(self);

    /// <summary>"Set the canceled flag" (§2.2): only for a cancelable event, not from a passive listener.</summary>
    public static void Cancel(EventNative e)
    {
        if (e.Cancelable && !e.InPassiveListener)
            e.Canceled = true;
    }

    public static bool get_defaultPrevented(DomRealm dom, EventNative self) => self.Canceled;
    public static bool get_composed(DomRealm dom, EventNative self) => self.Composed;
    public static bool get_isTrusted(DomRealm dom, EventNative self) => self.IsTrusted;
    public static double get_timeStamp(DomRealm dom, EventNative self) => self.TimeStamp;

    public static void initEvent(DomRealm dom, EventNative self, string type, bool bubbles, bool cancelable)
    {
        if (!self.Dispatching)
            self.Init(type, bubbles, cancelable);
    }
}

public static class CustomEventImpl
{
    public static CustomEventNative Construct(DomRealm dom, string type, Dict_CustomEventInit init)
    {
        var e = new CustomEventNative { Detail = init.Detail };
        e.Init(type, init.Bubbles, init.Cancelable);
        e.Composed = init.Composed;
        return e;
    }

    public static JsValue get_detail(DomRealm dom, CustomEventNative self) => self.Detail;

    public static void initCustomEvent(DomRealm dom, CustomEventNative self, string type, bool bubbles, bool cancelable, JsValue detail)
    {
        if (self.Dispatching)
            return;
        self.Init(type, bubbles, cancelable);
        self.Detail = detail;
    }
}

public static class UIEventImpl
{
    /// <summary>EventModifierInit's other modifiers (UI Events §5.1.1.1), kept by the names <c>getModifierState</c> takes.</summary>
    internal static void Modifiers(UIEventNative e, Dict_EventModifierInit init)
    {
        (bool On, string Name)[] others = [(init.ModifierAltGraph, "AltGraph"), (init.ModifierCapsLock, "CapsLock"), (init.ModifierFn, "Fn"), (init.ModifierFnLock, "FnLock"),
            (init.ModifierHyper, "Hyper"), (init.ModifierNumLock, "NumLock"), (init.ModifierScrollLock, "ScrollLock"), (init.ModifierSuper, "Super"),
            (init.ModifierSymbol, "Symbol"), (init.ModifierSymbolLock, "SymbolLock")];
        foreach ((bool on, string name) in others)
        {
            if (on)
                (e.OtherModifiers ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
        }
    }

    internal static bool ModifierState(UIEventNative e, bool ctrl, bool shift, bool alt, bool meta, string key) => key switch
    {
        "Control" => ctrl,
        "Shift" => shift,
        "Alt" => alt,
        "Meta" => meta,
        _ => e.OtherModifiers?.Contains(key) == true,
    };

    internal static T Init<T>(T e, string type, Dict_UIEventInit init) where T : UIEventNative
    {
        e.Init(type, init.Bubbles, init.Cancelable);
        e.Composed = init.Composed;
        e.View = init.View;
        e.Detail = init.Detail;
        e.Which = init.Which;
        return e;
    }

    public static UIEventNative Construct(DomRealm dom, string type, Dict_UIEventInit init) => Init(new UIEventNative(), type, init);
    public static JsObject get_view(DomRealm dom, UIEventNative self) => self.View;
    public static int get_detail(DomRealm dom, UIEventNative self) => self.Detail;
    public static uint get_which(DomRealm dom, UIEventNative self) => self.Which;

    public static void initUIEvent(DomRealm dom, UIEventNative self, string type, bool bubbles, bool cancelable, JsObject view, int detail)
    {
        if (self.Dispatching)
            return;
        self.Init(type, bubbles, cancelable);
        self.View = view;
        self.Detail = detail;
    }
}

public static class MouseEventImpl
{
    internal static T Init<T>(T e, string type, Dict_MouseEventInit init) where T : MouseEventNative
    {
        UIEventImpl.Init(e, type, init);
        (e.ScreenX, e.ScreenY, e.ClientX, e.ClientY) = (init.ScreenX, init.ScreenY, init.ClientX, init.ClientY);
        (e.Button, e.Buttons, e.RelatedTarget) = (init.Button, init.Buttons, init.RelatedTarget);
        (e.CtrlKey, e.ShiftKey, e.AltKey, e.MetaKey) = (init.CtrlKey, init.ShiftKey, init.AltKey, init.MetaKey);
        UIEventImpl.Modifiers(e, init);
        return e;
    }

    public static MouseEventNative Construct(DomRealm dom, string type, Dict_MouseEventInit init) => Init(new MouseEventNative(), type, init);
    public static double get_screenX(DomRealm dom, MouseEventNative self) => self.ScreenX;
    public static double get_screenY(DomRealm dom, MouseEventNative self) => self.ScreenY;
    public static double get_clientX(DomRealm dom, MouseEventNative self) => self.ClientX;
    public static double get_clientY(DomRealm dom, MouseEventNative self) => self.ClientY;
    public static double get_x(DomRealm dom, MouseEventNative self) => self.ClientX;
    public static double get_y(DomRealm dom, MouseEventNative self) => self.ClientY;
    public static double get_pageX(DomRealm dom, MouseEventNative self) => self.ClientX + Geometry.ScrollOf(dom).X;
    public static double get_pageY(DomRealm dom, MouseEventNative self) => self.ClientY + Geometry.ScrollOf(dom).Y;
    public static double get_offsetX(DomRealm dom, MouseEventNative self) => self.ClientX - Geometry.TargetOrigin(dom, self.Target).X;
    public static double get_offsetY(DomRealm dom, MouseEventNative self) => self.ClientY - Geometry.TargetOrigin(dom, self.Target).Y;
    public static bool get_ctrlKey(DomRealm dom, MouseEventNative self) => self.CtrlKey;
    public static bool get_shiftKey(DomRealm dom, MouseEventNative self) => self.ShiftKey;
    public static bool get_altKey(DomRealm dom, MouseEventNative self) => self.AltKey;
    public static bool get_metaKey(DomRealm dom, MouseEventNative self) => self.MetaKey;
    public static short get_button(DomRealm dom, MouseEventNative self) => self.Button;
    public static ushort get_buttons(DomRealm dom, MouseEventNative self) => self.Buttons;
    public static JsObject get_relatedTarget(DomRealm dom, MouseEventNative self) => self.RelatedTarget;

    public static bool getModifierState(DomRealm dom, MouseEventNative self, string key)
        => UIEventImpl.ModifierState(self, self.CtrlKey, self.ShiftKey, self.AltKey, self.MetaKey, key);

    public static void initMouseEvent(DomRealm dom, MouseEventNative self, string type, bool bubbles, bool cancelable, JsObject view, int detail,
        int screenX, int screenY, int clientX, int clientY, bool ctrlKey, bool altKey, bool shiftKey, bool metaKey, short button, JsObject relatedTarget)
    {
        if (self.Dispatching)
            return;
        self.Init(type, bubbles, cancelable);
        (self.View, self.Detail, self.ScreenX, self.ScreenY, self.ClientX, self.ClientY) = (view, detail, screenX, screenY, clientX, clientY);
        (self.CtrlKey, self.AltKey, self.ShiftKey, self.MetaKey, self.Button, self.RelatedTarget) = (ctrlKey, altKey, shiftKey, metaKey, button, relatedTarget);
    }
}

public static class PointerEventImpl
{
    public static PointerEventNative Construct(DomRealm dom, string type, Dict_PointerEventInit init)
    {
        PointerEventNative e = MouseEventImpl.Init(new PointerEventNative(), type, init);
        (e.PointerId, e.Width, e.Height, e.Pressure, e.TangentialPressure) = (init.PointerId, init.Width, init.Height, init.Pressure, init.TangentialPressure);
        (e.TiltX, e.TiltY, e.Twist, e.PointerType, e.IsPrimary) = (init.TiltX ?? 0, init.TiltY ?? 0, init.Twist, init.PointerType, init.IsPrimary);
        (e.AltitudeAngle, e.AzimuthAngle) = (init.AltitudeAngle ?? Math.PI / 2, init.AzimuthAngle ?? 0);
        return e;
    }

    public static int get_pointerId(DomRealm dom, PointerEventNative self) => self.PointerId;
    public static double get_width(DomRealm dom, PointerEventNative self) => self.Width;
    public static double get_height(DomRealm dom, PointerEventNative self) => self.Height;
    public static float get_pressure(DomRealm dom, PointerEventNative self) => self.Pressure;
    public static float get_tangentialPressure(DomRealm dom, PointerEventNative self) => (float)self.TangentialPressure;
    public static int get_tiltX(DomRealm dom, PointerEventNative self) => self.TiltX;
    public static int get_tiltY(DomRealm dom, PointerEventNative self) => self.TiltY;
    public static int get_twist(DomRealm dom, PointerEventNative self) => self.Twist;
    public static double get_altitudeAngle(DomRealm dom, PointerEventNative self) => self.AltitudeAngle;
    public static double get_azimuthAngle(DomRealm dom, PointerEventNative self) => self.AzimuthAngle;
    public static string get_pointerType(DomRealm dom, PointerEventNative self) => self.PointerType;
    public static bool get_isPrimary(DomRealm dom, PointerEventNative self) => self.IsPrimary;
}

public static class WheelEventImpl
{
    public static WheelEventNative Construct(DomRealm dom, string type, Dict_WheelEventInit init)
    {
        WheelEventNative e = MouseEventImpl.Init(new WheelEventNative(), type, init);
        (e.DeltaX, e.DeltaY, e.DeltaZ, e.DeltaMode) = (init.DeltaX, init.DeltaY, init.DeltaZ, init.DeltaMode);
        return e;
    }

    public static double get_deltaX(DomRealm dom, WheelEventNative self) => self.DeltaX;
    public static double get_deltaY(DomRealm dom, WheelEventNative self) => self.DeltaY;
    public static double get_deltaZ(DomRealm dom, WheelEventNative self) => self.DeltaZ;
    public static uint get_deltaMode(DomRealm dom, WheelEventNative self) => self.DeltaMode;
}

public static class KeyboardEventImpl
{
    public static KeyboardEventNative Construct(DomRealm dom, string type, Dict_KeyboardEventInit init)
    {
        KeyboardEventNative e = UIEventImpl.Init(new KeyboardEventNative(), type, init);
        (e.Key, e.Code, e.Location, e.Repeat, e.IsComposing) = (init.Key, init.Code, init.Location, init.Repeat, init.IsComposing);
        (e.CtrlKey, e.ShiftKey, e.AltKey, e.MetaKey, e.CharCode, e.KeyCode) = (init.CtrlKey, init.ShiftKey, init.AltKey, init.MetaKey, init.CharCode, init.KeyCode);
        UIEventImpl.Modifiers(e, init);
        return e;
    }

    public static string get_key(DomRealm dom, KeyboardEventNative self) => self.Key;
    public static string get_code(DomRealm dom, KeyboardEventNative self) => self.Code;
    public static uint get_location(DomRealm dom, KeyboardEventNative self) => self.Location;
    public static bool get_ctrlKey(DomRealm dom, KeyboardEventNative self) => self.CtrlKey;
    public static bool get_shiftKey(DomRealm dom, KeyboardEventNative self) => self.ShiftKey;
    public static bool get_altKey(DomRealm dom, KeyboardEventNative self) => self.AltKey;
    public static bool get_metaKey(DomRealm dom, KeyboardEventNative self) => self.MetaKey;
    public static bool get_repeat(DomRealm dom, KeyboardEventNative self) => self.Repeat;
    public static bool get_isComposing(DomRealm dom, KeyboardEventNative self) => self.IsComposing;
    public static uint get_charCode(DomRealm dom, KeyboardEventNative self) => self.CharCode;
    public static uint get_keyCode(DomRealm dom, KeyboardEventNative self) => self.KeyCode;

    public static bool getModifierState(DomRealm dom, KeyboardEventNative self, string key)
        => UIEventImpl.ModifierState(self, self.CtrlKey, self.ShiftKey, self.AltKey, self.MetaKey, key);
}

public static class FocusEventImpl
{
    public static FocusEventNative Construct(DomRealm dom, string type, Dict_FocusEventInit init)
    {
        FocusEventNative e = UIEventImpl.Init(new FocusEventNative(), type, init);
        e.RelatedTarget = init.RelatedTarget;
        return e;
    }

    public static JsObject get_relatedTarget(DomRealm dom, FocusEventNative self) => self.RelatedTarget;
}

/// <summary>CSS Animations' AnimationEvent: constructible only, as the engine runs no CSS animations that would fire one.</summary>
public static class AnimationEventImpl
{
    public static AnimationEventNative Construct(DomRealm dom, string type, Dict_AnimationEventInit init)
    {
        AnimationEventNative e = EventImpl.Init(new AnimationEventNative(), type, init);
        (e.Name, e.ElapsedTime, e.PseudoElement) = (init.AnimationName, init.ElapsedTime, init.PseudoElement);
        return e;
    }

    public static string get_animationName(DomRealm dom, AnimationEventNative self) => self.Name;
    public static double get_elapsedTime(DomRealm dom, AnimationEventNative self) => self.ElapsedTime;
    public static string get_pseudoElement(DomRealm dom, AnimationEventNative self) => self.PseudoElement;
}

/// <summary>CSS Transitions' TransitionEvent: constructible only, as the engine fires no transition events.</summary>
public static class TransitionEventImpl
{
    public static TransitionEventNative Construct(DomRealm dom, string type, Dict_TransitionEventInit init)
    {
        TransitionEventNative e = EventImpl.Init(new TransitionEventNative(), type, init);
        (e.Name, e.ElapsedTime, e.PseudoElement) = (init.PropertyName, init.ElapsedTime, init.PseudoElement);
        return e;
    }

    public static string get_propertyName(DomRealm dom, TransitionEventNative self) => self.Name;
    public static double get_elapsedTime(DomRealm dom, TransitionEventNative self) => self.ElapsedTime;
    public static string get_pseudoElement(DomRealm dom, TransitionEventNative self) => self.PseudoElement;
}

public static class InputEventImpl
{
    public static InputEventNative Construct(DomRealm dom, string type, Dict_InputEventInit init)
    {
        InputEventNative e = UIEventImpl.Init(new InputEventNative(), type, init);
        (e.Data, e.IsComposing, e.InputType, e.DataTransfer) = (init.Data, init.IsComposing, init.InputType, init.DataTransfer);
        return e;
    }

    public static DataTransferNative get_dataTransfer(DomRealm dom, InputEventNative self) => self.DataTransfer;

    public static string get_data(DomRealm dom, InputEventNative self) => self.Data;
    public static bool get_isComposing(DomRealm dom, InputEventNative self) => self.IsComposing;
    public static string get_inputType(DomRealm dom, InputEventNative self) => self.InputType;
}

public static class ErrorEventImpl
{
    public static ErrorEventNative Construct(DomRealm dom, string type, Dict_ErrorEventInit init)
    {
        ErrorEventNative e = EventImpl.Init(new ErrorEventNative(), type, init);
        (e.Message, e.Filename, e.Lineno, e.Colno, e.Error) = (init.Message, init.Filename, init.Lineno, init.Colno, init.HasError ? init.Error : JsValue.Undefined);
        return e;
    }

    public static string get_message(DomRealm dom, ErrorEventNative self) => self.Message;
    public static string get_filename(DomRealm dom, ErrorEventNative self) => self.Filename;
    public static uint get_lineno(DomRealm dom, ErrorEventNative self) => self.Lineno;
    public static uint get_colno(DomRealm dom, ErrorEventNative self) => self.Colno;
    public static JsValue get_error(DomRealm dom, ErrorEventNative self) => self.Error;
}

public static class PromiseRejectionEventImpl
{
    public static PromiseRejectionEventNative Construct(DomRealm dom, string type, Dict_PromiseRejectionEventInit init)
    {
        PromiseRejectionEventNative e = EventImpl.Init(new PromiseRejectionEventNative(), type, init);
        (e.Promise, e.Reason) = (init.Promise, init.HasReason ? init.Reason : JsValue.Undefined);
        return e;
    }

    public static JsObject get_promise(DomRealm dom, PromiseRejectionEventNative self) => self.Promise;
    public static JsValue get_reason(DomRealm dom, PromiseRejectionEventNative self) => self.Reason;
}

public static class HashChangeEventImpl
{
    public static HashChangeEventNative Construct(DomRealm dom, string type, Dict_HashChangeEventInit init)
    {
        HashChangeEventNative e = EventImpl.Init(new HashChangeEventNative(), type, init);
        (e.OldUrl, e.NewUrl) = (init.OldURL, init.NewURL);
        return e;
    }

    public static string get_oldURL(DomRealm dom, HashChangeEventNative self) => self.OldUrl;
    public static string get_newURL(DomRealm dom, HashChangeEventNative self) => self.NewUrl;
}

public static class PopStateEventImpl
{
    public static PopStateEventNative Construct(DomRealm dom, string type, Dict_PopStateEventInit init)
    {
        PopStateEventNative e = EventImpl.Init(new PopStateEventNative(), type, init);
        (e.State, e.HasUAVisualTransition) = (init.State, init.HasUAVisualTransition);
        return e;
    }

    public static JsValue get_state(DomRealm dom, PopStateEventNative self) => self.State;
    public static bool get_hasUAVisualTransition(DomRealm dom, PopStateEventNative self) => self.HasUAVisualTransition;
}

public static class PageTransitionEventImpl
{
    public static PageTransitionEventNative Construct(DomRealm dom, string type, Dict_PageTransitionEventInit init)
    {
        PageTransitionEventNative e = EventImpl.Init(new PageTransitionEventNative(), type, init);
        e.Persisted = init.Persisted;
        return e;
    }

    public static bool get_persisted(DomRealm dom, PageTransitionEventNative self) => self.Persisted;
}

public static class BeforeUnloadEventImpl
{
    public static string get_returnValue(DomRealm dom, BeforeUnloadEventNative self) => self.ReturnValue;

    /// <summary>returnValue (HTML §7.1.3.2): a non-empty value cancels the unload, as <c>preventDefault</c> does.</summary>
    public static void set_returnValue(DomRealm dom, BeforeUnloadEventNative self, string value)
    {
        self.ReturnValue = value;
        if (value.Length > 0)
            EventImpl.Cancel(self);
    }
}

public static class SubmitEventImpl
{
    public static SubmitEventNative Construct(DomRealm dom, string type, Dict_SubmitEventInit init)
    {
        SubmitEventNative e = EventImpl.Init(new SubmitEventNative(), type, init);
        e.Submitter = init.Submitter == null ? null : Host.WrapperOf(dom, init.Submitter);
        return e;
    }

    public static BlazorNative.Dom.Element get_submitter(DomRealm dom, SubmitEventNative self) => (self.Submitter as PlatformObject)?.Native as BlazorNative.Dom.Element;
}

/// <summary>The page lifecycle's events (HTML §7.4.6.5, §7.6): <c>pageshow</c>, <c>pagehide</c>, <c>beforeunload</c>, <c>unload</c>.</summary>
public static class PageEvents
{
    public static void PageTransition(DomRealm dom, string type)
    {
        PageTransitionEventNative e = EventImpl.Make(dom, new PageTransitionEventNative(), InterfaceIds.PageTransitionEvent, type);
        EventTargetImpl.Dispatch(dom, dom.Global, e);
    }

    /// <summary>"Unloading document cleanup steps": <c>pagehide</c> (not persisted: there is no back-forward cache), then <c>unload</c>.</summary>
    public static void Unload(DomRealm dom)
    {
        PageTransition(dom, "pagehide");
        EventTargetImpl.Dispatch(dom, dom.Global, EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, "unload"));
    }

    /// <summary><c>beforeunload</c> (§7.4.2.5 "prompt to unload"): whether the page asked to stay (canceled it or set a return value).</summary>
    public static bool BeforeUnload(DomRealm dom)
    {
        BeforeUnloadEventNative e = EventImpl.Make(dom, new BeforeUnloadEventNative(), InterfaceIds.BeforeUnloadEvent, "beforeunload", cancelable: true);
        return !EventTargetImpl.Dispatch(dom, dom.Global, e) || e.ReturnValue.Length > 0;
    }
}
