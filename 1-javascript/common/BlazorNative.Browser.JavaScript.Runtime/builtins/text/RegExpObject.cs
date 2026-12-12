using BlazorNative.Browser.JavaScript.RegularExpressions;

namespace BlazorNative.Browser.JavaScript;

/// <summary>A RegExp instance (ECMA-262 §22.2.3.1): its [[OriginalSource]], [[OriginalFlags]] and [[RegExpMatcher]] in
/// <see cref="Program"/>; <c>lastIndex</c> is an ordinary own property, slot 0 under the realm's instance shape.</summary>
public sealed class RegExpObject(Shape shape) : JsObject(shape)
{
    /// <summary>Null until RegExpInitialize: an object RegExpAlloc made and whose initialization threw.</summary>
    public RegExpProgram Program;

    public override string BuiltinTag => "RegExp";
}

/// <summary>A RegExp String Iterator (§22.2.9): what <c>matchAll</c> returns.</summary>
sealed class RegExpStringIterator(Shape shape) : JsObject(shape)
{
    public JsObject Matcher;
    public string Text;
    public bool Global, FullUnicode, Done;
}

/// <summary>A regular expression literal's site: its source and flags, and their program once the literal first ran.</summary>
public sealed class RegExpSite(string pattern, string flags)
{
    public readonly string Pattern = pattern, Flags = flags;
    public RegExpProgram Program;
}

/// <summary>A realm's RegExp intrinsics, and what tells whether a RegExp is still as built: then the algorithms of
/// §22.2.6 run on the matcher directly, as nothing they would read could run user code.</summary>
public sealed class RegExpIntrinsics
{
    public NativeFunction Constructor;
    public JsObject Prototype, StringIteratorPrototype;
    /// <summary>The shape of a RegExp made with %RegExp.prototype% and only its <c>lastIndex</c>.</summary>
    public Shape InstanceShape;
    public NativeFunction Exec;
    Shape prototypeShape, constructorShape;
    (int Slot, JsFunction Getter)[] prototypeGetters;
    int execSlot, constructorSlot, speciesSlot;
    JsFunction speciesGetter;

    /// <summary>Records the prototype and constructor as installed.</summary>
    internal void Seal()
    {
        prototypeShape = Prototype.Shape;
        constructorShape = Constructor.Shape;
        execSlot = prototypeShape.IndexOf("exec");
        constructorSlot = prototypeShape.IndexOf("constructor");
        prototypeGetters = [.. RegExpBuiltins.FlagGetters.Select(g => g.Name).Append("flags").Select(name =>
        {
            int slot = prototypeShape.IndexOf(name);
            return (slot, ((Accessor)Prototype.SlotRef(slot).O).Get);
        })];
        speciesSlot = constructorShape.IndexOf(JsSymbol.Species);
        speciesGetter = ((Accessor)Constructor.SlotRef(speciesSlot).O).Get;
    }

    /// <summary>Whether <paramref name="v"/> is a RegExp of this realm whose own properties, prototype, <c>exec</c> and
    /// flag getters are as built.</summary>
    public bool IsPristine(JsValue v, out RegExpObject rx)
    {
        rx = v.O as RegExpObject;
        if (rx is null || rx.Shape != InstanceShape || rx.Program is null || Prototype.Shape != prototypeShape || prototypeShape.IsDictionary)
            return false;
        if (Prototype.SlotRef(execSlot).O != Exec)
            return false;
        foreach (var (slot, getter) in prototypeGetters)
            if (Prototype.SlotRef(slot).O is not Accessor a || a.Get != getter)
                return false;
        return true;
    }

    /// <summary><see cref="IsPristine"/>, and SpeciesConstructor of it is %RegExp% without running user code.</summary>
    public bool IsPristineWithSpecies(JsValue v, out RegExpObject rx) =>
        IsPristine(v, out rx)
        && Prototype.SlotRef(constructorSlot).O == Constructor
        && Constructor.Shape == constructorShape && !constructorShape.IsDictionary
        && Constructor.SlotRef(speciesSlot).O is Accessor a && a.Get == speciesGetter;
}
