using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>%IteratorPrototype%, the array and string iterators (ECMA-262 §27.1, §23.1.5, §22.1.5), and the iteration
/// protocol's operations for built-ins and compiled <c>for-of</c>.</summary>
public static class IteratorBuiltins
{
    /// <summary>An array iterator's state: the array-like, the next index, and what it yields.</summary>
    sealed class ArrayIterator : JsObject
    {
        public JsObject Target;
        public uint Next;
        public int Kind;    // 0 keys, 1 values, 2 entries

        public ArrayIterator(Shape shape) : base(shape) { }
    }

    sealed class StringIterator : JsObject
    {
        public string Text;
        public int Next;

        public StringIterator(Shape shape) : base(shape) { }
    }

    internal static void Install(Realm r)
    {
        var iterProto = r.IteratorPrototype = r.NewObject();
        var self = new NativeFunction(r, "[Symbol.iterator]", 0, (t, _) => t);
        iterProto.AddProperty(JsSymbol.Iterator, new JsValue(self), PropertyFlags.Hidden);
        r.Getter(iterProto, JsSymbol.ToStringTag, static (_, _) => "Iterator", (t, a) =>
        {
            SetIgnoringPrototype(RequireObject(t, "set Iterator.prototype[Symbol.toStringTag]"), r.IteratorPrototype, JsSymbol.ToStringTag, Arg(a, 0));
            return JsValue.Undefined;
        });

        var arrayIter = r.ArrayIteratorPrototype = new JsObject(Shape.Root(iterProto, 0));
        r.ArrayIteratorNext = r.Method(arrayIter, "next", 0, (t, _) =>
        {
            if (t.O is not ArrayIterator it)
                throw JsException.TypeError("next method called on incompatible receiver");
            if (it.Target is null)
                return Result(r, JsValue.Undefined, true);
            // The index is read before the length, whose getter may itself advance this iterator (§23.1.5.2.1).
            uint i = it.Next;
            double length;
            if (it.Target is TypedArrayObject ta)
                length = ta.IsOutOfBounds ? throw JsException.TypeError("Cannot iterate a typed array whose buffer is detached or out of bounds") : ta.Length;
            else
                length = Operators.LengthOf(it.Target);
            if (i >= length)
            {
                it.Target = null;
                return Result(r, JsValue.Undefined, true);
            }
            it.Next = i + 1;
            return it.Kind switch
            {
                0 => Result(r, new JsValue((double)i), false),
                1 => Result(r, it.Target.Get(Conversions.IndexToString(i)), false),
                _ => Result(r, r.NewArray([new JsValue((double)i), it.Target.Get(Conversions.IndexToString(i))]), false),
            };
        });
        arrayIter.AddProperty(JsSymbol.ToStringTag, "Array Iterator", PropertyFlags.Configurable);

        var stringIter = r.StringIteratorPrototype = new JsObject(Shape.Root(iterProto, 0));
        r.Method(stringIter, "next", 0, (t, _) =>
        {
            if (t.O is not StringIterator it)
                throw JsException.TypeError("next method called on incompatible receiver");
            if (it.Text is null || it.Next >= it.Text.Length)
            {
                it.Text = null;
                return Result(r, JsValue.Undefined, true);
            }
            int start = it.Next;
            int len = char.IsHighSurrogate(it.Text[start]) && start + 1 < it.Text.Length && char.IsLowSurrogate(it.Text[start + 1]) ? 2 : 1;
            it.Next += len;
            return Result(r, Conversions.Substring(it.Text, start, len), false);
        });
        stringIter.AddProperty(JsSymbol.ToStringTag, "String Iterator", PropertyFlags.Configurable);
    }

    public static JsObject CreateArrayIterator(Realm r, JsObject target, int kind) =>
        new ArrayIterator(Shape.Root(r.ArrayIteratorPrototype, 0)) { Target = target, Kind = kind };

    public static JsObject CreateStringIterator(Realm r, string text) =>
        new StringIterator(Shape.Root(r.StringIteratorPrototype, 0)) { Text = text };

    /// <summary>CreateIteratorResultObject.</summary>
    public static JsValue Result(Realm r, JsValue value, bool done)
    {
        var o = r.NewObject();
        o.AddProperty("value", value, PropertyFlags.Default);
        o.AddProperty("done", done, PropertyFlags.Default);
        return o;
    }

    /// <summary>An iterator record: the iterator object and its <c>next</c> method.</summary>
    public sealed class Record
    {
        public JsObject Iterator;
        public JsValue NextMethod;
        public bool Done;
    }

    /// <summary>GetIterator(obj, sync).</summary>
    public static Record GetIterator(JsValue v)
    {
        var method = Operators.GetMethod(v, JsSymbol.Iterator)
            ?? throw JsException.TypeError($"{Conversions.ToDisplayString(v)} is not iterable");
        return GetIteratorFromMethod(v, method);
    }

    /// <summary>GetIteratorFromMethod: for callers that looked the method up themselves.</summary>
    public static Record GetIteratorFromMethod(JsValue v, JsFunction method)
    {
        var iterator = method.Call0(v);
        if (iterator.O is not JsObject o)
            throw JsException.TypeError("Result of the Symbol.iterator method is not an object");
        return new Record { Iterator = o, NextMethod = o.Get("next") };
    }

    /// <summary>IteratorStep and IteratorValue: false when done.</summary>
    public static bool Step(Record record, out JsValue value)
    {
        var result = Operators.Call(record.NextMethod, record.Iterator, default);
        if (result.O is not JsObject r)
            throw JsException.TypeError($"Iterator result {Conversions.ToDisplayString(result)} is not an object");
        if (Conversions.ToBoolean(r.Get("done")))
        {
            record.Done = true;
            value = JsValue.Undefined;
            return false;
        }
        value = r.Get("value");
        return true;
    }

    /// <summary>IteratorClose after an abrupt completion that is not a throw: <c>return</c> is called and must give an object.</summary>
    public static void Close(Record record)
    {
        var ret = Operators.GetMethod(record.Iterator, "return");
        if (ret is null)
            return;
        var result = ret.Call0(record.Iterator);
        if (!result.IsObject)
            throw JsException.TypeError("Iterator result is not an object");
    }

    /// <summary>IteratorClose after a throw: <c>return</c>'s own errors are dropped, the original one stands.</summary>
    public static void CloseAfterThrow(Record record)
    {
        try
        {
            var ret = Operators.GetMethod(record.Iterator, "return");
            ret?.Call0(record.Iterator);
        }
        catch (JsException)
        {
        }
    }

    /// <summary>Runs <paramref name="action"/> for each value of an iterable, closing the iterator if it throws.</summary>
    public static void ForEach(JsValue iterable, Action<JsValue> action)
    {
        var record = GetIterator(iterable);
        while (Step(record, out var value))
        {
            try
            {
                action(value);
            }
            catch (JsException)
            {
                CloseAfterThrow(record);
                throw;
            }
        }
    }
}
