using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

[InlineArray(2)]
public struct Slots2
{
    JsValue element;
}

[InlineArray(4)]
public struct Slots4
{
    JsValue element;
}

[InlineArray(8)]
public struct Slots8
{
    JsValue element;
}

/// <summary>
/// Preset layouts (Browser-Plan §3.5, §4.1): plain objects with 2, 4, 8 or 16 inline slots, the size chosen per allocation
/// site. Each size derives from the one below, so inline slot <c>i</c> is at the same offset in all of them and is reached
/// through <see cref="Preset2"/> whatever the object's size; properties beyond the capacity go to
/// <see cref="JsObject.Overflow"/>.
/// </summary>
public static class PresetObjects
{
    public static readonly int[] Capacities = [0, 2, 4, 8, 16];

    public static int CapacityIndex(int capacity) => capacity switch { 0 => 0, 2 => 1, 4 => 2, 8 => 3, _ => 4 };

    /// <summary>The preset size for an expected property count.</summary>
    public static int CapacityFor(int properties) => properties switch { <= 2 => 2, <= 4 => 4, <= 8 => 8, _ => 16 };

    public static JsObject Create(Shape root) => root.InlineCapacity switch
    {
        0 => new JsObject(root),
        2 => new Preset2(root),
        4 => new Preset4(root),
        8 => new Preset8(root),
        _ => new Preset16(root),
    };

    static PresetObjects()
    {
        var probe = new Preset16(null);
        ref JsValue first = ref probe.A[0];
        if (Unsafe.ByteOffset(ref first, ref probe.B[0]) != 2 * Unsafe.SizeOf<JsValue>()
            || Unsafe.ByteOffset(ref first, ref probe.C[0]) != 4 * Unsafe.SizeOf<JsValue>()
            || Unsafe.ByteOffset(ref first, ref probe.D[0]) != 8 * Unsafe.SizeOf<JsValue>())
            throw new PlatformNotSupportedException("preset object slots are not contiguous on this runtime");
    }
}

public class Preset2 : JsObject
{
    internal Slots2 A;

    public Preset2(Shape shape) : base(shape) { }

    /// <summary>Inline slot <paramref name="i"/> of any preset object; the caller knows <c>i</c> is below its capacity.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref JsValue Inline(int i) => ref Unsafe.Add(ref A[0], i);
}

#pragma warning disable CS0649 // reached through Preset2.Inline, never by name
public class Preset4 : Preset2
{
    internal Slots2 B;
    public Preset4(Shape shape) : base(shape) { }
}

public class Preset8 : Preset4
{
    internal Slots4 C;
    public Preset8(Shape shape) : base(shape) { }
}

public sealed class Preset16 : Preset8
{
    internal Slots8 D;
    public Preset16(Shape shape) : base(shape) { }
}
#pragma warning restore CS0649
