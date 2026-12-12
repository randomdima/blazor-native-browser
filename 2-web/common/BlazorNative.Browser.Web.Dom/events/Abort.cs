using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>An <c>AbortSignal</c> (DOM §3.1): aborted with a reason, its algorithms run and <c>abort</c> fired once.</summary>
public sealed class AbortSignalNative : DomNative
{
    public bool Aborted;
    public JsValue Reason = JsValue.Undefined;

    /// <summary>The abort algorithms (removing listeners added with this signal, …).</summary>
    public readonly List<Action> OnAbort = new List<Action>();

    public void Abort(DomRealm dom, JsValue reason)
    {
        if (Aborted)
            return;
        Aborted = true;
        Reason = reason.IsUndefined ? new JsValue(DomError.Make(dom, "AbortError", "signal is aborted without reason").GetValue(dom.Realm)) : reason;
        foreach (Action algorithm in OnAbort.ToArray())
            algorithm();
        OnAbort.Clear();
        EventTargetImpl.Dispatch(dom, Wrapper, EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, "abort"));
    }
}

public sealed class AbortControllerNative : DomNative
{
    public AbortSignalNative Signal;
}

public static class AbortControllerImpl
{
    public static AbortControllerNative Construct(DomRealm dom) => new AbortControllerNative { Signal = Host.Make(dom, new AbortSignalNative(), InterfaceIds.AbortSignal) };

    public static AbortSignalNative get_signal(DomRealm dom, AbortControllerNative self) => self.Signal;

    public static void abort(DomRealm dom, AbortControllerNative self, JsValue reason) => self.Signal.Abort(dom, reason);
}

public static class AbortSignalImpl
{
    public static AbortSignalNative static_abort(DomRealm dom, JsValue reason)
    {
        AbortSignalNative signal = Host.Make(dom, new AbortSignalNative(), InterfaceIds.AbortSignal);
        signal.Abort(dom, reason);
        return signal;
    }

    public static bool get_aborted(DomRealm dom, AbortSignalNative self) => self.Aborted;

    public static JsValue get_reason(DomRealm dom, AbortSignalNative self) => self.Reason;

    public static void throwIfAborted(DomRealm dom, AbortSignalNative self)
    {
        if (self.Aborted)
            throw new JsException(self.Reason);
    }
}
