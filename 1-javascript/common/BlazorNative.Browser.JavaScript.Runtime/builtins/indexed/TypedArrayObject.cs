using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>A typed array's element type (ECMA-262 Table 71), in the table's order.</summary>
public enum TypedArrayKind : byte
{
    Int8, Uint8, Uint8Clamped, Int16, Uint16, Int32, Uint32, Float16, Float32, Float64, BigInt64, BigUint64,
}

/// <summary>
/// A TypedArray (ECMA-262 §10.4.5, §23.2): an integer-indexed exotic object over a range of an
/// <see cref="ArrayBufferObject"/>. Every canonical numeric string key is an element or absent, never an ordinary
/// property; elements are stored in the platform's byte order. Host code reads and writes the elements in place
/// through <see cref="ArrayBufferView.Bytes"/> or <see cref="AsSpan{T}"/>.
/// </summary>
public sealed class TypedArrayObject : ArrayBufferView
{
    public readonly TypedArrayKind Kind;
    public readonly int ElementSize;

    internal TypedArrayObject(Shape shape, TypedArrayKind kind) : base(shape)
    {
        Kind = kind;
        ElementSize = SizeOf(kind);
    }

    /// <summary>A new zeroed typed array of <paramref name="length"/> elements on a new ArrayBuffer of <paramref name="realm"/>.</summary>
    public static TypedArrayObject Create(Realm realm, TypedArrayKind kind, int length) =>
        Create(realm, kind, ArrayBufferObject.Create(realm, checked(length * SizeOf(kind))), 0, length);

    /// <summary>A typed array on <paramref name="buffer"/> from <paramref name="byteOffset"/>, <paramref name="length"/>
    /// elements long, or tracking the buffer's length when -1; the caller has checked the range and alignment.</summary>
    public static TypedArrayObject Create(Realm realm, TypedArrayKind kind, ArrayBufferObject buffer, int byteOffset, int length = -1) =>
        new(Shape.Root(realm.TypedArrayPrototypes[(int)kind], 0), kind)
        {
            Buffer = buffer,
            ByteOffset = byteOffset,
            FixedByteLength = length < 0 ? (buffer.IsResizable ? -1 : buffer.ByteLength - byteOffset) : length * SizeOf(kind),
        };

    public static int SizeOf(TypedArrayKind kind) => kind switch
    {
        TypedArrayKind.Int8 or TypedArrayKind.Uint8 or TypedArrayKind.Uint8Clamped => 1,
        TypedArrayKind.Int16 or TypedArrayKind.Uint16 or TypedArrayKind.Float16 => 2,
        TypedArrayKind.Int32 or TypedArrayKind.Uint32 or TypedArrayKind.Float32 => 4,
        _ => 8,
    };

    internal static readonly string[] Names =
        ["Int8Array", "Uint8Array", "Uint8ClampedArray", "Int16Array", "Uint16Array", "Int32Array", "Uint32Array",
         "Float16Array", "Float32Array", "Float64Array", "BigInt64Array", "BigUint64Array"];

    /// <summary>[[TypedArrayName]].</summary>
    public string Name => Names[(int)Kind];

    /// <summary>[[ContentType]] is BigInt.</summary>
    public bool IsBigInt => Kind >= TypedArrayKind.BigInt64;

    internal static bool IsBigIntKind(TypedArrayKind kind) => kind >= TypedArrayKind.BigInt64;

