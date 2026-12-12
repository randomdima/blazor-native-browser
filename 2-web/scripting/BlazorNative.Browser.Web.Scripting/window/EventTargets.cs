using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// WP1's stand-in for EventTarget on the window and the document (DOM §2.7, as far as the event loop needs it): listeners
/// by type with <c>once</c>, the <c>on…</c> handler property called after them, the window as the document's parent for
/// bubbling events, and <c>preventDefault</c>. WP2's bindings generated from Web IDL replace it with the DOM's events.
/// </summary>
internal sealed class EventTargets(Realm realm)
{
    private sealed record Listener(JsValue Callback, bool Capture, bool Once);

    private readonly Dictionary<(JsObject Target, string Type), List<Listener>> _listeners = new Dictionary<(JsObject, string), List<Listener>>();

    /// <summary>Gives <paramref name="target"/> <c>addEventListener</c>, <c>removeEventListener</c> and <c>dispatchEvent</c>.</summary>
    public void Install(JsObject target, JsObject parent = null)
    {
        realm.Method(target, "addEventListener", 2, (_, a) =>
        {
            JsValue callback = Realm.Arg(a, 1);
            if (callback.ObjectOrNull == null)
                return JsValue.Undefined;
            (bool capture, bool once) = Options(Realm.Arg(a, 2));
            var key = (target, Conversions.ToString(Realm.Arg(a, 0)));
            if (!_listeners.TryGetValue(key, out List<Listener> list))
                _listeners[key] = list = [];
            if (!list.Exists(l => SameValue(l.Callback, callback) && l.Capture == capture))
                list.Add(new Listener(callback, capture, once));
            return JsValue.Undefined;
        });
        realm.Method(target, "removeEventListener", 2, (_, a) =>
        {
            (bool capture, _) = Options(Realm.Arg(a, 2));
            JsValue callback = Realm.Arg(a, 1);
            if (_listeners.TryGetValue((target, Conversions.ToString(Realm.Arg(a, 0))), out List<Listener> list))
                list.RemoveAll(l => SameValue(l.Callback, callback) && l.Capture == capture);
            return JsValue.Undefined;
        });
        realm.Method(target, "dispatchEvent", 1, (_, a) =>
        {
            if (Realm.Arg(a, 0).ObjectOrNull is not JsObject e)
                throw JsException.TypeError("dispatchEvent: the argument is not an Event");
            return Dispatch(e, target, Conversions.ToBoolean(e.Get("bubbles")) ? parent : null);
        });
    }

    private static (bool Capture, bool Once) Options(JsValue options)
        => options.ObjectOrNull is JsObject o ? (Conversions.ToBoolean(o.Get("capture")), Conversions.ToBoolean(o.Get("once"))) : (Conversions.ToBoolean(options), false);

    private static bool SameValue(JsValue a, JsValue b) => ReferenceEquals(a.O, b.O);

    /// <summary>An event object as WP1 makes them: a plain object with <c>type</c>, the flags and the methods.</summary>
    public JsObject NewEvent(string type, bool bubbles = false, bool cancelable = false)
    {
        JsObject e = realm.NewObject();
        e.CreateDataProperty("type", type);
        e.CreateDataProperty("bubbles", bubbles);
        e.CreateDataProperty("cancelable", cancelable);
        e.CreateDataProperty("defaultPrevented", false);
        e.CreateDataProperty("isTrusted", true);
        e.CreateDataProperty("timeStamp", 0.0);
        realm.Method(e, "preventDefault", 0, (_, _) =>
        {
            if (Conversions.ToBoolean(e.Get("cancelable")))
                e.Set("defaultPrevented", true);
            return JsValue.Undefined;
        });
        realm.Method(e, "stopPropagation", 0, (_, _) =>
        {
            e.FastSet(StopKey, true);
            return JsValue.Undefined;
        });
        realm.Method(e, "stopImmediatePropagation", 0, (_, _) =>
        {
            e.FastSet(StopKey, true);
            e.FastSet(StopNowKey, true);
            return JsValue.Undefined;
        });
        return e;
    }

    private static readonly JsSymbol StopKey = new JsSymbol("stop propagation"), StopNowKey = new JsSymbol("stop immediate propagation");

    /// <summary>
    /// Dispatches <paramref name="e"/> at <paramref name="target"/>, then at <paramref name="parent"/> when it bubbles;
    /// a listener's exception is reported and the others still run; the <c>on…</c> properties too unless
    /// <paramref name="handlers"/> is false (the caller called one with its own arguments). Whether the default was not prevented.
    /// </summary>
    public bool Dispatch(JsObject e, JsObject target, JsObject parent, Action<Exception> report = null, bool handlers = true)
    {
        e.Set("target", target);
        JsObject[] path = parent == null ? [target] : [target, parent];
        foreach (JsObject at in path)
        {
            e.Set("currentTarget", at);
            string type = Conversions.ToString(e.Get("type"));
            if (_listeners.TryGetValue((at, type), out List<Listener> list))
            {
                foreach (Listener listener in list.ToArray())
                {
                    if (!list.Contains(listener))
                        continue;
                    if (listener.Once)
                        list.Remove(listener);
                    Invoke(listener.Callback, at, e, report);
                    if (e.HasOwnProperty(StopNowKey))
                        break;
                }
            }
            if (handlers && at.Get("on" + type) is { O: JsFunction handler })
                Invoke(new JsValue(handler), at, e, report);
            if (e.HasOwnProperty(StopKey))
                break;
        }
        e.Set("currentTarget", JsValue.Null);
        return !Conversions.ToBoolean(e.Get("defaultPrevented"));
    }

    private static void Invoke(JsValue callback, JsObject at, JsObject e, Action<Exception> report)
    {
        try
        {
            if (callback.O is JsFunction f)
                f.Call1(at, e);
            else if (callback.O is JsObject o && o.Get("handleEvent") is { O: JsFunction handle })
                handle.Call1(o, e);
        }
        catch (Exception ex) when (report != null)
        {
            report(ex);
        }
    }
}
