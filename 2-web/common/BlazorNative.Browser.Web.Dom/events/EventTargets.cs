using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>An event listener (DOM §2.7): its type, callback and options; an event handler's own listener (HTML §8.1.8.1) has no callback.</summary>
public sealed class Listener
{
    public string Type;
    public JsObject Callback;
    public bool Capture, Passive, Once, Removed;
    public AbortSignalNative Signal;

    /// <summary>The listener of the target's event handler of <see cref="Type"/>: it calls the handler's current value.</summary>
    public bool IsHandler;
}

/// <summary>An event handler (HTML §8.1.8.1): a script's value, or a content attribute's text compiled on first use.</summary>
public sealed class EventHandler
{
    public JsObject Value;

    /// <summary>The content attribute's text the value was compiled from (or is still to be), null when script set it.</summary>
    public string Source;
    public bool Compiled;

    /// <summary>The content attribute's text when last looked at: a change since is a new handler, else script's value stands.</summary>
    public string Seen;
}

/// <summary>An event target's listeners and handlers (DOM §2.7): on a platform object, or the window's on <see cref="DomRealm"/>.</summary>
public sealed class EventTargetData
{
    public List<Listener> Listeners = new List<Listener>();
    public Dictionary<string, EventHandler> Handlers;

    public static EventTargetData Of(DomRealm dom, JsObject target, bool make)
    {
        if (target is PlatformObject p)
            return p.Events ?? (make ? p.Events = new EventTargetData() : null);
        return target == dom.Global ? dom.WindowEvents : null;
    }
}

/// <summary>EventTarget (DOM §2.7): adding, removing and dispatching.</summary>
public static class EventTargetImpl
{
    public static EventTargetNative Construct(DomRealm dom) => new EventTargetNative();

    public static void addEventListener(DomRealm dom, JsObject self, string type, JsObject callback, Union_AddEventListenerOptions_or_Boolean options)
    {
        (bool capture, bool passive, bool once, AbortSignalNative signal) = options.Which switch
        {
            0 => (options.V0.Capture, options.V0.Passive ?? DefaultPassive(dom, self, type), options.V0.Once, options.V0.Signal),
            1 => (options.V1, DefaultPassive(dom, self, type), false, null),
            _ => (false, DefaultPassive(dom, self, type), false, null),
        };
        if (callback == null || signal is { Aborted: true })
            return;
        EventTargetData data = EventTargetData.Of(dom, self, make: true);
        foreach (Listener l in data.Listeners)
        {
            if (!l.IsHandler && l.Type == type && l.Callback == callback && l.Capture == capture)
                return;
        }
        var listener = new Listener { Type = type, Callback = callback, Capture = capture, Passive = passive, Once = once, Signal = signal };
        data.Listeners.Add(listener);
        signal?.OnAbort.Add(() => Remove(data, listener));
    }

    /// <summary>"Default passive value" (§2.7): touch and wheel listeners on the window, the document, its root or body are passive.</summary>
    private static bool DefaultPassive(DomRealm dom, JsObject target, string type)
    {
        if (type is not ("touchstart" or "touchmove" or "wheel" or "mousewheel"))
            return false;
        if (target == dom.Global)
            return true;
        return target is PlatformObject { Native: Node node } && (node is Document || node.Parent is Document || node.Parent?.Parent is Document && node is Element { Tag: KnownAtoms.Body });
    }

    public static void removeEventListener(DomRealm dom, JsObject self, string type, JsObject callback, Union_EventListenerOptions_or_Boolean options)
    {
        bool capture = options.Which switch { 0 => options.V0.Capture, 1 => options.V1, _ => false };
        if (callback == null || EventTargetData.Of(dom, self, make: false) is not { } data)
            return;
        Listener found = data.Listeners.Find(l => !l.IsHandler && l.Type == type && l.Callback == callback && l.Capture == capture);
        if (found != null)
            Remove(data, found);
    }

    internal static void Remove(EventTargetData data, Listener listener)
    {
        listener.Removed = true;
        data.Listeners.Remove(listener);
    }

