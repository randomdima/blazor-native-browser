using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// A script's code cache image in the making (JS9): every method the unit emits is emitted into a
/// <see cref="PersistedAssemblyBuilder"/> as well (<see cref="TeeILGenerator"/>), tier-0 bodies still marked
/// NoOptimization, until the script has been idle long enough to be saved with the table that rebuilds its constants.
/// </summary>
sealed class CodeRecorder
{
    static int images;
    readonly PersistedAssemblyBuilder assembly;
    readonly TypeBuilder type;
    readonly Dictionary<MethodInfo, (MethodBuilder Saved, Entry Entry)> methods = new(ReferenceEqualityComparer.Instance);
    int serial;

    public readonly string Key;
    public readonly ICodeCache Cache;
    /// <summary>The runtime's members' tokens in the image's module.</summary>
    public readonly SavedTokens Tokens;
    public readonly Dictionary<FunctionCode, Entry> Entries = new(ReferenceEqualityComparer.Instance);
    /// <summary>The script's top-level code, or the module's record code: what a load returns.</summary>
    public object Root;
    /// <summary>When the unit last emitted (<see cref="Stopwatch.GetTimestamp"/>).</summary>
    public long LastActivity = Stopwatch.GetTimestamp();

    /// <summary>A function's methods in the image, by serial (<c>m</c> + serial): -1 for none.</summary>
    public sealed class Entry
    {
        public FunctionCode Code;
        public int Tier0 = -1, Optimized = -1, Body = -1;
        /// <summary>Its methods cannot be used: emitted twice, a constant the table cannot rebuild, a call to a method
        /// that is not in the image, or such a callee.</summary>
        public bool Broken;
        public readonly HashSet<Entry> Callees = [];
    }

    public CodeRecorder(string key, ICodeCache cache)
    {
        Key = key;
        Cache = cache;
        var name = new System.Reflection.AssemblyName("jsc-" + Interlocked.Increment(ref images));
        assembly = new PersistedAssemblyBuilder(name, typeof(object).Assembly);
        foreach (var friend in CompilationUnit.IgnoredAccess)
            assembly.SetCustomAttribute(friend);
        var module = assembly.DefineDynamicModule(name.Name);
        Tokens = new SavedTokens(module);
        type = module.DefineType("Code", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
    }

    Entry EntryOf(FunctionCode code)
    {
        if (!Entries.TryGetValue(code, out var e))
            Entries[code] = e = new Entry { Code = code };
        return e;
    }

    int Define(MethodInfo live, Entry e, Type returnType, Type[] parameters, bool tier0)
    {
        int n = serial++;
        var saved = type.DefineMethod("m" + n, MethodAttributes.Public | MethodAttributes.Static, returnType, parameters);
        if (tier0)
            saved.SetImplementationFlags(MethodImplAttributes.NoOptimization);
        methods[live] = (saved, e);
        return n;
    }

    /// <summary>The image's copies of a function's methods, defined as the unit defines them, so a direct call emitted
    /// before the callee's own emission (recursion, a batch) already finds its copy.</summary>
    public void Define(FunctionInfo info)
    {
        LastActivity = Stopwatch.GetTimestamp();
        var e = EntryOf(info.Code);
        var parameters = R.ParameterTypes(info.Code.Signature);
        int m = Define(info.Method, e, typeof(JsValue), parameters, info.Tier0);
        ref int slot = ref info.Tier0 ? ref e.Tier0 : ref e.Optimized;
        e.Broken |= slot >= 0;
        slot = m;
        // A runtime-async body is a method of its own assembly's type, never in the image.
        if (info.BodyMethod is DynamicMethod || info.Tier0 && info.BodyMethod is MethodBuilder)
        {
            e.Broken |= e.Body >= 0;
            e.Body = Define(info.BodyMethod, e, typeof(JsValue), R.BodyParameterTypes, info.Tier0);
        }
        else if (info.BodyMethod is not null)
            e.Broken = true;
    }

    /// <summary>A promotion's optimised method, and a suspending function's optimised body, which replaces its tier-0
    /// body in the image: a generator starts in either (J35).</summary>
    public void DefinePromoted(FunctionInfo info, DynamicMethod method)
    {
        LastActivity = Stopwatch.GetTimestamp();
        var e = EntryOf(info.Code);
        e.Broken |= e.Optimized >= 0;
        e.Optimized = Define(method, e, typeof(JsValue), R.ParameterTypes(info.Code.Signature), false);
        if (info.BodyMethod is DynamicMethod body)
            e.Body = Define(body, e, typeof(JsValue), R.BodyParameterTypes, false);
    }

    /// <summary>The generator a function's emission writes through: both methods', or only the live one's when the
    /// method has no copy (the function is then left out of the image).</summary>
    public ILGenerator Tee(FunctionInfo info, MethodInfo live, ILGenerator liveIl)
    {
        if (live is null || !methods.TryGetValue(live, out var saved))
        {
            EntryOf(info.Code).Broken = true;
            return liveIl;
        }
        return new TeeILGenerator(liveIl, saved.Saved.GetILGenerator(), this, saved.Entry);
    }

    /// <summary>What a call in an image method names: a compiled function's copy, the runtime's own method, or for a
    /// method with no copy a stub that leaves the caller out of the image.</summary>
    public MethodInfo Callee(MethodInfo method, Entry owner)
    {
        if (methods.TryGetValue(method, out var saved))
        {
            if (saved.Entry != owner)
                owner.Callees.Add(saved.Entry);
            return saved.Saved;
        }
        if (method is not (DynamicMethod or MethodBuilder))
            return method;
        owner.Broken = true;
        var stub = type.DefineMethod("stub" + serial++, MethodAttributes.Public | MethodAttributes.Static, method.ReturnType, Type.EmptyTypes);
        var il = stub.GetILGenerator();
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Throw);
        return stub;
    }

    /// <summary>The image and its table, in the container <see cref="CodeImage"/> reads.</summary>
    public byte[] Save(CompilationUnit unit)
    {
        foreach (var e in Entries.Values)
            e.Broken |= e.Tier0 < 0 && e.Optimized < 0 || !CodeTable.Rebuildable(e.Code.Constants, unit)
                || e.Body >= 0 && !CodeTable.Rebuildable(e.Code.BodyConstants, unit) || e.Code.Constants is null;
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var e in Entries.Values)
                if (!e.Broken && e.Callees.Any(c => c.Broken))
                    changed = e.Broken = true;
        }
        var table = new CodeTable.Writer(unit, this).Write(Root);
        type.CreateType();
        var image = new MemoryStream();
        assembly.Save(image);
        return CodeImage.Pack(table, image.ToArray());
    }
}