    /// <summary>TypedArrayLength: the elements the array covers now; 0 when out of bounds.</summary>
    public int Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var b = Buffer;
            if (b.IsDetached)
                return 0;
            int bufferLength = b.ByteLength;
            if (FixedByteLength >= 0)
                return ByteOffset + FixedByteLength > bufferLength ? 0 : FixedByteLength / ElementSize;
            return ByteOffset > bufferLength ? 0 : (bufferLength - ByteOffset) / ElementSize;
        }
    }

    public override int ByteLength => Length * ElementSize;

    /// <summary>The elements in place, as <typeparamref name="T"/> (whose size should be <see cref="ElementSize"/>); empty
    /// when out of bounds.</summary>
    public Span<T> AsSpan<T>() where T : unmanaged => MemoryMarshal.Cast<byte, T>(Bytes);

    /// <summary>IsTypedArrayFixedLength.</summary>
    internal bool IsFixedLength => FixedByteLength >= 0 && (!Buffer.IsResizable || Buffer.IsShared);

    /// <summary>IsValidIntegerIndex: the element's byte index in the buffer when <paramref name="index"/> names one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryIndex(double index, out int byteIndex)
    {
        int length = Length;
        if (index >= 0 && index < length && (int)index == index && !(index == 0 && double.IsNegative(index)))
        {
            byteIndex = ByteOffset + (int)index * ElementSize;
            return true;
        }
        byteIndex = 0;
        return false;
    }

    /// <summary>The element count of a fixed-length array on a fixed-length buffer, which only detaching changes; 0 for
    /// one whose length can change; -1 until first asked (the constructor sets the range after the object exists).</summary>
    int fastLength = -1;
    /// <summary>A Float64Array's <see cref="FastLength"/> once the slow path has read it, else 0: compiled code's inline
    /// element access tests only this.</summary>
    uint float64Length;

    int FastLength
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            int n = fastLength;
            if (n >= 0)
                return n;
            n = fastLength = FixedByteLength >= 0 && !Buffer.IsResizable ? FixedByteLength / ElementSize : 0;
            if (Kind == TypedArrayKind.Float64)
                float64Length = (uint)n;
            return n;
        }
    }

    /// <summary>An element of a fixed-length Float64Array on a live block, read inline by compiled code.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetFloat64(uint i, out double value)
    {
        if (i < float64Length && Buffer.Data is { } data)
        {
            value = Unsafe.ReadUnaligned<double>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(data), ByteOffset + (int)i * 8));
            return true;
        }
        value = 0;
        return false;
    }

    /// <summary>The store <see cref="TryGetFloat64"/> reads.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySetFloat64(uint i, double value)
    {
        if (i < float64Length && Buffer.Data is { } data)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(data), ByteOffset + (int)i * 8), value);
            return true;
        }
        return false;
    }

    /// <summary>Compiled code's element read by a number key (a canonical numeric index, −0 being element 0): an
    /// in-range index of a fixed-length array is read straight from the block.</summary>
    public JsValue GetElementFast(double key)
    {
        uint i = (uint)key;
        byte[] data = Buffer.Data;
        if (i == key && i < (uint)FastLength && data is not null)
        {
            // In range of a fixed-length view of a live block, which is at least as long as the view's end.
            ref byte p = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(data), ByteOffset + (int)i * ElementSize);
            return Kind == TypedArrayKind.Float64 ? Unsafe.ReadUnaligned<double>(ref p) : Read(ref p, Kind);
        }
        return GetIndex(key + 0.0);
    }

    /// <summary>Compiled code's element write by a number key: a Number stored straight into an in-range element of a
    /// fixed-length Number array; anything else converted first (TypedArraySetElement).</summary>
    public void SetElementFast(double key, JsValue value)
    {
        uint i = (uint)key;
        byte[] data = Buffer.Data;
        if (i == key && i < (uint)FastLength && data is not null && value.O is null && !IsBigInt)
        {
            ref byte p = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(data), ByteOffset + (int)i * ElementSize);
            if (Kind == TypedArrayKind.Float64)
                Unsafe.WriteUnaligned(ref p, value.D);
            else
                Write(ref p, Kind, value);
        }
        else
            SetIndex(key + 0.0, value);
    }

    /// <summary>TypedArrayGetElement: undefined when the index is not valid.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public JsValue GetIndex(double index) =>
        TryIndex(index, out int at) ? Read(ref Buffer.Data[at], Kind) : JsValue.Undefined;

    /// <summary>TypedArraySetElement: the value is converted first, then stored if the index is (still) valid.</summary>
    public void SetIndex(double index, JsValue value)
    {
        var numeric = Coerce(Kind, value);
        if (TryIndex(index, out int at))
            Write(ref Buffer.Data[at], Kind, numeric);
    }

    /// <summary>The element at a valid index, read without checks.</summary>
    internal JsValue ReadAt(int index) => Read(ref Buffer.Data[ByteOffset + index * ElementSize], Kind);

    /// <summary>Stores an already converted value at a valid index, without checks.</summary>
    internal void WriteAt(int index, JsValue numeric) => Write(ref Buffer.Data[ByteOffset + index * ElementSize], Kind, numeric);

    // ---- element encoding (NumericToRawBytes, RawBytesToNumeric) in the platform's byte order

    /// <summary>ToBigInt for a BigInt array, ToNumber for the rest: what <see cref="Write"/> takes.</summary>
    internal static JsValue Coerce(TypedArrayKind kind, JsValue v) =>
        IsBigIntKind(kind) ? new JsValue(Conversions.ToBigInt(v)) : v.O is null ? v : new JsValue(Conversions.ToNumberSlow(v));

    internal static JsValue Read(ref byte p, TypedArrayKind kind) => kind switch
    {
        TypedArrayKind.Int8 => (sbyte)p,
        TypedArrayKind.Uint8 or TypedArrayKind.Uint8Clamped => p,
        TypedArrayKind.Int16 => Unsafe.ReadUnaligned<short>(ref p),
        TypedArrayKind.Uint16 => Unsafe.ReadUnaligned<ushort>(ref p),
        TypedArrayKind.Int32 => Unsafe.ReadUnaligned<int>(ref p),
        TypedArrayKind.Uint32 => Unsafe.ReadUnaligned<uint>(ref p),
        TypedArrayKind.Float16 => (double)Unsafe.ReadUnaligned<Half>(ref p),
        TypedArrayKind.Float32 => Unsafe.ReadUnaligned<float>(ref p),
        TypedArrayKind.Float64 => Unsafe.ReadUnaligned<double>(ref p),
        TypedArrayKind.BigInt64 => JsBigInt.Of(Unsafe.ReadUnaligned<long>(ref p)),
        _ => JsBigInt.Of(Unsafe.ReadUnaligned<ulong>(ref p)),
    };

    /// <summary>Stores a value <see cref="Coerce"/> gave.</summary>
    internal static void Write(ref byte p, TypedArrayKind kind, JsValue numeric)
    {
        double d = numeric.D;
        switch (kind)
        {
            case TypedArrayKind.Int8:
            case TypedArrayKind.Uint8:
                p = (byte)Conversions.DoubleToInt32(d);
                break;
            case TypedArrayKind.Uint8Clamped:
                p = d > 0 ? d >= 255 ? (byte)255 : (byte)Math.Round(d, MidpointRounding.ToEven) : (byte)0;
                break;
            case TypedArrayKind.Int16:
            case TypedArrayKind.Uint16:
                Unsafe.WriteUnaligned(ref p, (ushort)Conversions.DoubleToInt32(d));
                break;
            case TypedArrayKind.Int32:
            case TypedArrayKind.Uint32:
                Unsafe.WriteUnaligned(ref p, Conversions.DoubleToInt32(d));
                break;
            case TypedArrayKind.Float16:
                Unsafe.WriteUnaligned(ref p, (Half)d);
                break;
            case TypedArrayKind.Float32:
                Unsafe.WriteUnaligned(ref p, (float)d);
                break;
            case TypedArrayKind.Float64:
                Unsafe.WriteUnaligned(ref p, d);
                break;
            default:
                Unsafe.WriteUnaligned(ref p, ((JsBigInt)numeric.O).ToUInt64());
                break;
        }
    }

    // ---- the integer-indexed exotic object's internal methods (§10.4.5)

    public override bool HasOrdinaryKeys => false;

    public override bool IsExoticKey(object key) => Conversions.TryCanonicalNumericIndex(key, out _);

    public override bool TryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags)
    {
        if (Conversions.TryCanonicalNumericIndex(key, out double index))
        {
            flags = PropertyFlags.Default;
            if (TryIndex(index, out int at))
            {
                value = Read(ref Buffer.Data[at], Kind);
                return true;
            }
            value = default;
            return false;
        }
        return OrdinaryTryGetOwnSlot(key, out value, out flags);
    }

    public override bool HasProperty(object key) =>
        Conversions.TryCanonicalNumericIndex(key, out double index) ? TryIndex(index, out _) : base.HasProperty(key);

    public override bool DefineOwnProperty(object key, in PropertyDescriptor desc)
    {
        if (!Conversions.TryCanonicalNumericIndex(key, out double index))
            return OrdinaryDefineOwnProperty(key, desc);
        if (!TryIndex(index, out _)
            || desc.Has(PropertyDescriptor.Fields.Configurable) && !desc.Configurable
            || desc.Has(PropertyDescriptor.Fields.Enumerable) && !desc.Enumerable
            || desc.IsAccessor
            || desc.Has(PropertyDescriptor.Fields.Writable) && !desc.Writable)
            return false;
        if (desc.Has(PropertyDescriptor.Fields.Value))
            SetIndex(index, desc.Value);
        return true;
    }

    public override JsValue Get(object key, JsValue receiver) =>
        Conversions.TryCanonicalNumericIndex(key, out double index) ? GetIndex(index) : base.Get(key, receiver);

    public override bool Set(object key, JsValue value, JsValue receiver)
    {
        if (Conversions.TryCanonicalNumericIndex(key, out double index))
        {
            if (receiver.O == this)
            {
                SetIndex(index, value);
                return true;
            }
            if (!TryIndex(index, out _))
                return true;
        }
        return base.Set(key, value, receiver);
    }

    public override bool Delete(object key) =>
        Conversions.TryCanonicalNumericIndex(key, out double index) ? !TryIndex(index, out _) : OrdinaryDelete(key);

    public override bool PreventExtensions() => IsFixedLength && base.PreventExtensions();

    protected override void AddIndexKeys(List<uint> indices)
    {
        int n = Length;
        for (int i = 0; i < n; i++)
            indices.Add((uint)i);
    }
}
