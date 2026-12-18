using System.Diagnostics;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Url;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A message on its way (HTML §9.4.4): the serialized data, the ports transferred with it, the sender's origin.</summary>
public sealed record PortMessage(object Data, PortEnd[] Ports, string Origin);

/// <summary>
/// One end of an entangled pair of message ports (HTML §9.4.4): its port message queue, and whom it delivers to: a
/// <c>MessagePort</c>, a <c>Worker</c> or a worker's global, in the realm that holds it now. A transfer moves the end to
/// another realm, maybe on another thread.
/// </summary>
/// <remarks>Thread-safe: the two ends of a worker's pair live on two threads.</remarks>
public sealed class PortEnd
{
    private readonly Lock _gate = new Lock();
    private readonly Queue<PortMessage> _pending = new Queue<PortMessage>();
    private Action<PortMessage> _deliver;
    private bool _enabled;

    /// <summary>The entangled end; null once either is closed.</summary>
    public PortEnd Other { get; private set; }

    public bool Closed { get; private set; }

    /// <summary>A new entangled pair.</summary>
    public static (PortEnd, PortEnd) Pair()
    {
        var (a, b) = (new PortEnd(), new PortEnd());
        (a.Other, b.Other) = (b, a);
        return (a, b);
    }

    /// <summary>The end is held by <paramref name="target"/> in <paramref name="dom"/>: each message becomes a task there that fires <c>message</c> at it.</summary>
    public void Bind(DomRealm dom, JsObject target, bool enabled) => Bind(dom, () => target, enabled);

    /// <summary>As <see cref="Bind(DomRealm, JsObject, bool)"/>, the target read at each delivery (a constructor's object, wrapped after it returns).</summary>
    public void Bind(DomRealm dom, Func<JsObject> target, bool enabled)
    {
        var deliver = new Action<PortMessage>(m => dom.Host?.QueueTask(() => MessagePortImpl.Dispatch(dom, target(), m)));
        lock (_gate)
            _deliver = deliver;
        if (enabled)
            Enable();
    }

    /// <summary>The end is in transit (serialized in a message): it delivers nothing until bound again, its queue disabled.</summary>
    internal void Unbind()
    {
        lock (_gate)
            (_deliver, _enabled) = (null, false);
    }

    /// <summary>Enables the port message queue: what waits in it is delivered, in order.</summary>
    public void Enable()
    {
        lock (_gate)
        {
            _enabled = true;
            if (_deliver == null)
                return;
            while (_pending.TryDequeue(out PortMessage m))
                _deliver(m);
        }
    }

    /// <summary>Posts to the entangled end; dropped once disentangled.</summary>
    public void Post(PortMessage message) => Other?.Receive(message);

    private void Receive(PortMessage message)
    {
        lock (_gate)
        {
            if (Closed)
                return;
            if (_enabled && _deliver != null)
                _deliver(message);
            else
                _pending.Enqueue(message);
        }
    }

    /// <summary>Disentangles both ends (HTML §9.4.4's "disentangle"): nothing more is delivered either way.</summary>
    public void Close()
    {
        PortEnd other = Other;
        lock (_gate)
        {
            Closed = true;
            Other = null;
            _pending.Clear();
        }
        if (other != null)
            other.Other = null;
    }
}

/// <summary>A <c>MessageEvent</c> (HTML §9.4.3).</summary>
public sealed class MessageEventNative : EventNative
{
    public JsValue Data = JsValue.Null;
    public string MessageOrigin = "", LastEventId = "";
    public Union_WindowProxy_or_MessagePort_Nullable Source = new Union_WindowProxy_or_MessagePort_Nullable { Which = -1 };
    public MessagePortNative[] Ports = [];
}

public static class MessageEventImpl
{
    public static MessageEventNative Construct(DomRealm dom, string type, Dict_MessageEventInit init)
    {
        MessageEventNative e = EventImpl.Init(new MessageEventNative(), type, init);
        (e.Data, e.MessageOrigin, e.LastEventId, e.Source, e.Ports) = (init.Data, init.Origin, init.LastEventId, init.Source, init.Ports);
        return e;
    }

    public static JsValue get_data(DomRealm dom, MessageEventNative self) => self.Data;
    public static string get_origin(DomRealm dom, MessageEventNative self) => self.MessageOrigin;
    public static string get_lastEventId(DomRealm dom, MessageEventNative self) => self.LastEventId;
    public static Union_WindowProxy_or_MessagePort_Nullable get_source(DomRealm dom, MessageEventNative self) => self.Source;

    /// <summary>The ports, as a frozen array (Web IDL's FrozenArray: the same object each time).</summary>
    public static MessagePortNative[] get_ports(DomRealm dom, MessageEventNative self) => self.Ports;

    public static void initMessageEvent(DomRealm dom, MessageEventNative self, string type, bool bubbles, bool cancelable, JsValue data, string origin, string lastEventId, Union_WindowProxy_or_MessagePort_Nullable source, MessagePortNative[] ports)
    {
        if (self.Dispatching)
            return;
        self.Init(type, bubbles, cancelable);
        (self.Data, self.MessageOrigin, self.LastEventId, self.Source, self.Ports) = (data, origin, lastEventId, source, ports);
    }
}