    public static bool dispatchEvent(DomRealm dom, JsObject self, EventNative e)
    {
        if (e.Dispatching || !e.Initialized)
            throw DomError.InvalidState(dom, "The event is already being dispatched, or was not initialized.");
        e.IsTrusted = false;
        return Dispatch(dom, self, e);
    }

    /// <summary>
    /// The parent in the event path (DOM §2.9 "get the parent", §4.8): a slotted node's slot, a shadow root's host unless
    /// the event is not composed and started in that shadow tree, a node's parent, the document's window but for
    /// <c>load</c>, nothing for the window.
    /// </summary>
    private static JsObject ParentOf(DomRealm dom, JsObject target, EventNative e, Node origin)
    {
        if (target is not PlatformObject { Native: Node node })
            return null;
        if (node is Document document)
            return e.Type != "load" && dom.Host?.Document == document ? dom.Global : null;
        if (node is ShadowRoot root)
            return !e.Composed && origin != null && Shadows.RootOf(origin) == root ? null : Host.WrapperOf(dom, root.Host);
        if (node.Parent is Element { ShadowRoot: { } shadow } && shadow.SlotOf(node) is { } slot)
            return Host.WrapperOf(dom, slot);
        return node.Parent is { } parent ? Host.WrapperOf(dom, parent) : null;
    }

    /// <summary>Dispatch (DOM §2.9): the path from the target up through slots and shadow roots, capturing then bubbling, the target retargeted at each; whether the event was not canceled.</summary>
    public static bool Dispatch(DomRealm dom, JsObject target, EventNative e)
    {
        // The activation behaviour of a click script made (DOM §2.9, steps 5.9–5.11 and 11): the engine carries out its own
        // trusted clicks' (UiEvents).
        Element activation = e is MouseEventNative && e.Type == "click" && !e.IsTrusted && target is PlatformObject { Native: Element clicked }
            ? FormSubmission.ActivationTarget(clicked, e.Bubbles) : null;
        if (activation == null)
            return DispatchNow(dom, target, e);
        FormControl toggled = FormControl.Of(activation) is { Kind: ControlKind.Checkbox or ControlKind.Radio } c && !Forms.IsDisabled(activation) ? c : null;
        bool was = toggled?.Checked ?? false;
        // A radio button's legacy-pre-activation remembers its group's checked button, which a canceled click checks again.
        Element previous = toggled?.Kind == ControlKind.Radio && !was ? CheckedInGroup(activation) : null;
        if (toggled != null)
            toggled.Checked = toggled.Kind == ControlKind.Checkbox ? !was : true;
        bool proceed = DispatchNow(dom, target, e);
        if (toggled != null)
        {
            if (!proceed)
            {
                toggled.Checked = was;
                if (previous != null && FormControl.Of(previous) is { Kind: ControlKind.Radio } other)
                    other.Checked = true;
            }
            else if (toggled.Checked != was && activation.IsConnected)
            {
                ControlState.Of(activation).DirtyChecked = true;
                UiEvents.FireInput(dom, activation);
                UiEvents.Fire(dom, activation, "change", bubbles: true);
            }
        }
        else if (proceed)
            FormSubmission.Activate(dom, activation, (Element)((PlatformObject)target).Native);
        return proceed;
    }

    /// <summary>The checked radio button of <paramref name="radio"/>'s group: its name, its form owner, its tree.</summary>
    private static Element CheckedInGroup(Element radio)
    {
        if (radio.GetAttribute(KnownAtoms.Name) is not { Length: > 0 } name)
            return null;
        Element owner = Forms.Owner(radio);
        var root = (ParentNode)Tree.Root(radio);
        for (Element r = SelectorQuery.Next(root, root); r != null; r = SelectorQuery.Next(r, root))
        {
            if (r != radio && r.Tag == KnownAtoms.Input && r.GetAttribute(KnownAtoms.Name) == name && FormControl.Of(r) is { Kind: ControlKind.Radio, Checked: true } && Forms.Owner(r) == owner)
                return r;
        }
        return null;
    }

