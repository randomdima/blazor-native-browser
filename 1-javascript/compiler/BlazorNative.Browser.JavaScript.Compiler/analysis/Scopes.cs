using System.Reflection.Emit;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

enum BindingKind
{
    Var,
    Let,
    Const,
    /// <summary>A class declaration's outer binding: let-like.</summary>
    Class,
    /// <summary>A function declaration: var-like at a function's top level, let-like in a block.</summary>
    Function,
    Parameter,
    CatchParameter,
    /// <summary>A named function expression's own name: read-only, a failed write is silent in sloppy code.</summary>
    SelfName,
    /// <summary>A class's own name inside its body: const.</summary>
    ClassInner,
    /// <summary>A class's private name <c>#x</c>, holding the <see cref="PrivateName"/> of one evaluation of the class.</summary>
    PrivateName,
    This,
    NewTarget,
    Arguments,
    /// <summary>A module's import binding: read through its <see cref="Binding.ImportCell"/>, never written.</summary>
    Import,
}

enum ScopeKind { Script, Function, Block, Catch, Class, Switch, Loop, With }

/// <summary>A declared name and where it lives: an IL local or argument, or a slot of its scope's environment array
/// when a nested function captures it.</summary>
sealed class Binding
{
    public string Name;
    public BindingKind Kind;
    public Scope Scope;
    public bool Captured;
    /// <summary>The environment slot when captured (slot 0 is the parent environment).</summary>
    public int Slot = -1;
    public LocalBuilder Local;
    /// <summary>A parameter passed as an IL argument: its argument index.</summary>
    public int Argument = -1;
    /// <summary>A parameter passed in the argument array: its index there.</summary>
    public int ArrayIndex = -1;
    /// <summary>Reads may come before the declaration runs: they check for the temporal dead zone.</summary>
    public bool NeedsTdz;
    /// <summary>Source end of the declaration; reads before it, or from functions made before it, need TDZ checks.</summary>
    public int DeclarationEnd;
    /// <summary>Assigned somewhere other than its declaration.</summary>
    public bool Reassigned;
    /// <summary>For a function declaration: the function, a direct call's target while never reassigned.</summary>
    public FunctionInfo Function;
    /// <summary>Holds only numbers: a <c>double</c> IL local (Browser-Plan §4.1, typed IL where types are proven).</summary>
    public bool IsNumber;
    /// <summary>Writes, for the numeric inference: declarators, assignments and updates.</summary>
    public List<Node> Writes;
    /// <summary>For an import binding: where it reads, set when the module links.</summary>
    public ImportCell ImportCell;
    /// <summary>Source starts of the binding's references, for the numeric inference's checks.</summary>
    public List<int> References;
    /// <summary>Declared with a string literal or template in its own function's code.</summary>
    public bool StringInit;
    /// <summary>Its own function's code appends to it: <c>s += x</c> or <c>s = s + x</c>.</summary>
    public bool OwnAppend;
    /// <summary>
    /// Appends go to a <c>StringAccumulator</c> in the environment slot after <see cref="Slot"/>, or in
    /// <see cref="AccumulatorLocal"/> when not captured (Tech-Debt W46): every read goes through <c>Op.ReadAccumulated</c>,
    /// every other write drops it. Decided by <see cref="Analyzer.LayOut"/> from the declaring function's own code, which
    /// eager and lazy analyses see alike, so every method agrees.
    /// </summary>
    public bool Accumulates;
    public LocalBuilder AccumulatorLocal;

    public bool IsLexical => Kind is BindingKind.Let or BindingKind.Const or BindingKind.Class or BindingKind.ClassInner;
    /// <summary>Has a temporal dead zone: a lexical binding, or a parameter of a list with parameter expressions (an
    /// earlier default may read a later parameter before it is bound).</summary>
    public bool HasTdz => IsLexical || Kind == BindingKind.Parameter && DeclarationEnd > 0;
    public bool IsConst => Kind is BindingKind.Const or BindingKind.ClassInner or BindingKind.Import;

    public override string ToString() => $"{Name}:{Kind}{(Captured ? " captured" : "")}{(IsNumber ? " number" : "")}";
}

sealed class Scope
{
    public ScopeKind Kind;
    public Scope Parent;
    public FunctionInfo Function;
    public Node Node;
    /// <summary><see cref="Bindings"/> by name; null while there are none.</summary>
    Dictionary<string, Binding> names;
    public OnDemandList<Binding> Bindings;
    /// <summary>Function declarations hoisted to this scope's start.</summary>
    public OnDemandList<FunctionDeclaration> HoistedFunctions;
    /// <summary>Slots of the environment array, slot 0 for the parent: more than one means the scope has an environment.</summary>
    public int EnvironmentSize = 1;
    public LocalBuilder EnvironmentLocal;
    /// <summary>A long statement list split into chunks (Youtube-Plan YT2): the function body's or the block's statements
    /// run as these arrow-like functions, called in order; the scope's bindings all live in its environment.</summary>
    public List<FunctionInfo> Chunks;
    /// <summary>A <c>for (let …)</c> head whose bindings closures capture: copied per iteration.</summary>
    public bool PerIteration;

