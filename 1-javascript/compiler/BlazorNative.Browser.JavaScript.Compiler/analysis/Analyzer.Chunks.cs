using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// Long bodies split into chunks (Youtube-Plan YT2, Tech-Debt J36): the JIT's GC-info encoding costs time quadratic in a
/// method's size (YouTube's 7 MB wrapper body: 41 of its 44 s), so a statement list much longer than
/// <see cref="CompileOptions.ChunkChars"/> runs as arrow-like functions of about that size, each compiled at its first
/// call. A long block, <c>try</c> or <c>if</c> statement among them is opened: its own blocks' lists are split in turn,
/// so a module wrapper's <c>try</c> around a whole module is no single method either.
/// </summary>
/// <remarks>Only the function's top level and the blocks reached from it through blocks, <c>try</c> and <c>if</c> are
/// split: no <c>break</c> or <c>continue</c> there can target a statement outside the list, and a <c>return</c> comes
/// back as the chunk's value.</remarks>
sealed partial class Analyzer
{
    /// <summary>Blocks whose statements are visited as chunks when reached (<see cref="MarkOpened"/>).</summary>
    HashSet<BlockStatement> openedBlocks;

    /// <summary>Whether <paramref name="info"/>'s body is long enough to split, and splitting keeps its meaning: not a
    /// generator or async function (a suspension cannot cross a chunk's call), not a constructor (<c>this</c> bound by
    /// <c>super()</c>), no <c>with</c> or direct eval in its own code (eval's vars go to the nearest function), and no
    /// Annex B block function (its var is found by walking to the nearest function scope).</summary>
    /// <remarks>A script's or module's top level too (Tech-Debt J36), but not eval code, whose completion value and
    /// var declarations are its caller's concern, nor a module with a top-level <c>await</c>.</remarks>
    bool CanSplit(FunctionInfo info, in NodeList<Statement> body)
    {
        int limit = unit.Options.ChunkChars;
        if (limit <= 0 || body.Count == 0 || body[^1].End - body[0].Start < 2 * limit || info.IsSuspending || info.IsEval
            || info.Kind is not (FunctionKind.Normal or FunctionKind.Arrow or FunctionKind.Method or FunctionKind.Getter or FunctionKind.Setter
                or FunctionKind.Script or FunctionKind.Module)
            || info.Kind == FunctionKind.Script && (unit.Options.IsEval || unit.Options.StrictEval))
            return false;
        foreach (var s in body)
            if (!info.Strict && HasBlockFunction(s, topLevel: true) || HasOwnDynamicScope(s))
                return false;
        return true;
    }

    /// <summary>A <c>with</c> or a possible direct eval outside nested functions (a class's field initializers counted, to
    /// be safe).</summary>
    static bool HasOwnDynamicScope(Node n)
    {
        switch (n)
        {
            case WithStatement or CallExpression { Callee: Identifier { Name: "eval" } }:
                return true;
            case IFunction:
                return false;
        }
        foreach (var c in n.ChildNodes)
            if (HasOwnDynamicScope(c))
                return true;
        return false;
    }

    /// <summary>A function declaration directly in the list: hoisted, made by the entry of the list's scope, so analysed
    /// as the function that emits that entry and never part of a chunk.</summary>
    static bool IsHoistedFunction(Statement s) => s is FunctionDeclaration || s is LabeledStatement { Body: var b } && IsHoistedFunction(b);

    static int Size(Node n) => n is null ? 0 : n.End - n.Start;

    /// <summary>Whether a long statement's long blocks are split in turn: a block, or a <c>try</c> or <c>if</c> holding one
    /// (<see cref="MarkOpened"/>).</summary>
    bool Opens(Statement s) => s switch
    {
        BlockStatement b => b is not (FunctionBody or StaticBlock) && Size(b) >= 2 * unit.Options.ChunkChars,
        TryStatement t => Opens(t.Block) || t.Handler is not null && Opens(t.Handler.Body) || t.Finalizer is not null && Opens(t.Finalizer),
        IfStatement { Consequent: not FunctionDeclaration, Alternate: not FunctionDeclaration } i => Opens(i.Consequent) || i.Alternate is not null && Opens(i.Alternate),
        _ => false,
    };

