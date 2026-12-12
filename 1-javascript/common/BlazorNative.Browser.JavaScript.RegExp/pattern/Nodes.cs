namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>A parsed pattern's node. Sets are final: case closure under <c>i</c>, class escapes and v-mode set
/// operations are already applied, so the emitter writes them as they are.</summary>
abstract class Node
{
    /// <summary>Whether the node can match the empty string.</summary>
    public abstract bool Nullable { get; }

    /// <summary>The capturing groups inside, in order.</summary>
    public virtual void Captures(List<int> into) { }
}

/// <summary>One character (a code point in the <c>u</c> and <c>v</c> modes, a code unit otherwise) from the set.</summary>
sealed class SetNode(CodePointSet set) : Node
{
    public readonly CodePointSet Set = set;
    public override bool Nullable => false;
}

/// <summary>A v-mode class with strings: its strings longest first, each a sequence of sets, then its single
/// characters.</summary>
sealed class StringsNode(List<List<CodePointSet>> strings, CodePointSet singles) : Node
{
    public readonly List<List<CodePointSet>> Strings = strings;
    public readonly CodePointSet Singles = singles;
    public override bool Nullable => Strings.Exists(s => s.Count == 0);
}

sealed class SequenceNode(List<Node> items) : Node
{
    public readonly List<Node> Items = items;
    public override bool Nullable => Items.TrueForAll(i => i.Nullable);

    public override void Captures(List<int> into)
    {
        foreach (var i in Items)
            i.Captures(into);
    }
}

sealed class AlternationNode(List<Node> alternatives) : Node
{
    public readonly List<Node> Alternatives = alternatives;
    public override bool Nullable => Alternatives.Exists(a => a.Nullable);

    public override void Captures(List<int> into)
    {
        foreach (var a in Alternatives)
            a.Captures(into);
    }
}

/// <summary>A group: capturing when <see cref="Capture"/> is its number, else 0.</summary>
sealed class GroupNode(int capture, Node body) : Node
{
    public readonly int Capture = capture;
    public readonly Node Body = body;
    public override bool Nullable => Body.Nullable;

    public override void Captures(List<int> into)
    {
        if (Capture > 0)
            into.Add(Capture);
        Body.Captures(into);
    }
}

sealed class LookaroundNode(bool behind, bool negative, Node body) : Node
{
    public readonly bool Behind = behind, Negative = negative;
    public readonly Node Body = body;
    public override bool Nullable => true;
    public override void Captures(List<int> into) => Body.Captures(into);
}

enum AssertionKind { InputStart, InputEnd, LineStart, LineEnd, WordBoundary, NotWordBoundary }

/// <summary>An assertion; a word boundary carries its word characters (they depend on <c>u</c> and <c>i</c>).</summary>
sealed class AssertionNode(AssertionKind kind, CodePointSet word = null) : Node
{
    public readonly AssertionKind Kind = kind;
    public readonly CodePointSet Word = word;
    public override bool Nullable => true;
}

/// <summary>A backreference: several groups only for a name that alternatives share (duplicate named groups, ES2025).</summary>
sealed class BackreferenceNode(int[] groups, bool ignoreCase) : Node
{
    public readonly int[] Groups = groups;
    public readonly bool IgnoreCase = ignoreCase;
    public override bool Nullable => true;
}

sealed class QuantifierNode(Node body, long min, long max, bool greedy) : Node
{
    public readonly Node Body = body;
    public readonly long Min = min;
    /// <summary>-1 when unbounded.</summary>
    public readonly long Max = max;
    public readonly bool Greedy = greedy;
    public override bool Nullable => Min == 0 || Body.Nullable;
    public override void Captures(List<int> into) => Body.Captures(into);
}

sealed class EmptyNode : Node
{
    public static readonly EmptyNode Instance = new();
    public override bool Nullable => true;
}