    public bool HasEnvironment => EnvironmentSize > 1;

    public Binding Find(string name) => names?.GetValueOrDefault(name);

    public Binding Declare(string name, BindingKind kind, int declarationEnd)
    {
        if (Find(name) is { } existing)
            return existing;
        var b = new Binding { Name = name, Kind = kind, Scope = this, DeclarationEnd = declarationEnd };
        (names ??= new(StringComparer.Ordinal))[name] = b;
        Bindings.Add(b);
        return b;
    }

    /// <summary>Takes a declaration back.</summary>
    public void Undeclare(string name)
    {
        names?.Remove(name);
        Bindings.RemoveAll(b => b.Name == name);
    }

    public override string ToString() => $"{Kind} scope of {Function}: {string.Join(", ", Bindings)}";
}

/// <summary>The compiler's view of one function (or a script, a class's constructor, field initializer or static
/// block): its scopes, what it uses, and its <see cref="FunctionCode"/>.</summary>
sealed class FunctionInfo
{
    public FunctionKind Kind;
    public string Name;
    public bool Strict;
    public FunctionInfo Parent;
    /// <summary>The scope the closure is made in; null for a script.</summary>
    public Scope DefinitionScope;
    /// <summary>The function's own scope: parameters, <c>var</c>s, top-level lexical declarations.</summary>
    public Scope Scope;
    /// <summary>The AST: a function node, a class body (default constructor, initializers), a static block or a script;
    /// null for a function the pre-parse skipped until it is parsed (<see cref="Lazy"/>), and once dropped.</summary>
    public Node Node;
    /// <summary>For a function the pre-parse skipped: its source range, parsed at the first call.</summary>
    public LazyFunction Lazy;
    /// <summary>The parse the node comes from, for source positions.</summary>
    public Skeleton Skeleton;
    /// <summary>A function declaration (not an expression): its name is a binding of the enclosing scope, not its own.</summary>
    public bool IsDeclaration;
    public OnDemandList<Binding> Parameters;
    public Binding This, NewTarget, Arguments;
    public bool UsesArguments;
    public bool IsGenerator, IsAsync;
    /// <summary>Eval code compiled against its caller's scopes (a direct eval): arrow-like, its caller's <c>this</c>.</summary>
    public bool IsEval;
    /// <summary>Holds a direct <c>eval</c> or a <c>with</c>: its bindings are reached by name at run time.</summary>
    public bool HasDynamicScope;
    /// <summary>A sloppy function with simple parameters that uses <c>arguments</c>: its elements alias the parameters
    /// (ECMA-262 §10.4.4), which therefore live in its environment.</summary>
    public bool HasMappedArguments => Arguments is not null && !Strict && !HasParameterExpressions && !IsArrow && Kind == FunctionKind.Normal;
    /// <summary>A generator or async function: its body runs in a method of its own that suspends (Browser-Plan §4.1).</summary>
    public bool IsSuspending => IsGenerator || IsAsync;
    /// <summary>The last parameter is a rest element.</summary>
    public bool HasRest;
    /// <summary>Defaults, patterns or a rest element in the parameter list.</summary>
    public bool HasParameterExpressions;
    /// <summary>A suspending function's body method (<see cref="Method"/> binds the parameters and starts it): a
    /// <c>DynamicMethod</c> state machine, or a runtime-async <c>MethodBuilder</c>'s method for an async function.</summary>
    public System.Reflection.MethodInfo BodyMethod;

