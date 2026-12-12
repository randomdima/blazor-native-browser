using System.Diagnostics;
using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>An event (DOM §2.2): its type, flags and where its dispatch is; the subclasses add what their interfaces read.</summary>
public class EventNative : DomNative
{
    public string Type = "";
    public JsObject Target, CurrentTarget, RelatedTarget;
    public ushort Phase;
    public bool Bubbles, Cancelable, Composed, IsTrusted;
    public bool StopPropagation, StopImmediate, Canceled, InPassiveListener, Initialized, Dispatching;
    public double TimeStamp = Stopwatch.GetElapsedTime(Origin).TotalMilliseconds;

    /// <summary>The path of the dispatch in progress, target first (no shadow trees, so no retargeting).</summary>
    public List<JsObject> Path;

    internal static readonly long Origin = Stopwatch.GetTimestamp();

    public void Init(string type, bool bubbles, bool cancelable)
    {
        Initialized = true;
        StopPropagation = StopImmediate = Canceled = false;
        IsTrusted = false;
        Target = null;
        Type = type;
        Bubbles = bubbles;
        Cancelable = cancelable;
    }
}

public sealed class CustomEventNative : EventNative
{
    public JsValue Detail = JsValue.Null;
}

public class UIEventNative : EventNative
{
    public JsObject View;
    public int Detail;
    public uint Which;
}

public class MouseEventNative : UIEventNative
{
    public double ScreenX, ScreenY, ClientX, ClientY;
    public bool CtrlKey, ShiftKey, AltKey, MetaKey;
    public short Button;
    public ushort Buttons;
}

public sealed class PointerEventNative : MouseEventNative
{
    public int PointerId;
    public double Width = 1, Height = 1, TangentialPressure, AltitudeAngle = Math.PI / 2, AzimuthAngle;
    public float Pressure;
    public int TiltX, TiltY, Twist;
    public string PointerType = "";
    public bool IsPrimary;
}

public sealed class WheelEventNative : MouseEventNative
{
    public double DeltaX, DeltaY, DeltaZ;
    public uint DeltaMode;
}

public sealed class KeyboardEventNative : UIEventNative
{
    public string Key = "", Code = "";
    public uint Location;
    public bool CtrlKey, ShiftKey, AltKey, MetaKey, Repeat, IsComposing;
    public uint CharCode, KeyCode;
}

public sealed class FocusEventNative : UIEventNative
{
}

public sealed class InputEventNative : UIEventNative
{
    public string Data;
    public bool IsComposing;
    public string InputType = "";
}

public sealed class ErrorEventNative : EventNative
{
    public string Message = "", Filename = "";
    public uint Lineno, Colno;
    public JsValue Error = JsValue.Undefined;
}

public sealed class PromiseRejectionEventNative : EventNative
{
    public JsObject Promise;
    public JsValue Reason = JsValue.Undefined;
}

public sealed class HashChangeEventNative : EventNative
{
    public string OldUrl = "", NewUrl = "";
}

public sealed class PopStateEventNative : EventNative
{
    public JsValue State = JsValue.Null;
    public bool HasUAVisualTransition;
}

public sealed class PageTransitionEventNative : EventNative
{
    public bool Persisted;
}

public sealed class BeforeUnloadEventNative : EventNative
{
    public string ReturnValue = "";
}

public sealed class SubmitEventNative : EventNative
{
    public JsObject Submitter;
}
