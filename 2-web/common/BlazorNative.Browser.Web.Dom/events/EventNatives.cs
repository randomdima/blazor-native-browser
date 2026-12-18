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

    /// <summary>The modifiers beyond Control, Shift, Alt and Meta an event was made with (EventModifierInit's <c>modifier…</c>), by name.</summary>
    public HashSet<string> OtherModifiers;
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
    public DataTransferNative DataTransfer;
}

public sealed class CompositionEventNative : UIEventNative
{
    public string Data = "";
}

/// <summary>An AnimationEvent or TransitionEvent: the name is the animation's or the transitioned property's.</summary>
public abstract class CssTimedEventNative : EventNative
{
    public string Name = "";
    public double ElapsedTime;
    public string PseudoElement = "";
}

public sealed class AnimationEventNative : CssTimedEventNative
{
}

public sealed class TransitionEventNative : CssTimedEventNative
{
}

public sealed class ClipboardEventNative : EventNative
{
    public DataTransferNative ClipboardData;
}

/// <summary>
/// A <c>DataTransfer</c> (HTML §6.11.3) as the clipboard events carry it: string items by format, in the order set;
/// <see cref="Writable"/> while a copy or cut event is dispatched (its drag data store's read/write mode), else read-only
/// once given to an event, as a paste's is.
/// </summary>
public sealed class DataTransferNative : DomNative
{
    public readonly List<(string Format, string Data)> Items = new List<(string Format, string Data)>();
    public string DropEffect = "none", EffectAllowed = "none";
    public bool Writable = true;
    internal DataTransferItemListNative ItemList;
}

/// <summary>A data transfer's <c>items</c> (HTML §6.11.4): a view of its store, an item object per format as long as it is there.</summary>
public sealed class DataTransferItemListNative : LegacyNative
{
    public DataTransferNative Owner;
    public DomRealm Dom;
    private readonly Dictionary<string, DataTransferItemNative> _items = new Dictionary<string, DataTransferItemNative>();

    public override bool HasIndexedProperties => true;
    public override int Length => Owner.Items.Count;

    public override bool TryGetIndexed(uint index, out JsValue value)
    {
        value = index < Owner.Items.Count ? new JsValue(Item(Owner.Items[(int)index].Format).Wrapper) : default;
        return index < Owner.Items.Count;
    }

    public DataTransferItemNative Item(string format)
    {
        if (!_items.TryGetValue(format, out DataTransferItemNative item))
            _items[format] = item = Host.Make(Dom, new DataTransferItemNative { Owner = Owner, Format = format }, InterfaceIds.DataTransferItem);
        return item;
    }
}

/// <summary>One string item of a data transfer's store (HTML §6.11.5), by its format; one whose format is gone reads as removed.</summary>
public sealed class DataTransferItemNative : DomNative
{
    public DataTransferNative Owner;
    public string Format;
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