    /// <summary>An async function (not a generator) whose body is a runtime-async method.</summary>
    public bool UsesRuntimeAsync(CompileOptions options) => IsAsync && !IsGenerator && options.RuntimeAsync;
    /// <summary>A class constructor with no source: <c>constructor(...args) { super(...args) }</c> or empty.</summary>
    public bool IsDefaultConstructor;
    /// <summary>Annex B's block functions of sloppy code (B.3.2): the var binding each also sets, null for a global.</summary>
    public Dictionary<FunctionDeclaration, Binding> AnnexBFunctions;
    /// <summary>B.3.2.3, sloppy direct eval code's block functions: the caller's binding each sets, or its eval-vars
    /// object (both null: a global).</summary>
    public Dictionary<FunctionDeclaration, (Binding Binding, Binding Vars)> AnnexBEvalTargets;
    /// <summary>B.3.3's <c>if (x) function f() {}</c>: the block scope each such declaration gets.</summary>
    public Dictionary<FunctionDeclaration, Scope> ClauseFunctionScopes;
    /// <summary>For sloppy direct eval code: what it declares in its caller's var scope.</summary>
    public EvalDeclarations EvalDeclarations;
    /// <summary>For a function with a direct eval: the call sites' scopes, kept for the eval code's compilation; null when
    /// it has none.</summary>
    public Dictionary<CallExpression, Scope> EvalSites;
    /// <summary>For a module's top level: its imports and exports.</summary>
    public ModuleAnalysis Module;
    /// <summary>For a class constructor or initializer: the class.</summary>
    public ClassInfo Class;
    /// <summary>For an initializer: the elements it runs, in order.</summary>
    public List<ClassElement> Elements;
    /// <summary>An unnamed function expression called where it is written, outside any loop: once for each run of the code
    /// it is in.</summary>
    public bool CalledInPlace;
    /// <summary>Where the closure is made: a function declaration's hoisting scope start, else the expression's start.</summary>
    public int CreationPosition;
    public FunctionCode Code;
    /// <summary>The method its calls reach: an optimised <see cref="DynamicMethod"/>, or a tier-0 method.</summary>
    public System.Reflection.MethodInfo Method;
    /// <summary>A tier-0 method's created form, once its batch's type is made.</summary>
    public System.Reflection.MethodInfo RuntimeMethod;
    /// <summary>The batch (collectible assembly) of a tier-0 method; 0 for none.</summary>
    public int Batch;
    /// <summary><see cref="Method"/> is a tier-0 method: compiled at minimal optimisation, counting its heat until it is
    /// compiled again as an optimised <see cref="DynamicMethod"/> (J22).</summary>
    public bool Tier0;
    /// <summary>The loops its tier-0 method can leave for optimised code, by their entry's index (J23).</summary>
    public List<Node> OsrLoops;
    /// <summary>Back edges counted per loop of <see cref="OsrLoops"/> once the function is hot: an entry is made for the
    /// loops that keep running.</summary>
    public int[] OsrLoopHeat;
    /// <summary>An entry of the function is being made in the background: no other loop asks for one meanwhile.</summary>
    public volatile bool OsrPending;
    /// <summary>Whether the function's own code has a loop, once known.</summary>
    public bool? HasLoops;
    /// <summary>Analysed: scopes and bindings are final (after the lazy parse, for a skipped function).</summary>
    public bool Analyzed;
    public OnDemandList<FunctionInfo> Children;
    /// <summary>For a chunk (<see cref="Scope.Chunks"/>): the function whose statements it runs, a chunk itself when they
    /// are in a block of one. Its node is a <see cref="FunctionBody"/> of the statements.</summary>
    public FunctionInfo ChunkOf;
    /// <summary>The function a chunk's statements belong to, through chunks of chunks; the function itself otherwise.</summary>
    public FunctionInfo ChunkRoot => ChunkOf?.ChunkRoot ?? this;
    /// <summary>Every scope whose bindings belong to this function (a class scope belongs to the function the class is in).</summary>
    public OnDemandList<Scope> AllScopes;

    public bool IsArrow => Kind == FunctionKind.Arrow;
    public bool UsesArgumentArray => UsesArguments || HasRest || Parameters.Count > FunctionCode.MaxRegisterParameters || IsDefaultConstructor && Kind == FunctionKind.DerivedConstructor;
    public bool IsClassConstructor => Kind is FunctionKind.BaseConstructor or FunctionKind.DerivedConstructor;

    /// <summary>The nearest non-arrow function: the owner of <c>this</c>, <c>new.target</c> and <c>arguments</c>.</summary>
    public FunctionInfo ThisOwner
    {
        get
        {
            var f = this;
            while (f.IsArrow)
                f = f.Parent;
            return f;
        }
    }

    public override string ToString() => $"{Kind} {Name}";
}

/// <summary>A class body as the compiler lays it out: its scope, its constructor and the elements its initializers run.</summary>
sealed class ClassInfo
{
    public IClass Node;
    public Scope Scope;
    public FunctionInfo Constructor;
    /// <summary>Runs the instance fields; null when there are none.</summary>
    public FunctionInfo InstanceInitializer;
    /// <summary>Static fields and blocks, each its own initializer, run in order after the class is made.</summary>
    public OnDemandList<FunctionInfo> StaticInitializers;
    public bool HasHeritage;
    public string Name;
}

/// <summary>A field of a class: its key (computed with the class) and initializer.</summary>
sealed class ClassElement
{
    public ClassProperty Node;
    /// <summary>The index of its key in the class's field keys (public fields), or -1 for a private field.</summary>
    public int KeyIndex = -1;
    public Binding PrivateName;
    public StaticBlock Block;
}
