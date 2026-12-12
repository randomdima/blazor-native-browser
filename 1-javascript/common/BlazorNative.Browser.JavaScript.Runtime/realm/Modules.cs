namespace BlazorNative.Browser.JavaScript;

public enum ModuleStatus : byte { New, Unlinked, Linking, Linked, Evaluating, EvaluatingAsync, Evaluated }

/// <summary>
/// A Cyclic Module Record (ECMA-262 §16.2.1.6): a source text module, or a JSON module as one with no requests and the
/// parsed value as its <c>default</c> export (ES2025's synthetic default-export module). Its environment exists from
/// creation, so an import binding can point at it before the exporting module links.
/// </summary>
public sealed class ModuleRecord
{
    public readonly Realm Realm;
    public readonly string Url;
    public readonly ModuleType Type;
    public readonly ModuleCode Code;
    /// <summary>The module environment: one slot per module-scope binding (Code's layout).</summary>
    public readonly JsValue[] Env;
    public ModuleStatus Status;
    internal JsValue? EvaluationError;
    internal int DfsIndex, DfsAncestorIndex;
    internal ModuleRecord CycleRoot;
    internal bool AsyncEvaluation;
    internal long AsyncEvaluationOrder;
    internal PromiseCapability TopLevelCapability;
    internal readonly List<ModuleRecord> AsyncParentModules = [];
    internal int PendingAsyncDependencies;
    internal readonly Dictionary<ModuleRequest, ModuleRecord> LoadedModules = [];
    ModuleNamespace ns;
    JsObject meta;

    internal ModuleRecord(Realm realm, string url, ModuleType type, ModuleCode code, int environmentSize)
    {
        Realm = realm;
        Url = url;
        Type = type;
        Code = code;
        Env = new JsValue[environmentSize];
        Array.Fill(Env, JsValue.Uninitialized);
    }

    /// <summary>ParseModule's record of compiled code.</summary>
    public static ModuleRecord FromSource(Realm realm, string url, ModuleCode code)
    {
        var record = new ModuleRecord(realm, url, ModuleType.JavaScript, code, code.EnvironmentSize);
        code.Record = record;
        code.BaseUrl = url;
        return record;
    }

    /// <summary>A JSON module: the parsed value its <c>default</c>, the module already linked and evaluated.</summary>
    public static ModuleRecord FromJson(Realm realm, string url, JsValue value)
    {
        var code = new ModuleCode { EnvironmentSize = 1 };
        code.LocalExports.Add(new ExportEntry("default", null, null, 0));
        var record = new ModuleRecord(realm, url, ModuleType.Json, code, 1) { Status = ModuleStatus.Evaluated };
        record.Env[0] = value;
        record.CycleRoot = record;
        return record;
    }

    bool IsJson => Type == ModuleType.Json;

    internal ModuleRecord Imported(ModuleRequest request) => LoadedModules[request];

    /// <summary><c>import.meta</c>: made at its first use, with the host's properties (§13.3.12.1).</summary>
    public JsObject ImportMeta()
    {
        if (meta is null)
        {
            meta = new JsObject(Shape.Root(null, 0));
            Realm.ModuleLoader?.InitializeImportMeta(meta, this);
        }
        return meta;
    }

    // ---- exports (§16.2.1.6.2, §16.2.1.6.3)

    /// <summary>A ResolvedBinding: the module and its slot, or the module's namespace (<see cref="Slot"/> -1).</summary>
    internal readonly record struct Resolution(ModuleRecord Module, int Slot);

    internal static readonly Resolution Ambiguous = new(null, -2);

    /// <summary>ResolveExport: null when not found, <see cref="Ambiguous"/> when star exports conflict.</summary>
    internal Resolution? ResolveExport(string name, HashSet<(ModuleRecord, string)> resolveSet = null)
    {
        resolveSet ??= [];
        if (!resolveSet.Add((this, name)))
            return null;
        foreach (var e in Code.LocalExports)
            if (e.ExportName == name)
                return new Resolution(this, e.LocalSlot);
        foreach (var e in Code.IndirectExports)
        {
            if (e.ExportName != name)
                continue;
            var imported = Imported(e.Request);
            return e.ImportName is null ? new Resolution(imported, -1) : imported.ResolveExport(e.ImportName, resolveSet);
        }
        if (name == "default")
            return null;
        Resolution? star = null;
        foreach (var e in Code.StarExports)
        {
            var resolution = Imported(e.Request).ResolveExport(name, resolveSet);
            if (resolution == Ambiguous)
                return Ambiguous;
            if (resolution is not { } r)
                continue;
            if (star is null)
                star = r;
            else if (star.Value.Module != r.Module || star.Value.Slot != r.Slot)
                return Ambiguous;
        }
        return star;
    }