/// <summary>A <c>MessageChannel</c> (HTML §9.4.3): two new entangled ports.</summary>
public sealed class MessageChannelNative : DomNative
{
    public MessagePortNative Port1, Port2;
}

public static class MessageChannelImpl
{
    public static MessageChannelNative Construct(DomRealm dom)
    {
        (PortEnd a, PortEnd b) = PortEnd.Pair();
        return new MessageChannelNative { Port1 = MessagePortImpl.Make(dom, a), Port2 = MessagePortImpl.Make(dom, b) };
    }

    public static MessagePortNative get_port1(DomRealm dom, MessageChannelNative self) => self.Port1;
    public static MessagePortNative get_port2(DomRealm dom, MessageChannelNative self) => self.Port2;
}

/// <summary>A <c>MessagePort</c> (HTML §9.4.4): a realm's hold on a <see cref="PortEnd"/>; detached once transferred.</summary>
public sealed class MessagePortNative : DomNative
{
    public PortEnd End;
    public bool Detached;
}

public static class MessagePortImpl
{
    internal static MessagePortNative Make(DomRealm dom, PortEnd end)
    {
        MessagePortNative port = Host.Make(dom, new MessagePortNative { End = end }, InterfaceIds.MessagePort);
        end.Bind(dom, port.Wrapper, enabled: false);
        return port;
    }

    public static void postMessage(DomRealm dom, MessagePortNative self, JsValue message, JsObject[] transfer)
        => postMessage(dom, self, message, new Dict_StructuredSerializeOptions { Transfer = transfer });

    /// <summary>postMessage (§9.4.4): transferring the port itself is a <c>DataCloneError</c>; to a disentangled port the message is lost.</summary>
    public static void postMessage(DomRealm dom, MessagePortNative self, JsValue message, Dict_StructuredSerializeOptions options)
    {
        foreach (JsObject o in options.Transfer)
        {
            if (o is PlatformObject { Native: MessagePortNative p } && p == self)
                throw DomError.DataClone(dom, "A MessagePort could not be transferred to itself.");
        }
        PortMessage m = Serialize(dom, message, options.Transfer);
        if (!self.Detached)
            self.End.Post(m);
    }

    /// <summary>The message as it travels: the data serialized with its transfers, from this realm's origin.</summary>
    internal static PortMessage Serialize(DomRealm dom, JsValue message, JsObject[] transfer)
    {
        object data = StructuredClone.SerializeWithTransfer(dom, message, transfer, out PortEnd[] ports);
        return new PortMessage(data, ports, OriginOf(dom));
    }

    internal static string OriginOf(DomRealm dom) => dom.Host?.Origin ?? ((dom.Host?.Url ?? dom.WindowUrl) is { } url ? WebUrl.Parse(url.AbsoluteUri)?.Origin ?? "null" : "null");

    public static void start(DomRealm dom, MessagePortNative self)
    {
        if (!self.Detached)
            self.End.Enable();
    }

    public static void close(DomRealm dom, MessagePortNative self)
    {
        if (!self.Detached)
            self.End.Close();
    }

    /// <summary>A message's task (§9.4.4's "message port post message steps"): deserialized here, then <c>message</c>, or <c>messageerror</c> when it cannot be.</summary>
    internal static void Dispatch(DomRealm dom, JsObject target, PortMessage m)
    {
        MessageEventNative e;
        try
        {
            JsValue data = StructuredClone.Deserialize(dom, m.Data, m.Ports, out MessagePortNative[] ports);
            e = EventImpl.Make(dom, new MessageEventNative(), InterfaceIds.MessageEvent, "message");
            (e.Data, e.Ports) = (data, ports);
        }
        catch (JsException)
        {
            e = EventImpl.Make(dom, new MessageEventNative(), InterfaceIds.MessageEvent, "messageerror");
        }
        // A worker's messages carry no origin (§10.2.4); a channel's neither (§9.4.4).
        EventTargetImpl.Dispatch(dom, target, e);
    }
}

public static partial class WindowImpl
{
    public static void postMessage(DomRealm dom, JsObject self, JsValue message, string targetOrigin, JsObject[] transfer)
        => postMessage(dom, self, message, new Dict_WindowPostMessageOptions { TargetOrigin = targetOrigin, Transfer = transfer });

