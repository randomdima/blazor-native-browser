using System.Runtime.CompilerServices;
using System.Text;
using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>How an integer type's conversion treats values out of its range (Web IDL §3.2.4: [EnforceRange], [Clamp], or modulo).</summary>
public enum IntegerMode
{
    Modulo,
    EnforceRange,
    Clamp,
}

/// <summary>Web IDL's conversions between JavaScript values and IDL types (§3.2), as the generated bindings call them.</summary>
public static class Idl
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Arg(ReadOnlySpan<JsValue> args, int i) => i < args.Length ? args[i] : JsValue.Undefined;

    /// <summary>DOMString: ToString, a symbol a TypeError.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string ToDomString(JsValue v) => v.O as string ?? Slow(v);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Slow(JsValue v) => v.O is JsSymbol ? throw JsException.TypeError("Cannot convert a Symbol value to a string") : Conversions.ToString(v);

    /// <summary>[LegacyNullToEmptyString] DOMString.</summary>
    public static string ToStringNullEmpty(JsValue v) => v.IsNull ? "" : ToDomString(v);

    /// <summary>USVString: lone surrogates become U+FFFD.</summary>
    public static string ToUsvString(JsValue v)
    {
        string s = ToDomString(v);
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsSurrogate(s[i]))
                return Scalar(s);
        }
        return s;
    }

    private static string Scalar(string s)
    {
        var text = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                text.Append(c).Append(s[++i]);
                continue;
            }
            text.Append(char.IsSurrogate(c) ? '�' : c);
        }
        return text.ToString();
    }

    /// <summary>An integer type (§3.2.4–3.2.10): ToNumber, then [EnforceRange], [Clamp], or modulo 2^bits into the range.</summary>
    public static double ToInteger(JsValue v, double min, double max, int bits, bool signed, IntegerMode mode = IntegerMode.Modulo)
    {
        double x = Conversions.ToNumber(v);
        switch (mode)
        {
            case IntegerMode.EnforceRange:
                if (double.IsNaN(x) || double.IsInfinity(x))
                    throw JsException.TypeError("Value is not a finite number");
                x = Math.Truncate(x);
                if (x < min || x > max)
                    throw JsException.TypeError($"Value is outside the '{(signed ? "" : "unsigned ")}{bits}-bit' value range");
                return x + 0.0;
            case IntegerMode.Clamp:
                if (double.IsNaN(x))
                    return 0;
                x = Math.Clamp(x, min, max);
                return Math.Round(x, MidpointRounding.ToEven) + 0.0;
        }
        if (double.IsNaN(x) || double.IsInfinity(x))
            return 0;
        x = Math.Truncate(x);
        if (bits == 64)
            return x is >= -9007199254740991 and <= 9007199254740991 ? x + 0.0 : 0;
        double size = Math.Pow(2, bits);
        x %= size;
        if (x < 0)
            x += size;
        if (signed && x >= size / 2)
            x -= size;
        return x + 0.0;
    }

    /// <summary>double and float: a non-finite number is a TypeError.</summary>
    public static double ToRestrictedDouble(JsValue v, string where)
    {
        double x = Conversions.ToNumber(v);
        return double.IsFinite(x) ? x : throw JsException.TypeError($"{where}: the provided double value is non-finite.");
    }

    public static JsObject ToObject(JsValue v, string where) => v.O as JsObject ?? throw JsException.TypeError($"{where} is not an object.");

    /// <summary>A callback function.</summary>
    public static JsFunction ToCallback(JsValue v, string where) => v.O as JsFunction ?? throw JsException.TypeError($"{where} is not a function.");

    /// <summary>[LegacyTreatNonObjectAsNull] callbacks (event handlers): any object is kept, anything else is null.</summary>
    public static JsObject ToHandler(JsValue v) => v.O as JsObject;

    /// <summary>A callback interface (an <c>EventListener</c>, a <c>NodeFilter</c>): any object.</summary>
    public static JsObject ToCallbackInterface(JsValue v, string where) => v.O as JsObject ?? throw JsException.TypeError($"{where} is not an object.");

    /// <summary>sequence&lt;T&gt; (§3.2.26): the iterable's values converted in turn.</summary>
    public static T[] ToSequence<T>(DomRealm dom, JsValue v, Func<DomRealm, JsValue, T> convert, string where)
    {
        if (v.O is not JsObject)
            throw JsException.TypeError($"{where} is not iterable.");
        var list = new List<T>();
        if (v.O is JsArray array && !array.IsSparse && dom.Realm.ArrayIteratorNext != null)
        {
            for (uint i = 0; i < array.Length; i++)
                list.Add(convert(dom, array.TryGetDense(i, out JsValue item) ? item : array.Get(Conversions.IndexToString(i))));
            return [.. list];
        }
        IteratorBuiltins.Record record = IteratorBuiltins.GetIterator(v);
        while (IteratorBuiltins.Step(record, out JsValue item))
            list.Add(convert(dom, item));
        return [.. list];
    }

    /// <summary>Whether <paramref name="v"/> is the buffer type <paramref name="name"/> (Web IDL §3.2.29–§3.2.31): a typed array of that kind, an (unshared or shared) ArrayBuffer, a view or a buffer source.</summary>
    public static bool IsBuffer(JsValue v, string name) => v.O switch
    {
        ArrayBufferObject b => name switch
        {
            "ArrayBuffer" or "BufferSource" => !b.IsShared,
            "SharedArrayBuffer" => b.IsShared,
            "AllowSharedBufferSource" => true,
            _ => false,
        },
        TypedArrayObject t => name is "ArrayBufferView" or "BufferSource" or "AllowSharedBufferSource" || t.Name == name,
        DataViewObject => name is "DataView" or "ArrayBufferView" or "BufferSource" or "AllowSharedBufferSource",
        _ => false,
    };

    /// <summary>A buffer type's value, else a TypeError.</summary>
    public static T ToBuffer<T>(JsValue v, string name, string where) where T : JsObject
        => IsBuffer(v, name) ? (T)v.O : throw JsException.TypeError($"{where} is not of type '{name}'.");

    /// <summary>The bytes a buffer source covers now, copied (Web IDL §3.2.31 "get a copy of the buffer source").</summary>
    public static byte[] CopyOf(JsObject source) => source switch
    {
        ArrayBufferObject b => b.Bytes.ToArray(),
        ArrayBufferView view => view.Bytes.ToArray(),
        _ => [],
    };

    /// <summary>Whether an object's @@iterator is callable: a union's sequence rather than its record (Web IDL §3.2.24).</summary>
    public static bool IsIterable(JsValue v) => v.O is JsObject o && o.Get(JsSymbol.Iterator).O is JsFunction;

    /// <summary>record&lt;K, V&gt; (§3.2.25): the object's own enumerable string keys and their values, converted, in order.</summary>
    public static KeyValuePair<string, T>[] ToRecord<T>(DomRealm dom, JsValue v, Func<DomRealm, JsValue, string> key, Func<DomRealm, JsValue, T> convert, string where)
    {
        if (v.O is not JsObject o)
            throw JsException.TypeError($"{where} is not an object.");
        var list = new List<KeyValuePair<string, T>>();
        foreach (object k in o.OwnPropertyKeys())
        {
            if (k is not string name || !o.TryGetOwnSlot(name, out _, out PropertyFlags flags) || (flags & PropertyFlags.Enumerable) == 0)
                continue;
            string typed = key(dom, new JsValue(name));
            T value = convert(dom, o.Get(name));
            int at = list.FindIndex(p => p.Key == typed);
            if (at >= 0)
                list[at] = new KeyValuePair<string, T>(typed, value);
            else
                list.Add(new KeyValuePair<string, T>(typed, value));
        }
        return [.. list];
    }

    /// <summary>A promise rejected with the exception's value: what a promise-returning operation gives instead of throwing.</summary>
    public static JsValue Rejected(DomRealm dom, JsException e)
    {
        PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
        capability.Reject(e.GetValue(dom.Realm));
        return new JsValue(capability.Promise);
    }

    public static JsValue FromRecord<T>(DomRealm dom, KeyValuePair<string, T>[] items, Func<DomRealm, T, JsValue> convert)
    {
        JsObject o = dom.Realm.NewObject();
        foreach ((string key, T value) in items)
            o.CreateDataProperty(key, convert(dom, value));
        return new JsValue(o);
    }

    public static JsValue FromSequence<T>(DomRealm dom, T[] items, Func<DomRealm, T, JsValue> convert)
    {
        var values = new JsValue[items.Length];
        for (int i = 0; i < items.Length; i++)
            values[i] = convert(dom, items[i]);
        return new JsValue(dom.Realm.NewArray(values));
    }

    public static JsValue FromString(string s) => s == null ? JsValue.Null : new JsValue((object)s);

    public static JsValue FromObject(JsObject o) => o == null ? JsValue.Null : new JsValue(o);
}
