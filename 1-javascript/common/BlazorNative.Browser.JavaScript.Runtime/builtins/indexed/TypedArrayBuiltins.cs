using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>%TypedArray%, its prototype, and the twelve element types' constructors (ECMA-262 §23.2).</summary>
static partial class TypedArrayBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.TypedArrayPrototype = r.NewObject();
        var abstractCtor = new NativeFunction(r, "TypedArray", 0,
            static (_, _) => throw JsException.TypeError("Abstract class TypedArray not directly constructable"),
            static (_, _) => throw JsException.TypeError("Abstract class TypedArray not directly constructable"));
        r.TypedArrayConstructor = abstractCtor;
        abstractCtor.AddProperty("prototype", new JsValue(proto), PropertyFlags.None);
        proto.AddProperty("constructor", new JsValue(abstractCtor), PropertyFlags.Hidden);
        r.Method(abstractCtor, "from", 1, (t, a) => From(t, Arg(a, 0), Arg(a, 1), Arg(a, 2)));
        r.Method(abstractCtor, "of", 0, (t, a) =>
        {
            var target = CreateFromConstructor(t, [new JsValue(a.Length)], "TypedArray.of");
            for (int k = 0; k < a.Length; k++)
                target.SetIndex(k, a[k]);
            return target;
        });
        Collections.Species(r, abstractCtor);
        InstallPrototype(r, proto);

        for (int i = 0; i < TypedArrayObject.Names.Length; i++)
        {
            var kind = (TypedArrayKind)i;
            var kindProto = r.TypedArrayPrototypes[i] = new JsObject(Shape.Root(proto, 0));
            string name = TypedArrayObject.Names[i];
            var ctor = r.TypedArrayConstructors[i] = r.Constructor(name, 3, kindProto,
                (_, _) => throw JsException.TypeError($"Constructor {name} requires 'new'"),
                (a, nt) => Construct(r, kind, a, nt),
                abstractCtor);
            double size = TypedArrayObject.SizeOf(kind);
            ctor.AddProperty("BYTES_PER_ELEMENT", size, PropertyFlags.None);
            kindProto.AddProperty("BYTES_PER_ELEMENT", size, PropertyFlags.None);
        }
    }

    /// <summary>ValidateTypedArray: a typed array that is not out of bounds.</summary>
    internal static TypedArrayObject Validate(JsValue t, string method)
    {
        if (t.O is not TypedArrayObject ta)
            throw JsException.TypeError($"Method {method} called on incompatible receiver {Conversions.ToDisplayString(t)}");
        if (ta.IsOutOfBounds)
            throw JsException.TypeError($"{method}: the typed array's buffer is detached or out of bounds");
        return ta;
    }

    /// <summary>The typed array constructor (§23.2.5.1).</summary>
    static TypedArrayObject Construct(Realm r, TypedArrayKind kind, ReadOnlySpan<JsValue> a, JsObject newTarget)
    {
        var first = Arg(a, 0);
        if (first.O is not JsObject o)
        {
            double length = Conversions.ToIndex(first);
            var fresh = Allocate(r, kind, newTarget);
            AllocateBuffer(r, fresh, length);
            return fresh;
        }
        var ta = Allocate(r, kind, newTarget);
        switch (o)
        {
            case TypedArrayObject source:
                FromTypedArray(r, ta, source);
                break;
            case ArrayBufferObject buffer:
                FromBuffer(ta, buffer, Arg(a, 1), Arg(a, 2));
                break;
            default:
                if (Operators.GetMethod(first, JsSymbol.Iterator) is { } usingIterator)
                {
                    var values = new List<JsValue>();
                    var record = IteratorBuiltins.GetIteratorFromMethod(first, usingIterator);
                    while (IteratorBuiltins.Step(record, out var v))
                        values.Add(v);
                    AllocateBuffer(r, ta, values.Count);
                    for (int k = 0; k < values.Count; k++)
                        ta.SetIndex(k, values[k]);
                }
                else
                {
                    double length = Operators.LengthOf(o);
                    AllocateBuffer(r, ta, length);
                    for (double k = 0; k < length; k++)
                        ta.SetIndex(k, o.Get(Key(k)));
                }
                break;
        }
        return ta;
    }

    /// <summary>AllocateTypedArray without its buffer: the prototype comes from <paramref name="newTarget"/>.</summary>
    static TypedArrayObject Allocate(Realm r, TypedArrayKind kind, JsObject newTarget) =>
        new(Shape.Root(PrototypeFrom(newTarget, r, realm => realm.TypedArrayPrototypes[(int)kind]), 0), kind);

    /// <summary>AllocateTypedArrayBuffer.</summary>
    static void AllocateBuffer(Realm r, TypedArrayObject ta, double length)
    {
        double byteLength = length * ta.ElementSize;
        var block = ArrayBufferObject.NewBlock(byteLength);
        ta.Buffer = ArrayBufferObject.Create(r, block);
        ta.ByteOffset = 0;
        ta.FixedByteLength = block.Length;
    }

    /// <summary>InitializeTypedArrayFromTypedArray.</summary>
    static void FromTypedArray(Realm r, TypedArrayObject ta, TypedArrayObject source)
    {
        if (source.IsOutOfBounds)
            throw JsException.TypeError("Cannot construct a typed array from one whose buffer is detached or out of bounds");
        int length = source.Length;
        AllocateBuffer(r, ta, length);
        if (ta.IsBigInt != source.IsBigInt)
            throw JsException.TypeError($"Cannot mix BigInt and other types: {source.Name} to {ta.Name}");
        if (ta.Kind == source.Kind)
            source.Bytes.CopyTo(ta.Bytes);
        else
            for (int k = 0; k < length; k++)
                ta.WriteAt(k, TypedArrayObject.Coerce(ta.Kind, source.ReadAt(k)));
    }

    /// <summary>InitializeTypedArrayFromArrayBuffer.</summary>
    static void FromBuffer(TypedArrayObject ta, ArrayBufferObject buffer, JsValue byteOffset, JsValue length)
    {
        int size = ta.ElementSize;
        double offset = Conversions.ToIndex(byteOffset);
        if (offset % size != 0)
            throw JsException.RangeError($"start offset of {ta.Name} should be a multiple of {size}");
        double newLength = length.IsUndefined ? 0 : Conversions.ToIndex(length);
        if (buffer.IsDetached)
            throw JsException.TypeError("Cannot construct a typed array on a detached ArrayBuffer");
        int bufferLength = buffer.ByteLength;
        if (length.IsUndefined && buffer.IsResizable)
        {
            if (offset > bufferLength)
                throw JsException.RangeError($"Start offset {offset} is outside the bounds of the buffer");
            ta.FixedByteLength = -1;
        }
        else
        {
            double newByteLength;
            if (length.IsUndefined)
            {
                if (bufferLength % size != 0)
                    throw JsException.RangeError($"byte length of {ta.Name} should be a multiple of {size}");
                newByteLength = bufferLength - offset;
                if (newByteLength < 0)
                    throw JsException.RangeError($"Start offset {offset} is outside the bounds of the buffer");
            }
            else
            {
                newByteLength = newLength * size;
                if (offset + newByteLength > bufferLength)
                    throw JsException.RangeError($"Invalid typed array length: {newLength}");
            }
            ta.FixedByteLength = (int)newByteLength;
        }
        ta.Buffer = buffer;
        ta.ByteOffset = (int)offset;
    }

    /// <summary>TypedArrayCreateFromConstructor: the result must be a typed array in bounds, at least as long as a
    /// single length argument asks.</summary>
    static TypedArrayObject CreateFromConstructor(JsValue ctor, ReadOnlySpan<JsValue> args, string method)
    {
        if (!Operators.IsConstructor(ctor))
            throw JsException.TypeError($"{method}: {Conversions.ToDisplayString(ctor)} is not a constructor");
        var ta = Validate(Operators.Construct(ctor, args), method);
        if (args.Length == 1 && args[0].IsNumber && ta.Length < args[0].D)
            throw JsException.TypeError($"{method}: the constructor made a typed array shorter than {args[0].D}");
        return ta;
    }

    /// <summary>TypedArraySpeciesCreate.</summary>
    static TypedArrayObject SpeciesCreate(Realm r, TypedArrayObject exemplar, ReadOnlySpan<JsValue> args, string method)
    {
        var ctor = Operators.SpeciesConstructor(exemplar, r.TypedArrayConstructors[(int)exemplar.Kind]);
        var result = CreateFromConstructor(ctor, args, method);
        if (result.IsBigInt != exemplar.IsBigInt)
            throw JsException.TypeError($"{method}: cannot mix BigInt and other types");
        return result;
    }

    /// <summary>TypedArrayCreateSameType: the intrinsic constructor, so nothing observable runs.</summary>
    static TypedArrayObject CreateSameType(Realm r, TypedArrayObject exemplar, int length) =>
        TypedArrayObject.Create(r, exemplar.Kind, length);

    /// <summary>%TypedArray%.from (§23.2.2.1).</summary>
    static JsValue From(JsValue c, JsValue source, JsValue mapFn, JsValue thisArg)
    {
        if (!Operators.IsConstructor(c))
            throw JsException.TypeError($"TypedArray.from: {Conversions.ToDisplayString(c)} is not a constructor");
        JsFunction mapper = mapFn.IsUndefined ? null : RequireCallable(mapFn, "TypedArray.from");
        if (Operators.GetMethod(source, JsSymbol.Iterator) is { } usingIterator)
        {
            var values = new List<JsValue>();
            var record = IteratorBuiltins.GetIteratorFromMethod(source, usingIterator);
            while (IteratorBuiltins.Step(record, out var v))
                values.Add(v);
            var target = CreateFromConstructor(c, [new JsValue(values.Count)], "TypedArray.from");
            for (int k = 0; k < values.Count; k++)
                SetOrThrow(target, Conversions.IndexToString((uint)k), mapper is null ? values[k] : mapper.Call2(thisArg, values[k], k));
            return target;
        }
        var arrayLike = Conversions.ToObject(source);
        double length = Operators.LengthOf(arrayLike);
        var result = CreateFromConstructor(c, [new JsValue(length)], "TypedArray.from");
        for (double k = 0; k < length; k++)
        {
            var v = arrayLike.Get(Key(k));
            SetOrThrow(result, Key(k), mapper is null ? v : mapper.Call2(thisArg, v, k));
        }
        return result;
    }
}