    private static bool DispatchNow(DomRealm dom, JsObject target, EventNative e)
    {
        e.Dispatching = true;
        e.Target = target;
        Node origin = (target as PlatformObject)?.Native as Node;
        var path = new List<JsObject>();
        for (JsObject at = target; at != null; at = ParentOf(dom, at, e, origin))
            path.Add(at);
        e.Path = path;
        // Each entry's target, retargeted against it (DOM §4.8 "retarget"): a node in a shadow tree the entry is outside is seen as its host.
        var targets = new JsObject[path.Count];
        for (int i = 0; i < path.Count; i++)
            targets[i] = origin == null ? target : Host.WrapperOf(dom, Shadows.Retarget(origin, (path[i] as PlatformObject)?.Native as Node));
        JsValue previous = dom.CurrentEvent;
        try
        {
            for (int i = path.Count - 1; i >= 0; i--)
            {
                e.Target = targets[i];
                e.Phase = (ushort)(targets[i] == path[i] ? 2 : 1);
                Invoke(dom, path[i], e, capturing: true);
                if (e.StopPropagation)
                    break;
            }
            if (!e.StopPropagation)
            {
                for (int i = 0; i < path.Count; i++)
                {
                    e.Target = targets[i];
                    if (targets[i] == path[i])
                        e.Phase = 2;
                    else if (!e.Bubbles)
                        continue;
                    else
                        e.Phase = 3;
                    Invoke(dom, path[i], e, capturing: false);
                    if (e.StopPropagation)
                        break;
                }
            }
            e.Target = targets[^1];
        }
        finally
        {
            dom.CurrentEvent = previous;
            e.Phase = 0;
            e.CurrentTarget = null;
            e.Path = null;
            e.Dispatching = false;
            e.StopPropagation = e.StopImmediate = false;
        }
        return !e.Canceled;
    }

    private static void Invoke(DomRealm dom, JsObject at, EventNative e, bool capturing)
    {
        if (at is PlatformObject { Native: Element element } && element.AttributeCount > 0)
            EventHandlers.FromAttribute(dom, at, element, e.Type);
        else if (at == dom.Global)
            EventHandlers.FromBody(dom, at, e.Type);
        if (EventTargetData.Of(dom, at, make: false) is not { Listeners.Count: > 0 } data)
            return;
        e.CurrentTarget = at;
        Listener[] listeners = [.. data.Listeners];
        foreach (Listener listener in listeners)
        {
            if (listener.Removed || listener.Type != e.Type || listener.Capture != capturing || !listener.IsHandler && !DomRealm.MayCall(listener.Callback))
                continue;
            if (listener.Once)
                Remove(data, listener);
            if (listener.Passive)
                e.InPassiveListener = true;
            if (at == dom.Global)
                dom.CurrentEvent = new JsValue(e.Wrapper);
            // Web IDL's "call a user object's operation" prepares to run script in the callback's realm: a dispatch
            // from host code (a fetch's completion, the engine's notifications) may have none entered.
            Realm previous = Realm.CurrentOrNull;
            Realm.Current = !listener.IsHandler && listener.Callback is JsFunction { Realm: { } own } ? own : dom.Realm;
            try
            {
                if (listener.IsHandler)
                    EventHandlers.Call(dom, at, data, e);
                else
                    Call(listener.Callback, at, e);
            }
            catch (Exception ex)
            {
                dom.ReportException(ex);
            }
            finally
            {
                Realm.Current = previous;
            }
            e.InPassiveListener = false;
            if (e.StopImmediate)
                break;
        }
    }

    private static void Call(JsObject callback, JsObject at, EventNative e)
    {
        if (callback is JsFunction f)
        {
            f.Call1(new JsValue(at), new JsValue(e.Wrapper));
            return;
        }
        JsValue handle = callback.Get("handleEvent");
        if (handle.O is not JsFunction method)
            throw JsException.TypeError("The listener's handleEvent is not a function");
        method.Call1(new JsValue(callback), new JsValue(e.Wrapper));
    }
}

/// <summary>An <c>EventTarget</c> made by <c>new EventTarget()</c>.</summary>
public sealed class EventTargetNative : DomNative
{
}
