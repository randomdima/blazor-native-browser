using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The generator, async function and async generator intrinsics (ECMA-262 §27.3–§27.7): the function kinds'
/// constructors and prototypes, and %GeneratorPrototype% and %AsyncGeneratorPrototype% with their methods.</summary>
static class GeneratorBuiltins
{
    public static void Install(Realm r)
    {
        var generatorProto = r.GeneratorPrototype = new JsObject(Shape.Root(r.IteratorPrototype, 0));
        r.GeneratorFunctionPrototype = DefineKind(r, "GeneratorFunction", "function*", generatorProto, static realm => realm.GeneratorFunctionPrototype);
        r.Method(generatorProto, "next", 1, (t, a) => Generators.Resume(t, GeneratorObject.ModeNext, Arg(a, 0), "Generator.prototype.next"));
        r.Method(generatorProto, "return", 1, (t, a) => Generators.Resume(t, GeneratorObject.ModeReturn, Arg(a, 0), "Generator.prototype.return"));
        r.Method(generatorProto, "throw", 1, (t, a) => Generators.Resume(t, GeneratorObject.ModeThrow, Arg(a, 0), "Generator.prototype.throw"));
        generatorProto.AddProperty(JsSymbol.ToStringTag, "Generator", PropertyFlags.Configurable);

        r.AsyncFunctionPrototype = DefineKind(r, "AsyncFunction", "async function", null, static realm => realm.AsyncFunctionPrototype);

        var asyncGeneratorProto = r.AsyncGeneratorPrototype = new JsObject(Shape.Root(r.AsyncIteratorPrototype, 0));
        r.AsyncGeneratorFunctionPrototype = DefineKind(r, "AsyncGeneratorFunction", "async function*", asyncGeneratorProto, static realm => realm.AsyncGeneratorFunctionPrototype);
        r.Method(asyncGeneratorProto, "next", 1, (t, a) => AsyncGenerators.Enqueue(r, t, GeneratorObject.ModeNext, Arg(a, 0)));
        r.Method(asyncGeneratorProto, "return", 1, (t, a) => AsyncGenerators.Enqueue(r, t, GeneratorObject.ModeReturn, Arg(a, 0)));
        r.Method(asyncGeneratorProto, "throw", 1, (t, a) => AsyncGenerators.Enqueue(r, t, GeneratorObject.ModeThrow, Arg(a, 0)));
        asyncGeneratorProto.AddProperty(JsSymbol.ToStringTag, "AsyncGenerator", PropertyFlags.Configurable);
    }

    /// <summary>A function kind's constructor (not global) and prototype: the prototype inherits Function.prototype and,
    /// for generators, links to the generator objects' prototype both ways.</summary>
    static JsObject DefineKind(Realm r, string name, string keyword, JsObject instancePrototype, Func<Realm, JsObject> fallback)
    {
        var proto = new JsObject(Shape.Root(r.FunctionPrototype, 0));
        NativeFunction ctor = null;
        ctor = new NativeFunction(r, name, 1,
            (_, a) => FunctionBuiltins.CreateDynamic(r, a, null, keyword, ctor, fallback),
            (a, nt) => FunctionBuiltins.CreateDynamic(r, a, nt, keyword, ctor, fallback),
            r.FunctionConstructor);
        ctor.AddProperty("prototype", new JsValue(proto), PropertyFlags.None);
        proto.AddProperty("constructor", new JsValue(ctor), PropertyFlags.Configurable);
        if (instancePrototype is not null)
        {
            proto.AddProperty("prototype", new JsValue(instancePrototype), PropertyFlags.Configurable);
            instancePrototype.AddProperty("constructor", new JsValue(proto), PropertyFlags.Configurable);
        }
        proto.AddProperty(JsSymbol.ToStringTag, name, PropertyFlags.Configurable);
        return proto;
    }
}