    internal List<string> ExportedNames(HashSet<ModuleRecord> exportStarSet = null)
    {
        exportStarSet ??= [];
        if (!exportStarSet.Add(this))
            return [];
        var names = new List<string>();
        foreach (var e in Code.LocalExports)
            names.Add(e.ExportName);
        foreach (var e in Code.IndirectExports)
            names.Add(e.ExportName);
        foreach (var e in Code.StarExports)
            foreach (var n in Imported(e.Request).ExportedNames(exportStarSet))
                if (n != "default" && !names.Contains(n))
                    names.Add(n);
        return names;
    }

    /// <summary>GetModuleNamespace (§16.2.1.12).</summary>
    public JsObject Namespace()
    {
        if (ns is not null)
            return ns;
        var bindings = new SortedDictionary<string, (ModuleRecord, int)>(StringComparer.Ordinal);
        foreach (var name in ExportedNames())
            if (ResolveExport(name) is { } r && r != Ambiguous)
                bindings[name] = (r.Module, r.Slot);
        return ns = new ModuleNamespace(this, bindings);
    }

    internal JsValue ReadBinding(ModuleRecord module, int slot, string name)
    {
        if (slot < 0)
            return module.Namespace();
        var v = module.Env[slot];
        return v.IsUninitialized ? throw JsException.ReferenceError($"Cannot access '{name}' before initialization") : v;
    }

    // ---- loading (§16.2.1.5.1 LoadRequestedModules)

    sealed class GraphLoadingState
    {
        public PromiseCapability Capability;
        public bool IsLoading = true;
        public int PendingModules = 1;
        public readonly HashSet<ModuleRecord> Visited = [];
    }

    /// <summary>LoadRequestedModules: a promise fulfilled once every module of the graph is loaded.</summary>
    public PromiseObject LoadRequestedModules()
    {
        var state = new GraphLoadingState { Capability = Promises.NewPromiseCapability(Realm) };
        InnerModuleLoading(state, this);
        return (PromiseObject)state.Capability.Promise;
    }

    static void InnerModuleLoading(GraphLoadingState state, ModuleRecord module)
    {
        if (!module.IsJson && module.Status == ModuleStatus.New && state.Visited.Add(module))
        {
            state.PendingModules += module.Code.RequestedModules.Count;
            foreach (var request in module.Code.RequestedModules)
            {
                if (module.LoadedModules.TryGetValue(request, out var loaded))
                    InnerModuleLoading(state, loaded);
                else
                    HostLoadImportedModule(module.Realm, module.Url, request, result =>
                    {
                        if (result.Module is { } m)
                            module.LoadedModules.TryAdd(request, m);
                        ContinueModuleLoading(state, result);
                    });
                if (!state.IsLoading)
                    return;
            }
        }
        if (--state.PendingModules != 0)
            return;
        state.IsLoading = false;
        foreach (var m in state.Visited)
            if (m.Status == ModuleStatus.New)
                m.Status = ModuleStatus.Unlinked;
        state.Capability.Resolve(JsValue.Undefined);
    }

    static void ContinueModuleLoading(GraphLoadingState state, LoadResult result)
    {
        if (!state.IsLoading)
            return;
        if (result.Module is { } module)
            InnerModuleLoading(state, module);
        else
        {
            state.IsLoading = false;
            state.Capability.Reject(result.Error);
        }
    }

    /// <summary>A loaded module, or the error that failed it.</summary>
    internal readonly record struct LoadResult(ModuleRecord Module, JsValue Error);