    /// <summary>Marks the long blocks of a statement <see cref="Opens"/>, to be split when visited.</summary>
    void MarkOpened(Statement s)
    {
        switch (s)
        {
            case BlockStatement b when Opens(b):
                (openedBlocks ??= []).Add(b);
                break;
            case TryStatement t:
                MarkOpened(t.Block);
                if (t.Handler is not null)
                    MarkOpened(t.Handler.Body);
                if (t.Finalizer is not null)
                    MarkOpened(t.Finalizer);
                break;
            case IfStatement { Consequent: not FunctionDeclaration, Alternate: not FunctionDeclaration } i:
                MarkOpened(i.Consequent);
                if (i.Alternate is not null)
                    MarkOpened(i.Alternate);
                break;
        }
    }

    /// <summary>The most chunks one method calls: past it, runs of chunks are grouped into chunks that call them, so a
    /// list of any length gives methods of bounded size.</summary>
    const int ChunksPerMethod = 32;

    /// <summary>The statements of one split list and how they are visited.</summary>
    sealed class SplitList(Statement[] statements, int[] costs, FunctionInfo owner, Scope scope, Action<Statement> visit, Func<Statement, bool> hoisted)
    {
        public readonly Statement[] Statements = statements;
        /// <summary>What each statement adds to its chunk: its characters, a few for an opened one (its blocks are calls of
        /// their own chunks), none for a hoisted function.</summary>
        public readonly int[] Costs = costs;
        /// <summary>The function that emits the list's scope entry, which makes its hoisted functions.</summary>
        public readonly FunctionInfo Owner = owner;
        public readonly Scope Scope = scope;
        public readonly Action<Statement> Visit = visit;
        public readonly Func<Statement, bool> Hoisted = hoisted;
    }

    /// <summary>
    /// Visits <paramref name="list"/>, the statements of <paramref name="listScope"/>, as runs of about
    /// <see cref="CompileOptions.ChunkChars"/> characters (of the parse: a skipped function's body is not counted), each
    /// the body of a chunk of the current function, grouped when there are many (<see cref="ChunksPerMethod"/>). A
    /// chunk's scope is empty and its parent is the scope of the code that calls it, so every name the chunk uses
    /// resolves to the same binding, captured.
    /// </summary>
    /// <param name="visit">How a statement of the list is visited: a module's items have their own.</param>
    /// <param name="hoisted">Whether a statement is a hoisted function declaration (a module's may be exported).</param>
    void VisitChunked(Scope listScope, in NodeList<Statement> list, Action<Statement> visit = null, Func<Statement, bool> hoisted = null)
    {
        visit ??= Visit;
        hoisted ??= IsHoistedFunction;
        int limit = unit.Options.ChunkChars;
        var statements = list.ToArray();
        var costs = statements.Select(s => hoisted(s) ? 0 : Size(s) >= limit && Opens(s) ? limit / 8 : Size(s)).ToArray();
        var split = new SplitList(statements, costs, function, listScope, visit, hoisted);
        listScope.Chunks = VisitRun(split, function, listScope, 0, statements.Length);
        (function, scope) = (split.Owner, listScope);
    }

