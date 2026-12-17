using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// <c>PerformanceObserver</c> (Performance Timeline §6) over the window's User Timing entries, marks and measures, the only
/// entry types kept (<c>supportedEntryTypes</c>): each observer's callback runs as a task with the entries queued since
/// its last one, as a <c>PerformanceObserverEntryList</c>; <c>buffered</c> delivers those already made.
/// </summary>
internal sealed class PerformanceObservers(Realm realm, EventLoop loop, Action<Exception> report)
{
    private sealed class Observer(JsFunction callback, JsObject wrapper)
    {
        public readonly JsFunction Callback = callback;
        public readonly JsObject Wrapper = wrapper;
        public readonly HashSet<string> Types = new HashSet<string>(StringComparer.Ordinal);
        public readonly List<JsObject> Buffer = new List<JsObject>();
        public bool Queued;
    }

    private static readonly string[] Supported = ["mark", "measure"];
    private readonly List<Observer> _observers = new List<Observer>();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsObject, Observer> _byWrapper = new System.Runtime.CompilerServices.ConditionalWeakTable<JsObject, Observer>();

    /// <summary>The <c>PerformanceObserver</c> constructor; <paramref name="entries"/> gives the entries made so far, for <c>buffered</c>.</summary>
    public NativeFunction Install(Func<List<JsObject>> entries)
    {
        var proto = realm.NewObject();
        var ctor = new NativeFunction(realm, "PerformanceObserver", 1,
            (_, _) => throw JsException.TypeError("Failed to construct 'PerformanceObserver': Please use the 'new' operator."),
            (args, newTarget) =>
            {
                if (Realm.Arg(args, 0).O is not JsFunction callback)
                    throw JsException.TypeError("Failed to construct 'PerformanceObserver': The callback provided as parameter 1 is not a function.");
                var wrapper = new JsObject(newTarget?.Get("prototype").O as JsObject ?? proto);
                _byWrapper.AddOrUpdate(wrapper, new Observer(callback, wrapper));
                return wrapper;
            });
        ctor.AddProperty("prototype", new JsValue(proto), PropertyFlags.None);
        proto.AddProperty("constructor", new JsValue(ctor), PropertyFlags.Hidden);
        JsArray supported = realm.NewArray();
        foreach (string type in Supported)
            supported.Push(new JsValue(type));
        ctor.AddProperty("supportedEntryTypes", new JsValue(supported), PropertyFlags.Configurable);
        realm.Method(proto, "observe", 0, (self, a) =>
        {
            Observer o = Of(self);
            JsObject options = Realm.Arg(a, 0).O as JsObject;
            JsValue list = options?.Get("entryTypes") ?? JsValue.Undefined, single = options?.Get("type") ?? JsValue.Undefined;
            if (list.O is JsArray types)
            {
                o.Types.Clear();
                for (uint i = 0; i < types.Length; i++)
                    o.Types.Add(Conversions.ToString(types.TryGetDense(i, out JsValue type) ? type : types.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            }
            else if (!single.IsUndefined)
            {
                string type = Conversions.ToString(single);
                o.Types.Add(type);
                if (options.Get("buffered") is { } buffered && Conversions.ToBoolean(buffered))
                {
                    foreach (JsObject entry in entries().Where(e => e.Get("entryType").O as string == type))
                        Queue(o, entry);
                }
            }
            else
                throw JsException.TypeError("Failed to execute 'observe' on 'PerformanceObserver': either 'entryTypes' or 'type' must be given.");
            if (!_observers.Contains(o))
                _observers.Add(o);
            return JsValue.Undefined;
        });
        realm.Method(proto, "disconnect", 0, (self, _) =>
        {
            Observer o = Of(self);
            _observers.Remove(o);
            o.Buffer.Clear();
            o.Types.Clear();
            return JsValue.Undefined;
        });
        realm.Method(proto, "takeRecords", 0, (self, _) =>
        {
            Observer o = Of(self);
            JsArray records = Array(o.Buffer);
            o.Buffer.Clear();
            return new JsValue(records);
        });
        return ctor;
    }

    private Observer Of(JsValue self)
        => self.O is JsObject o && _byWrapper.TryGetValue(o, out Observer observer) ? observer : throw JsException.TypeError("Illegal invocation");

    /// <summary>A new entry of <paramref name="type"/>: queued for each observer of its type.</summary>
    public void Deliver(JsObject entry, string type)
    {
        foreach (Observer o in _observers)
        {
            if (o.Types.Contains(type))
                Queue(o, entry);
        }
    }

    private void Queue(Observer o, JsObject entry)
    {
        o.Buffer.Add(entry);
        if (o.Queued)
            return;
        o.Queued = true;
        loop.Queue(() =>
        {
            o.Queued = false;
            if (o.Buffer.Count == 0)
                return;
            JsObject list = EntryList([.. o.Buffer]);
            o.Buffer.Clear();
            try
            {
                o.Callback.Call(new JsValue(o.Wrapper), [new JsValue(list), new JsValue(o.Wrapper)]);
            }
            catch (Exception e)
            {
                report(e);
            }
        });
    }

    private JsArray Array(IEnumerable<JsObject> entries)
    {
        JsArray array = realm.NewArray();
        foreach (JsObject e in entries)
            array.Push(new JsValue(e));
        return array;
    }

    private JsValue Filtered(List<JsObject> entries, string key, string value) => new JsValue(Array(entries.Where(e => e.Get(key).O as string == value)));

    /// <summary>A <c>PerformanceObserverEntryList</c> (§6.2) of <paramref name="entries"/>.</summary>
    private JsObject EntryList(List<JsObject> entries)
    {
        JsObject list = realm.NewObject();
        realm.Method(list, "getEntries", 0, (_, _) => new JsValue(Array(entries)));
        realm.Method(list, "getEntriesByType", 1, (_, a) => Filtered(entries, "entryType", Conversions.ToString(Realm.Arg(a, 0))));
        realm.Method(list, "getEntriesByName", 1, (_, a) => Filtered(entries, "name", Conversions.ToString(Realm.Arg(a, 0))));
        return list;
    }
}