    /// <summary>HostLoadImportedModule over the realm's loader and module map; <paramref name="finish"/> is
    /// FinishLoadingImportedModule, called now or from a later job.</summary>
    internal static void HostLoadImportedModule(Realm realm, string referrerUrl, ModuleRequest request, Action<LoadResult> finish)
    {
        string url;
        try
        {
            if (realm.ModuleLoader is not { } loader)
                throw JsException.TypeError($"Cannot import '{request.Specifier}': this realm has no module loader");
            url = loader.Resolve(request.Specifier, referrerUrl);
        }
        catch (JsException e)
        {
            finish(new LoadResult(null, e.GetValue(realm)));
            return;
        }
        var key = (url, request.Type);
        if (realm.Modules.TryGetValue(key, out var known))
        {
            finish(new LoadResult(known, default));
            return;
        }
        realm.ModuleLoader.Fetch(url, request.Type,
            text =>
            {
                if (realm.Modules.TryGetValue(key, out var raced))
                {
                    finish(new LoadResult(raced, default));
                    return;
                }
                ModuleRecord module;
                try
                {
                    module = request.Type == ModuleType.Json
                        ? FromJson(realm, url, JsonBuiltins.Parse(realm, text))
                        : realm.ModuleCompiler?.Invoke(realm, url, text) ?? throw JsException.TypeError("Modules cannot be compiled in this realm");
                }
                catch (JsException e)
                {
                    finish(new LoadResult(null, e.GetValue(realm)));
                    return;
                }
                realm.Modules[key] = module;
                finish(new LoadResult(module, default));
            },
            error => finish(new LoadResult(null, error)));
    }

    // ---- linking (§16.2.1.6.1.1 Link)

    /// <summary>Link: every module of the graph linked, or none (a SyntaxError for an unresolvable import).</summary>
    public void Link()
    {
        var stack = new List<ModuleRecord>();
        var previous = Realm.CurrentOrNull;
        Realm.Current = Realm;
        try
        {
            InnerModuleLinking(this, stack, 0);
        }
        catch
        {
            foreach (var m in stack)
                m.Status = ModuleStatus.Unlinked;
            throw;
        }
        finally
        {
            Realm.Current = previous;
        }
    }

    static int InnerModuleLinking(ModuleRecord module, List<ModuleRecord> stack, int index)
    {
        if (module.IsJson || module.Status is ModuleStatus.Linking or ModuleStatus.Linked or ModuleStatus.EvaluatingAsync or ModuleStatus.Evaluated)
            return index;
        module.Status = ModuleStatus.Linking;
        module.DfsIndex = module.DfsAncestorIndex = index++;
        stack.Add(module);
        foreach (var request in module.Code.RequestedModules)
        {
            var required = module.Imported(request);
            index = InnerModuleLinking(required, stack, index);
            if (required.Status == ModuleStatus.Linking)
                module.DfsAncestorIndex = Math.Min(module.DfsAncestorIndex, required.DfsAncestorIndex);
        }
        module.InitializeEnvironment();
        if (module.DfsAncestorIndex == module.DfsIndex)
        {
            ModuleRecord done;
            do
            {
                done = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                done.Status = ModuleStatus.Linked;
            }
            while (done != module);
        }
        return index;
    }

    /// <summary>InitializeEnvironment (§16.2.1.6.4): imports pointed at their exporters, functions made, vars undefined.</summary>
    void InitializeEnvironment()
    {
        foreach (var e in Code.IndirectExports)
            if (ResolveExport(e.ExportName) is not { } r || r == Ambiguous)
                throw JsException.SyntaxError($"The requested module '{e.Request.Specifier}' does not provide an export named '{e.ImportName ?? e.ExportName}'");
        foreach (var (request, slot) in Code.NamespaceImports)
            Env[slot] = Imported(request).Namespace();
        foreach (var import in Code.Imports)
        {
            var imported = Imported(import.Request);
            var resolution = imported.ResolveExport(import.ImportName);
            if (resolution is not { } r || r == Ambiguous)
                throw JsException.SyntaxError(resolution == Ambiguous
                    ? $"The requested module '{import.Request.Specifier}' contains conflicting star exports for name '{import.ImportName}'"
                    : $"The requested module '{import.Request.Specifier}' does not provide an export named '{import.ImportName}'");
            if (r.Slot < 0)
            {
                import.Cell.Env = [r.Module.Namespace()];
                import.Cell.Slot = 0;
            }
            else
            {
                import.Cell.Env = r.Module.Env;
                import.Cell.Slot = r.Slot;
            }
        }
        foreach (var (slot, kind, function, name) in Code.Slots)
        {
            switch (kind)
            {
                case ModuleSlotKind.Var:
                    Env[slot] = JsValue.Undefined;
                    break;
                case ModuleSlotKind.Function:
                    Env[slot] = Op.MakeFunction(function, Env, Realm, name);
                    break;
            }
        }
    }