    /// <summary>Statements <paramref name="from"/> to <paramref name="to"/> of the list as the chunks
    /// <paramref name="caller"/> calls in <paramref name="callerScope"/>: chunks of statements, or groups of them.</summary>
    List<FunctionInfo> VisitRun(SplitList split, FunctionInfo caller, Scope callerScope, int from, int to)
    {
        int limit = unit.Options.ChunkChars;
        long total = 0;
        for (int i = from; i < to; i++)
            total += split.Costs[i];
        var chunks = new List<FunctionInfo>();
        var runs = Runs(split, from, to, total > (long)limit * ChunksPerMethod ? total / ChunksPerMethod + 1 : limit);
        // A group is a run of several chunks: one long statement alone is a chunk.
        bool groups = total > (long)limit * ChunksPerMethod && runs.Count > 1;
        if (!groups)
            runs = Runs(split, from, to, limit);
        foreach (var (i, end) in runs)
        {
            if (groups)
            {
                if (split.Statements.AsSpan(i, end - i).ToArray().FirstOrDefault(s => !split.Hoisted(s)) is { } first)
                {
                    var group = NewChunk(caller, callerScope, first);
                    group.Scope.Chunks = VisitRun(split, group, group.Scope, i, end);
                    chunks.Add(CloseChunk(caller, group, split, i, end));
                }
                else
                    VisitHoisted(split, i, end);
            }
            else
            {
                FunctionInfo chunk = null;
                for (int k = i; k < end; k++)
                {
                    var s = split.Statements[k];
                    if (split.Hoisted(s))
                    {
                        VisitHoisted(split, k, k + 1);
                        continue;
                    }
                    chunk ??= NewChunk(caller, callerScope, s);
                    (function, scope) = (chunk, chunk.Scope);
                    if (split.Costs[k] < Size(s))
                        MarkOpened(s);
                    split.Visit(s);
                }
                if (chunk is not null)
                    chunks.Add(CloseChunk(caller, chunk, split, i, end));
            }
        }
        (function, scope) = (caller, callerScope);
        return chunks;
    }

    /// <summary>Statements <paramref name="from"/> to <paramref name="to"/> cut into runs of at least
    /// <paramref name="size"/>, a hoisted function joining the run before it.</summary>
    static List<(int From, int To)> Runs(SplitList split, int from, int to, long size)
    {
        var runs = new List<(int, int)>();
        for (int i = from; i < to;)
        {
            int end = i;
            long run = 0;
            while (end < to && (run < size || split.Costs[end] == 0))
                run += split.Costs[end++];
            runs.Add((i, end));
            i = end;
        }
        return runs;
    }

    void VisitHoisted(SplitList split, int from, int to)
    {
        var (savedFunction, savedScope) = (function, scope);
        (function, scope) = (split.Owner, split.Scope);
        for (int k = from; k < to; k++)
            if (split.Hoisted(split.Statements[k]))
                split.Visit(split.Statements[k]);
        (function, scope) = (savedFunction, savedScope);
    }

    FunctionInfo NewChunk(FunctionInfo caller, Scope callerScope, Statement first)
    {
        var chunk = new FunctionInfo
        {
            Kind = FunctionKind.Arrow,
            // Its frame stands for the caller's in error stacks, which name no script or module.
            Name = caller.ChunkRoot.Kind is FunctionKind.Script or FunctionKind.Module ? "" : caller.Name,
            Parent = caller,
            ChunkOf = caller,
            DefinitionScope = callerScope,
            Strict = caller.Strict,
            CreationPosition = first.Start,
            Skeleton = skeleton,
        };
        chunk.Scope = new Scope { Kind = ScopeKind.Function, Function = chunk, Node = first, Parent = callerScope };
        chunk.AllScopes.Add(chunk.Scope);
        caller.Children.Add(chunk);
        return chunk;
    }

    /// <summary>Gives a visited chunk its node, the run's statements but its hoisted functions, and its code.</summary>
    FunctionInfo CloseChunk(FunctionInfo caller, FunctionInfo chunk, SplitList split, int from, int to)
    {
        var statements = split.Statements.AsSpan(from, to - from).ToArray().Where(s => !split.Hoisted(s)).ToList();
        var node = new FunctionBody(NodeList.From(statements), caller.Strict) { Range = Acornima.Range.From(statements[0].Start, statements[^1].End) };
        node.UserData = chunk;
        chunk.Node = node;
        chunk.Scope.Node = node;
        chunk.Code = unit.NewCode(chunk);
        // A caller that is a chunk itself has its code only once it closes, after the chunks it calls.
        chunk.Code.ChunkOf = caller.Code;
        foreach (var inner in chunk.Children)
            if (inner.ChunkOf == chunk)
                inner.Code.ChunkOf = chunk.Code;
        return chunk;
    }
}