    /// <summary>
    /// <c>window.postMessage</c> (HTML §9.3.3), <paramref name="dom"/> the target window's: from the incumbent (the realm
    /// whose script runs, <see cref="DomRealm.Of"/>), which is the event's <c>source</c> and gives its <c>origin</c>;
    /// <c>targetOrigin</c> "*", "/" (the sender's own) or a URL whose origin the target's document must have when the
    /// task runs, else the message is dropped.
    /// </summary>
    public static void postMessage(DomRealm dom, JsObject self, JsValue message, Dict_WindowPostMessageOptions options)
    {
        DomRealm sender = DomRealm.Of(Realm.CurrentOrNull) is { IsWorker: false } incumbent ? incumbent : dom;
        string origin = MessagePortImpl.OriginOf(sender);
        string target = options.TargetOrigin;
        if (target == "/")
            target = origin;
        else if (target != "*")
            target = WebUrl.Parse(target)?.Origin ?? throw DomError.Syntax(sender, $"Failed to execute 'postMessage' on 'Window': Invalid target origin '{target}'.");
        PortMessage m = MessagePortImpl.Serialize(sender, message, options.Transfer);
        JsObject source = sender.Global;
        dom.Host?.QueueTask(() =>
        {
            if (target != "*" && target != MessagePortImpl.OriginOf(dom))
                return;
            MessageEventNative e;
            try
            {
                JsValue data = StructuredClone.Deserialize(dom, m.Data, m.Ports, out MessagePortNative[] ports);
                e = EventImpl.Make(dom, new MessageEventNative(), InterfaceIds.MessageEvent, "message");
                (e.Data, e.Ports) = (data, ports);
            }
            catch (JsException)
            {
                e = EventImpl.Make(dom, new MessageEventNative(), InterfaceIds.MessageEvent, "messageerror");
            }
            e.MessageOrigin = m.Origin;
            e.Source = new Union_WindowProxy_or_MessagePort_Nullable { Which = 0, V0 = source };
            EventTargetImpl.Dispatch(dom, dom.Global, e);
        });
    }

    // ---- idle callbacks (Cooperative Scheduling of Background Tasks)

    /// <summary>The longest idle period (§5.3's 50 ms, which keeps the page responsive to input).</summary>
    private const double IdlePeriodMs = 50;

    /// <summary>
    /// requestIdleCallback (§5.1): the callback runs in the next idle period, a task queued behind the tasks waiting
    /// after the page's next frame; the callbacks asked for during a period wait for the next, so a callback that asks
    /// again runs once a frame, not once a task.
    /// </summary>
    public static uint requestIdleCallback(DomRealm dom, JsObject self, JsFunction callback, Dict_IdleRequestOptions options)
    {
        IdleCallbacks idle = dom.Idle ??= new IdleCallbacks();
        uint id = ++idle.LastId;
        idle.Pending.Add((id, callback));
        if (!idle.PeriodQueued)
        {
            idle.PeriodQueued = true;
            dom.Host?.QueueTaskAfterFrame(() => RunIdlePeriod(dom, idle));
        }
        return id;
    }

    public static void cancelIdleCallback(DomRealm dom, JsObject self, uint handle)
    {
        if (dom.Idle is { } idle)
            idle.Pending.RemoveAll(p => p.Id == handle);
    }

    /// <summary>"Start an idle period" and "invoke idle callbacks" (§5.4, §5.5): those pending at its start, while time remains.</summary>
    private static void RunIdlePeriod(DomRealm dom, IdleCallbacks idle)
    {
        idle.PeriodQueued = false;
        long deadline = Stopwatch.GetTimestamp() + (long)(IdlePeriodMs * Stopwatch.Frequency / 1000);
        List<(uint Id, JsFunction Callback)> run = [.. idle.Pending];
        idle.Pending.Clear();
        for (int i = 0; i < run.Count; i++)
        {
            if (Stopwatch.GetTimestamp() >= deadline)
            {
                idle.Pending.InsertRange(0, run[i..]);
                break;
            }
            IdleDeadlineNative d = Host.Make(dom, new IdleDeadlineNative { Deadline = deadline }, InterfaceIds.IdleDeadline);
            try
            {
                run[i].Callback.Call1(JsValue.Undefined, new JsValue(d.Wrapper));
            }
            catch (Exception e)
            {
                dom.ReportException(e);
            }
        }
        if (idle.Pending.Count > 0 && !idle.PeriodQueued)
        {
            idle.PeriodQueued = true;
            dom.Host?.QueueTaskAfterFrame(() => RunIdlePeriod(dom, idle));
        }
    }
}

/// <summary>A window's idle request callbacks (§4): the list waiting for an idle period and the last handle given.</summary>
public sealed class IdleCallbacks
{
    public readonly List<(uint Id, JsFunction Callback)> Pending = new List<(uint, JsFunction)>();
    public uint LastId;
    public bool PeriodQueued;
}

/// <summary>An <c>IdleDeadline</c> (§4.2): the end of the idle period, on <see cref="Stopwatch"/>'s clock.</summary>
public sealed class IdleDeadlineNative : DomNative
{
    public long Deadline;
    public bool DidTimeout;
}

public static class IdleDeadlineImpl
{
    public static double timeRemaining(DomRealm dom, IdleDeadlineNative self)
        => Math.Max(0, (self.Deadline - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency);

    public static bool get_didTimeout(DomRealm dom, IdleDeadlineNative self) => self.DidTimeout;
}