    // ---- evaluation (§16.2.1.6.1.3 Evaluate, with top-level await)

    static long asyncEvaluationCounter;

    /// <summary>Evaluate: a promise settled when the module and its dependencies have run.</summary>
    public PromiseObject Evaluate()
    {
        var previous = Realm.CurrentOrNull;
        Realm.Current = Realm;
        try
        {
            return EvaluateInRealm();
        }
        finally
        {
            Realm.Current = previous;
        }
    }

    PromiseObject EvaluateInRealm()
    {
        var module = this;
        if (module.Status is ModuleStatus.EvaluatingAsync or ModuleStatus.Evaluated)
            module = module.CycleRoot ?? module;
        if (module.TopLevelCapability is { } existing)
            return (PromiseObject)existing.Promise;
        var stack = new List<ModuleRecord>();
        var capability = module.TopLevelCapability = Promises.NewPromiseCapability(Realm);
        try
        {
            InnerModuleEvaluation(module, stack, 0);
            if (!module.AsyncEvaluation)
                capability.Resolve(JsValue.Undefined);
        }
        catch (JsException e)
        {
            var error = e.GetValue(Realm);
            foreach (var m in stack)
            {
                m.Status = ModuleStatus.Evaluated;
                m.EvaluationError = error;
            }
            capability.Reject(error);
        }
        return (PromiseObject)capability.Promise;
    }

    static int InnerModuleEvaluation(ModuleRecord module, List<ModuleRecord> stack, int index)
    {
        if (module.Status is ModuleStatus.EvaluatingAsync or ModuleStatus.Evaluated)
            return module.EvaluationError is { } error ? throw new JsException(error) : index;
        if (module.Status == ModuleStatus.Evaluating)
            return index;
        module.Status = ModuleStatus.Evaluating;
        module.DfsIndex = module.DfsAncestorIndex = index++;
        module.PendingAsyncDependencies = 0;
        stack.Add(module);
        foreach (var request in module.Code.RequestedModules)
        {
            var required = module.Imported(request);
            index = InnerModuleEvaluation(required, stack, index);
            if (required.Status == ModuleStatus.Evaluating)
                module.DfsAncestorIndex = Math.Min(module.DfsAncestorIndex, required.DfsAncestorIndex);
            else
            {
                required = required.CycleRoot ?? required;
                if (required.EvaluationError is { } error)
                    throw new JsException(error);
            }
            if (required.AsyncEvaluation)
            {
                module.PendingAsyncDependencies++;
                required.AsyncParentModules.Add(module);
            }
        }
        if (module.PendingAsyncDependencies > 0 || module.Code.HasTopLevelAwait)
        {
            module.AsyncEvaluation = true;
            module.AsyncEvaluationOrder = ++asyncEvaluationCounter;
            if (module.PendingAsyncDependencies == 0)
                ExecuteAsyncModule(module);
        }
        else
            module.Execute();
        if (module.DfsAncestorIndex == module.DfsIndex)
        {
            ModuleRecord done;
            do
            {
                done = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                done.Status = done.AsyncEvaluation ? ModuleStatus.EvaluatingAsync : ModuleStatus.Evaluated;
                done.CycleRoot = module;
            }
            while (done != module);
        }
        return index;
    }

    /// <summary>ExecuteModule without top-level await: the body runs to its end now.</summary>
    void Execute()
    {
        if (Code.Body is null)
            return;
        MakeBody().Call0(JsValue.Undefined);
    }

    ScriptFunction MakeBody() => new(Shape.Root(Realm.FunctionPrototype, 0), Realm, Code.Body, Env);

    /// <summary>ExecuteAsyncModule: the body is an async function; its promise settles the module.</summary>
    static void ExecuteAsyncModule(ModuleRecord module)
    {
        JsValue result;
        try
        {
            result = module.MakeBody().Call0(JsValue.Undefined);
        }
        catch (JsException e)
        {
            AsyncModuleExecutionRejected(module, e.GetValue(module.Realm));
            return;
        }
        Promises.PerformPromiseThen((PromiseObject)result.O,
            _ => AsyncModuleExecutionFulfilled(module),
            e => AsyncModuleExecutionRejected(module, e));
    }

