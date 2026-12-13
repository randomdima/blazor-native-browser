using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>ArrayBuffer and SharedArrayBuffer, their prototypes (ECMA-262 §25.1, §25.2).</summary>
static class ArrayBufferBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.ArrayBufferPrototype = r.NewObject();
        var ctor = r.ArrayBufferConstructor = r.Constructor("ArrayBuffer", 1, proto,
            (_, _) => throw JsException.TypeError("Constructor ArrayBuffer requires 'new'"),
            (a, nt) => Allocate(r, nt, Conversions.ToIndex(Arg(a, 0)), MaxByteLengthOption(Arg(a, 1)), shared: false));
        r.Method(ctor, "isView", 1, (_, a) => Arg(a, 0).O is ArrayBufferView);
        Collections.Species(r, ctor);
        r.Getter(proto, "byteLength", (t, _) => Unshared(t, "byteLength").ByteLength);
        r.Getter(proto, "detached", (t, _) => Unshared(t, "detached").IsDetached);
        r.Getter(proto, "maxByteLength", (t, _) => MaxByteLength(Unshared(t, "maxByteLength")));
        r.Getter(proto, "resizable", (t, _) => Unshared(t, "resizable").IsResizable);
        r.Method(proto, "resize", 1, (t, a) =>
        {
            if (t.O is not ArrayBufferObject { IsResizable: true, IsShared: false } b)
                throw Incompatible("ArrayBuffer.prototype.resize", t);
            double length = Conversions.ToIndex(Arg(a, 0));
            if (b.IsDetached)
                throw JsException.TypeError("Cannot resize a detached ArrayBuffer");
            if (length > b.MaxByteLength)
                throw JsException.RangeError("ArrayBuffer.prototype.resize: Invalid length parameter");
            b.Resize((int)length);
            return JsValue.Undefined;
        });
        r.Method(proto, "slice", 2, (t, a) => Slice(r, Unshared(t, "slice"), Arg(a, 0), Arg(a, 1), r.ArrayBufferConstructor));
        r.Method(proto, "transfer", 0, (t, a) => Transfer(r, Unshared(t, "transfer"), Arg(a, 0), preserveResizability: true));
        r.Method(proto, "transferToFixedLength", 0, (t, a) => Transfer(r, Unshared(t, "transferToFixedLength"), Arg(a, 0), preserveResizability: false));
        proto.AddProperty(JsSymbol.ToStringTag, "ArrayBuffer", PropertyFlags.Configurable);

        var sharedProto = r.SharedArrayBufferPrototype = r.NewObject();
        var sharedCtor = r.Constructor("SharedArrayBuffer", 1, sharedProto,
            (_, _) => throw JsException.TypeError("Constructor SharedArrayBuffer requires 'new'"),
            (a, nt) => Allocate(r, nt, Conversions.ToIndex(Arg(a, 0)), MaxByteLengthOption(Arg(a, 1)), shared: true));
        Collections.Species(r, sharedCtor);
        r.Getter(sharedProto, "byteLength", (t, _) => Shared(t, "byteLength").ByteLength);
        r.Getter(sharedProto, "growable", (t, _) => Shared(t, "growable").IsResizable);
        r.Getter(sharedProto, "maxByteLength", (t, _) => MaxByteLength(Shared(t, "maxByteLength")));
        r.Method(sharedProto, "grow", 1, (t, a) =>
        {
            if (t.O is not ArrayBufferObject { IsResizable: true, IsShared: true } b)
                throw Incompatible("SharedArrayBuffer.prototype.grow", t);
            double length = Conversions.ToIndex(Arg(a, 0));
            if (length > b.MaxByteLength || length < b.ByteLength)
                throw JsException.RangeError("SharedArrayBuffer.prototype.grow: Invalid length parameter");
            b.Resize((int)length);
            return JsValue.Undefined;
        });
        r.Method(sharedProto, "slice", 2, (t, a) => Slice(r, Shared(t, "slice"), Arg(a, 0), Arg(a, 1), sharedCtor));
        sharedProto.AddProperty(JsSymbol.ToStringTag, "SharedArrayBuffer", PropertyFlags.Configurable);
    }

    static JsException Incompatible(string method, JsValue t) =>
        JsException.TypeError($"Method {method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    static ArrayBufferObject Unshared(JsValue t, string name) =>
        t.O is ArrayBufferObject { IsShared: false } b ? b : throw Incompatible("ArrayBuffer.prototype." + name, t);

    static ArrayBufferObject Shared(JsValue t, string name) =>
        t.O is ArrayBufferObject { IsShared: true } b ? b : throw Incompatible("SharedArrayBuffer.prototype." + name, t);

    static double MaxByteLength(ArrayBufferObject b) => b.IsDetached ? 0 : b.IsResizable ? b.MaxByteLength : b.ByteLength;

    /// <summary>GetArrayBufferMaxByteLengthOption: -1 when absent.</summary>
    static double MaxByteLengthOption(JsValue options)
    {
        if (options.O is not JsObject o)
            return -1;
        var max = o.Get("maxByteLength");
        return max.IsUndefined ? -1 : Conversions.ToIndex(max);
    }

    /// <summary>AllocateArrayBuffer / AllocateSharedArrayBuffer: the object is made before its block, so a failing
    /// allocation comes after the prototype's look-up.</summary>
    static ArrayBufferObject Allocate(Realm r, JsObject newTarget, double byteLength, double maxByteLength, bool shared)
    {
        if (maxByteLength >= 0 && byteLength > maxByteLength)
            throw JsException.RangeError("byteLength exceeds maxByteLength");
        var proto = shared
            ? PrototypeFrom(newTarget, r, static realm => realm.SharedArrayBufferPrototype)
            : PrototypeFrom(newTarget, r, static realm => realm.ArrayBufferPrototype);
        if (shared)
        {
            if ((maxByteLength >= 0 ? maxByteLength : byteLength) > Array.MaxLength)
                throw JsException.RangeError("Array buffer allocation failed");
            try
            {
                return new ArrayBufferObject(Shape.Root(proto, 0), new SharedMemory((int)byteLength, maxByteLength >= 0 ? (int)maxByteLength : -1));
            }
            catch (OutOfMemoryException)
            {
                throw JsException.RangeError("Array buffer allocation failed");
            }
        }
        var block = ArrayBufferObject.NewBlock(byteLength);
        if (maxByteLength > Array.MaxLength)
            throw JsException.RangeError("Array buffer allocation failed");
        return new ArrayBufferObject(Shape.Root(proto, 0), block, (int)byteLength, maxByteLength >= 0 ? (int)maxByteLength : -1);
    }

    /// <summary>ArrayBuffer.prototype.slice and SharedArrayBuffer.prototype.slice (§25.1.6.7, §25.2.5.6).</summary>
    static JsValue Slice(Realm r, ArrayBufferObject o, JsValue start, JsValue end, JsFunction defaultConstructor)
    {
        if (o.IsDetached)
            throw JsException.TypeError("Cannot slice a detached ArrayBuffer");
        double length = o.ByteLength;
        double first = RelativeIndex(start, length, 0);
        double final = RelativeIndex(end, length, length);
        double newLength = Math.Max(final - first, 0);
        var ctor = Operators.SpeciesConstructor(o, defaultConstructor);
        var created = Operators.Construct(ctor, [new JsValue(newLength)]);
        if (created is not ArrayBufferObject result || result.IsShared != o.IsShared)
            throw JsException.TypeError("Species constructor did not return an " + (o.IsShared ? "SharedArrayBuffer" : "ArrayBuffer"));
        if (result.IsDetached)
            throw JsException.TypeError("Species constructor returned a detached ArrayBuffer");
        if (result == o || o.IsShared && result.Data == o.Data)
            throw JsException.TypeError("Species constructor returned the same buffer");
        if (result.ByteLength < newLength)
            throw JsException.TypeError("Species constructor returned a buffer that is too small");
        if (o.IsDetached)
            throw JsException.TypeError("Cannot slice a detached ArrayBuffer");
        int current = o.ByteLength;
        if (first < current)
            o.Data.AsSpan((int)first, (int)Math.Min(newLength, current - first)).CopyTo(result.Data);
        return result;
    }

    /// <summary>ArrayBufferCopyAndDetach (§25.1.3.3): the new buffer takes the old one's block when it is big enough.</summary>
    static JsValue Transfer(Realm r, ArrayBufferObject o, JsValue newLength, bool preserveResizability)
    {
        double length = newLength.IsUndefined ? o.ByteLength : Conversions.ToIndex(newLength);
        if (o.IsDetached)
            throw JsException.TypeError("Cannot transfer a detached ArrayBuffer");
        int max = preserveResizability && o.IsResizable ? o.MaxByteLength : -1;
        if (max >= 0 && length > max)
            throw JsException.RangeError("byteLength exceeds maxByteLength");
        if (length > Array.MaxLength)
            throw JsException.RangeError("Array buffer allocation failed");
        var block = o.TakeForTransfer((int)length);
        return new ArrayBufferObject(Shape.Root(r.ArrayBufferPrototype, 0), block, (int)length, max);
    }
}
