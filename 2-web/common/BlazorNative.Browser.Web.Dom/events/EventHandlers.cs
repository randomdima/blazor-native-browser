using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// Event handlers (HTML §8.1.8): the <c>on…</c> IDL attributes and content attributes. A handler is a listener of its
/// target, added the first time it is set, that calls whatever the handler is then. A content attribute's text is
/// compiled as a function of <c>event</c> (of <c>event, source, lineno, colno, error</c> for the window's
/// <c>onerror</c>) the first time the handler is read or its event reaches the element; it sees the global scope only,
/// not the element, its form and its document, which need <c>with</c> (JS7; Tech-Debt W11). On the body element, the
/// window's handlers that HTML forwards (<see cref="ForwardedToWindow"/>) are the window's, attribute and IDL attribute alike.
/// </summary>
public static class EventHandlers
{
    /// <summary>The event types that have an event handler attribute (GlobalEventHandlers and the rest), registered as the
    /// bindings install, each with its attribute's name, made once rather than at every dispatch.</summary>
    private static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.Ordinal);

    public static void Register(string type)
    {
        lock (Known)
            Known.TryAdd(type, "on" + type);
    }

    private static bool IsKnown(string type)
    {
        lock (Known)
            return Known.ContainsKey(type);
    }

    /// <summary>The content attribute of <paramref name="type"/>'s handler: <c>on</c> and the type.</summary>
    private static string AttributeName(string type)
    {
        lock (Known)
            return Known.TryGetValue(type, out string name) ? name : "on" + type;
    }

    /// <summary>
    /// The Window-reflecting body element event handler set and WindowEventHandlers (HTML §8.1.8.2): on the body element
    /// these are the window's handlers, and its content attributes set them.
    /// </summary>
    internal static bool ForwardedToWindow(string type) => type is "blur" or "error" or "focus" or "load" or "resize" or "scroll"
        or "afterprint" or "beforeprint" or "beforeunload" or "hashchange" or "languagechange" or "message" or "messageerror"
        or "offline" or "online" or "pagehide" or "pagereveal" or "pageshow" or "pageswap" or "popstate" or "rejectionhandled"
        or "storage" or "unhandledrejection" or "unload";

    /// <summary>The page's body element (HTML's "the body element": the root's first body child), when it has attributes.</summary>
    private static Element BodyWithAttributes(DomRealm dom)
    {
        for (Element e = dom.Host?.Document?.DocumentElement?.FirstElementChild; e != null; e = e.NextElementSibling)
        {
            if (e.Tag == KnownAtoms.Body)
                return e.AttributeCount > 0 ? e : null;
        }
        return null;
    }

    private static bool IsTheBody(DomRealm dom, Element element)
        => element.Tag == KnownAtoms.Body && dom.Host?.Document is { } document && element.Document == document && element.Parent == document.DocumentElement;

    /// <summary>The window's handler of a forwarded type, its body's content attribute read first.</summary>
    internal static void FromBody(DomRealm dom, JsObject window, string type)
    {
        if (ForwardedToWindow(type) && BodyWithAttributes(dom) is { } body)
            FromAttribute(dom, window, body, type);
    }

    public static JsValue Get(DomRealm dom, JsValue thisValue, string type)
    {
        JsObject target = Host.Target(dom, thisValue);
        if (target is PlatformObject { Native: Element body } && ForwardedToWindow(type) && IsTheBody(dom, body))
            target = dom.Global;
        if (target is PlatformObject { Native: Element element })
            FromAttribute(dom, target, element, type);
        else if (target == dom.Global)
            FromBody(dom, target, type);
        if (EventTargetData.Of(dom, target, make: false) is not { Handlers: { } handlers } || !handlers.TryGetValue(type, out EventHandler handler))
            return JsValue.Null;
        return Value(dom, target, type, handler) is { } value ? new JsValue(value) : JsValue.Null;
    }

    public static void Set(DomRealm dom, JsValue thisValue, string type, JsValue value)
    {
        JsObject target = Host.Target(dom, thisValue);
        if (target is PlatformObject { Native: Element body } && ForwardedToWindow(type) && IsTheBody(dom, body))
            target = dom.Global;
        EventTargetData data = EventTargetData.Of(dom, target, make: true);
        EventHandler handler = Handler(data, type, first: false);
        handler.Value = value.O as JsObject;
        handler.Source = null;
        handler.Compiled = true;
        handler.Seen = target is PlatformObject { Native: Element element } ? element.GetAttribute(AttributeName(type))
            : target == dom.Global && ForwardedToWindow(type) ? BodyWithAttributes(dom)?.GetAttribute(AttributeName(type)) : null;
        // Setting a port's onmessage starts it (HTML §9.4.4).
        if (type == "message" && handler.Value != null && target is PlatformObject { Native: MessagePortNative port })
            MessagePortImpl.start(dom, port);
    }

    /// <summary>
    /// The target's handler of <paramref name="type"/>, its listener added when it is made: last when script sets it, first
    /// when a content attribute is found, as one the parser made was set before any script ran.
    /// </summary>
    private static EventHandler Handler(EventTargetData data, string type, bool first)
    {
        data.Handlers ??= new Dictionary<string, EventHandler>(StringComparer.Ordinal);
        if (!data.Handlers.TryGetValue(type, out EventHandler handler))
        {
            data.Handlers[type] = handler = new EventHandler();
            data.Listeners.Insert(first ? 0 : data.Listeners.Count, new Listener { Type = type, IsHandler = true });
        }
        return handler;
    }

    /// <summary>The element's <c>on…</c> content attribute for <paramref name="type"/>, as its handler: set, changed or removed since last seen.</summary>
    internal static void FromAttribute(DomRealm dom, JsObject target, Element element, string type)
    {
        if (!IsKnown(type) || target != dom.Global && ForwardedToWindow(type) && IsTheBody(dom, element))
            return;
        string text = element.GetAttribute(AttributeName(type));
        EventTargetData data = EventTargetData.Of(dom, target, make: text != null);
        if (data == null)
            return;
        if (text == null)
        {
            if (data.Handlers != null && data.Handlers.TryGetValue(type, out EventHandler old) && old.Seen != null)
            {
                old.Seen = null;
                old.Source = null;
                old.Value = null;
            }
            return;
        }
        EventHandler handler = Handler(data, type, first: true);
        if (handler.Seen == text)
            return;
        handler.Seen = text;
        handler.Source = text;
        handler.Value = null;
        handler.Compiled = false;
    }

    private static JsObject Value(DomRealm dom, JsObject target, string type, EventHandler handler)
    {
        if (!handler.Compiled)
        {
            handler.Compiled = true;
            try
            {
                string[] parameters = target == dom.Global && type == "error" ? ["event", "source", "lineno", "colno", "error"] : ["event"];
                handler.Value = dom.Realm.DynamicFunction?.Invoke(dom.Realm, "function", parameters, handler.Source);
            }
            catch (Exception e)
            {
                dom.ReportException(e);
                handler.Value = null;
            }
        }
        return handler.Value;
    }

    /// <summary>The handler's listener at work (HTML §8.1.8.1, "the event handler processing algorithm").</summary>
    internal static void Call(DomRealm dom, JsObject at, EventTargetData data, EventNative e)
    {
        if (data.Handlers == null || !data.Handlers.TryGetValue(e.Type, out EventHandler handler) || Value(dom, at, e.Type, handler) is not JsFunction callback || !DomRealm.MayCall(callback))
            return;
        JsValue result;
        if (e is ErrorEventNative error && e.Type == "error" && at == dom.Global)
        {
            result = callback.Call(new JsValue(at), [error.Message, error.Filename, (double)error.Lineno, (double)error.Colno, error.Error]);
            if (result.O == JsValue.True.O)
                EventImpl.Cancel(e);
            return;
        }
        result = callback.Call1(new JsValue(at), new JsValue(e.Wrapper));
        // OnBeforeUnloadEventHandler (HTML §8.1.8.3): a non-null return value cancels, and is the event's return value.
        if (e is BeforeUnloadEventNative unload)
        {
            if (!result.IsNullish)
            {
                EventImpl.Cancel(e);
                if (unload.ReturnValue.Length == 0)
                    unload.ReturnValue = Conversions.ToString(result);
            }
            return;
        }
        if (result.O == JsValue.False.O)
            EventImpl.Cancel(e);
    }
}