    static void GatherAvailableAncestors(ModuleRecord module, List<ModuleRecord> execList)
    {
        foreach (var m in module.AsyncParentModules)
        {
            if (execList.Contains(m) || (m.CycleRoot ?? m).EvaluationError is not null)
                continue;
            if (--m.PendingAsyncDependencies == 0)
            {
                execList.Add(m);
                if (!m.Code.HasTopLevelAwait)
                    GatherAvailableAncestors(m, execList);
            }
        }
    }

    static void AsyncModuleExecutionFulfilled(ModuleRecord module)
    {
        if (module.Status == ModuleStatus.Evaluated)
            return;
        module.AsyncEvaluation = false;
        module.Status = ModuleStatus.Evaluated;
        module.TopLevelCapability?.Resolve(JsValue.Undefined);
        var execList = new List<ModuleRecord>();
        GatherAvailableAncestors(module, execList);
        execList.Sort((a, b) => a.AsyncEvaluationOrder.CompareTo(b.AsyncEvaluationOrder));
        foreach (var m in execList)
        {
            if ((m.CycleRoot ?? m).EvaluationError is not null)
                continue;
            if (m.Code.HasTopLevelAwait)
            {
                ExecuteAsyncModule(m);
                continue;
            }
            try
            {
                m.Execute();
            }
            catch (JsException e)
            {
                AsyncModuleExecutionRejected(m, e.GetValue(m.Realm));
                continue;
            }
            m.AsyncEvaluation = false;
            m.Status = ModuleStatus.Evaluated;
            m.TopLevelCapability?.Resolve(JsValue.Undefined);
        }
    }

    static void AsyncModuleExecutionRejected(ModuleRecord module, JsValue error)
    {
        if (module.Status == ModuleStatus.Evaluated)
            return;
        module.EvaluationError = error;
        module.Status = ModuleStatus.Evaluated;
        module.AsyncEvaluation = false;
        // The module's own promise first, then its parents' (test262's rejection-order.js).
        module.TopLevelCapability?.Reject(error);
        foreach (var m in module.AsyncParentModules)
            AsyncModuleExecutionRejected(m, error);
    }

    // ---- dynamic import (§13.3.10.1 EvaluateImportCall, §16.2.1.11 ContinueDynamicImport)

    /// <summary><c>import(specifier, options)</c> from code whose module (or script base URL) is the referrer.</summary>
    public static JsValue DynamicImport(Realm realm, string referrerUrl, JsValue specifier, JsValue options)
    {
        var capability = Promises.NewPromiseCapability(realm);
        ModuleRequest request;
        try
        {
            string text = Conversions.ToString(specifier);
            var type = ModuleType.JavaScript;
            if (!options.IsUndefined)
            {
                if (options.O is not JsObject o)
                    throw JsException.TypeError("The second argument of import() must be an object");
                var with = o.Get("with");
                if (!with.IsUndefined)
                {
                    if (with.O is not JsObject attributes)
                        throw JsException.TypeError("The 'with' option of import() must be an object");
                    foreach (var key in ObjectBuiltins.EnumerableOwn(attributes))
                    {
                        var value = attributes.Get(key);
                        if (value.O is not string s)
                            throw JsException.TypeError("Import attribute values must be strings");
                        if ((string)key == "type")
                            type = s == "json" ? ModuleType.Json : throw JsException.TypeError($"Unsupported module type '{s}'");
                    }
                }
            }
            request = new ModuleRequest(text, type);
        }
        catch (JsException e)
        {
            capability.Reject(e.GetValue(realm));
            return new JsValue(capability.Promise);
        }
        HostLoadImportedModule(realm, referrerUrl, request, result => ContinueDynamicImport(capability, result));
        return new JsValue(capability.Promise);
    }

    static void ContinueDynamicImport(PromiseCapability capability, LoadResult result)
    {
        if (result.Module is not { } module)
        {
            capability.Reject(result.Error);
            return;
        }
        Promises.PerformPromiseThen(module.LoadRequestedModules(),
            _ =>
            {
                try
                {
                    module.Link();
                }
                catch (JsException e)
                {
                    capability.Reject(e.GetValue(module.Realm));
                    return;
                }
                Promises.PerformPromiseThen(module.Evaluate(),
                    _ => capability.Resolve(module.Namespace()),
                    capability.Reject);
            },
            capability.Reject);
    }
}
