using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// A JavaScript value in 16 bytes (Browser-Plan §4.1): a number when <see cref="O"/> is null, its value in <see cref="D"/>;
/// otherwise <see cref="O"/> is a <see cref="Tag"/> (undefined, null, true, false and the runtime's internal markers), a
/// <see cref="string"/>, a <see cref="JsSymbol"/> or a <see cref="JsObject"/>. Numbers never allocate.
/// </summary>
public readonly struct JsValue
{
    public readonly double D;
    public readonly object O;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public JsValue(double d) { D = d; O = null; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public JsValue(object o) { D = 0; O = o; }

    public static readonly JsValue Undefined = new(Tag.Undefined);
    public static readonly JsValue Null = new(Tag.Null);
    public static readonly JsValue True = new(Tag.True);
    public static readonly JsValue False = new(Tag.False);
    /// <summary>A lexical binding before its declaration runs (the temporal dead zone); never seen by script.</summary>
    public static readonly JsValue Uninitialized = new(Tag.Uninitialized);
    /// <summary>A hole in an array's dense storage; never seen by script.</summary>
    public static readonly JsValue Hole = new(Tag.Hole);
    public static readonly JsValue NaN = new(double.NaN);
    public static readonly JsValue Zero = new(0.0);
    public static readonly JsValue EmptyString = new("");

    public bool IsNumber { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => O is null; }
    public bool IsUndefined { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => ReferenceEquals(O, Tag.Undefined); }
    public bool IsNull { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => ReferenceEquals(O, Tag.Null); }
    public bool IsNullish { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => ReferenceEquals(O, Tag.Undefined) || ReferenceEquals(O, Tag.Null); }
    public bool IsBoolean => ReferenceEquals(O, Tag.True) || ReferenceEquals(O, Tag.False);
    public bool IsString { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => O is string; }
    public bool IsSymbol => O is JsSymbol;
    public bool IsObject { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => O is JsObject; }
    public bool IsUninitialized => ReferenceEquals(O, Tag.Uninitialized);
    public bool IsHole => ReferenceEquals(O, Tag.Hole);

    public JsObject AsObject { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => O as JsObject; }

    /// <summary>
    /// The object, or null: the same as <see cref="AsObject"/>, by exclusion. A value's other references are strings,
    /// <see cref="Tag"/>s, <see cref="JsSymbol"/>s and (in environments only) <see cref="PrivateName"/>s, all sealed, so
    /// each test is a method-table compare; a cast to the unsealed <see cref="JsObject"/> calls a runtime helper.
    /// </summary>
    public JsObject ObjectOrNull
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            object o = O;
            return o is null || o is string || o is Tag || o is JsSymbol || o is PrivateName ? null : Unsafe.As<JsObject>(o);
        }
    }
    public string AsString => O as string;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue FromBool(bool b) => b ? True : False;

    public static implicit operator JsValue(double d) => new(d);
    public static implicit operator JsValue(string s) => new(s);
    public static implicit operator JsValue(JsObject o) => new((object)o);
    public static implicit operator JsValue(bool b) => b ? True : False;

    public override string ToString() => Conversions.ToDisplayString(this);
}

/// <summary>The singletons a <see cref="JsValue"/> holds for the values that are neither numbers, strings, symbols nor objects.</summary>
public sealed class Tag
{
    public static readonly Tag Undefined = new("undefined");
    public static readonly Tag Null = new("null");
    public static readonly Tag True = new("true");
    public static readonly Tag False = new("false");
    public static readonly Tag Uninitialized = new("<uninitialized>");
    public static readonly Tag Hole = new("<hole>");

    public readonly string Name;

    Tag(string name) => Name = name;

    public override string ToString() => Name;
}

/// <summary>A Symbol value. Well-known symbols are shared by every realm, as the spec requires.</summary>
public sealed class JsSymbol
{
    /// <summary>The description, or null for <c>Symbol()</c>.</summary>
    public readonly string Description;
    /// <summary>The key of a registered symbol (<c>Symbol.for</c>), else null.</summary>
    public readonly string RegistryKey;

    public JsSymbol(string description, string registryKey = null)
    {
        Description = description;
        RegistryKey = registryKey;
    }

    public static readonly JsSymbol Iterator = new("Symbol.iterator");
    public static readonly JsSymbol AsyncIterator = new("Symbol.asyncIterator");
    public static readonly JsSymbol HasInstance = new("Symbol.hasInstance");
    public static readonly JsSymbol ToPrimitive = new("Symbol.toPrimitive");
    public static readonly JsSymbol ToStringTag = new("Symbol.toStringTag");
    public static readonly JsSymbol Unscopables = new("Symbol.unscopables");
    public static readonly JsSymbol Species = new("Symbol.species");
    public static readonly JsSymbol IsConcatSpreadable = new("Symbol.isConcatSpreadable");
    public static readonly JsSymbol Match = new("Symbol.match");
    public static readonly JsSymbol MatchAll = new("Symbol.matchAll");
    public static readonly JsSymbol Replace = new("Symbol.replace");
    public static readonly JsSymbol Search = new("Symbol.search");
    public static readonly JsSymbol Split = new("Symbol.split");
    public static readonly JsSymbol Dispose = new("Symbol.dispose");
    public static readonly JsSymbol AsyncDispose = new("Symbol.asyncDispose");

    public static readonly JsSymbol[] WellKnown =
        [AsyncDispose, AsyncIterator, Dispose, HasInstance, IsConcatSpreadable, Iterator, Match, MatchAll, Replace, Search, Species, Split, ToPrimitive, ToStringTag, Unscopables];

    public override string ToString() => $"Symbol({Description})";
}

/// <summary>A class's private name (<c>#x</c>): a new one each time the class definition is evaluated.</summary>
public sealed class PrivateName
{
    public readonly string Name;
    public PrivateName(string name) => Name = name;
    public override string ToString() => Name;
}
