using System.Runtime.InteropServices;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>DataView and DataView.prototype (ECMA-262 §25.3).</summary>
static class DataViewBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.DataViewPrototype = r.NewObject();
        r.Constructor("DataView", 1, proto,
            (_, _) => throw JsException.TypeError("Constructor DataView requires 'new'"),
            (a, nt) => Construct(r, Arg(a, 0), Arg(a, 1), Arg(a, 2), nt));
        r.Getter(proto, "buffer", (t, _) => Require(t, "buffer").Buffer);
        // 0 when out of bounds, as browsers answer (test262's align-detached-buffer-semantics-with-web-reality).
        r.Getter(proto, "byteLength", (t, _) => Require(t, "byteLength").ByteLength);
        r.Getter(proto, "byteOffset", (t, _) => Require(t, "byteOffset") is var view && view.IsOutOfBounds ? 0 : view.ByteOffset);
        foreach (var (name, kind) in (ReadOnlySpan<(string, TypedArrayKind)>)
            [("Int8", TypedArrayKind.Int8), ("Uint8", TypedArrayKind.Uint8), ("Int16", TypedArrayKind.Int16),
             ("Uint16", TypedArrayKind.Uint16), ("Int32", TypedArrayKind.Int32), ("Uint32", TypedArrayKind.Uint32),
             ("Float16", TypedArrayKind.Float16), ("Float32", TypedArrayKind.Float32), ("Float64", TypedArrayKind.Float64),
             ("BigInt64", TypedArrayKind.BigInt64), ("BigUint64", TypedArrayKind.BigUint64)])
        {
            string getName = "get" + name, setName = "set" + name;
            r.Method(proto, getName, 1, (t, a) => GetViewValue(t, Arg(a, 0), Arg(a, 1), kind, getName));
            r.Method(proto, setName, 2, (t, a) => SetViewValue(t, Arg(a, 0), Arg(a, 2), kind, Arg(a, 1), setName));
        }
        proto.AddProperty(JsSymbol.ToStringTag, "DataView", PropertyFlags.Configurable);
    }

    static DataViewObject Require(JsValue t, string method) =>
        t.O as DataViewObject ?? throw JsException.TypeError($"Method DataView.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    /// <summary>The DataView constructor (§25.3.2.1): the buffer's bounds are checked again after the prototype's look-up,
    /// which may run code that detaches or resizes it.</summary>
    static JsObject Construct(Realm r, JsValue bufferArg, JsValue byteOffset, JsValue byteLength, JsObject newTarget)
    {
        if (bufferArg.O is not ArrayBufferObject buffer)
            throw JsException.TypeError("First argument to DataView constructor must be an ArrayBuffer");
        double offset = Conversions.ToIndex(byteOffset);
        if (buffer.IsDetached)
            throw JsException.TypeError("Cannot construct a DataView on a detached ArrayBuffer");
        if (offset > buffer.ByteLength)
            throw JsException.RangeError($"Start offset {offset} is outside the bounds of the buffer");
        double viewByteLength = -1;
        if (byteLength.IsUndefined)
        {
            if (!buffer.IsResizable)
                viewByteLength = buffer.ByteLength - offset;
        }
        else
        {
            viewByteLength = Conversions.ToIndex(byteLength);
            if (offset + viewByteLength > buffer.ByteLength)
                throw JsException.RangeError($"Invalid DataView length {viewByteLength}");
        }
        var proto = PrototypeFrom(newTarget, r, static realm => realm.DataViewPrototype);
        if (buffer.IsDetached)
            throw JsException.TypeError("Cannot construct a DataView on a detached ArrayBuffer");
        if (offset > buffer.ByteLength || !byteLength.IsUndefined && offset + viewByteLength > buffer.ByteLength)
            throw JsException.RangeError($"Start offset {offset} is outside the bounds of the buffer");
        return new DataViewObject(Shape.Root(proto, 0)) { Buffer = buffer, ByteOffset = (int)offset, FixedByteLength = (int)viewByteLength };
    }

    /// <summary>GetViewValue (§25.3.1.5).</summary>
    static JsValue GetViewValue(JsValue t, JsValue requestIndex, JsValue littleEndian, TypedArrayKind kind, string method)
    {
        var view = Require(t, method);
        double index = Conversions.ToIndex(requestIndex);
        bool little = Conversions.ToBoolean(littleEndian);
        int at = ByteIndex(view, index, kind, method);
        int size = TypedArrayObject.SizeOf(kind);
        Span<byte> tmp = stackalloc byte[8];
        view.Buffer.Data.AsSpan(at, size).CopyTo(tmp);
        if (little != BitConverter.IsLittleEndian)
            tmp[..size].Reverse();
        return TypedArrayObject.Read(ref MemoryMarshal.GetReference(tmp), kind);
    }

    /// <summary>SetViewValue (§25.3.1.6).</summary>
    static JsValue SetViewValue(JsValue t, JsValue requestIndex, JsValue littleEndian, TypedArrayKind kind, JsValue value, string method)
    {
        var view = Require(t, method);
        double index = Conversions.ToIndex(requestIndex);
        var numeric = TypedArrayObject.Coerce(kind, value);
        bool little = Conversions.ToBoolean(littleEndian);
        int at = ByteIndex(view, index, kind, method);
        int size = TypedArrayObject.SizeOf(kind);
        Span<byte> tmp = stackalloc byte[8];
        TypedArrayObject.Write(ref MemoryMarshal.GetReference(tmp), kind, numeric);
        if (little != BitConverter.IsLittleEndian)
            tmp[..size].Reverse();
        tmp[..size].CopyTo(view.Buffer.Data.AsSpan(at));
        return JsValue.Undefined;
    }

    static int ByteIndex(DataViewObject view, double index, TypedArrayKind kind, string method)
    {
        if (view.IsOutOfBounds)
            throw JsException.TypeError($"DataView.prototype.{method}: the view's buffer is detached or out of bounds");
        if (index + TypedArrayObject.SizeOf(kind) > view.ByteLength)
            throw JsException.RangeError("Offset is outside the bounds of the DataView");
        return view.ByteOffset + (int)index;
    }
}
