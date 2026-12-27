namespace BlazorNative.Browser.JavaScript;

/// <summary>Which own properties a closure has besides <c>length</c> and <c>name</c>, and which intrinsic it inherits from.</summary>
enum ClosureForm : byte
{
    Unknown,
    /// <summary>An arrow function, method, getter or setter: no other property.</summary>
    Plain,
    Async,
    // From here on with a prototype property.
    /// <summary>A sloppy <c>function</c>: <c>arguments</c>, <c>caller</c> and <c>prototype</c>.</summary>
    Sloppy,
    Strict,
    Generator,
    AsyncGenerator,
}

/// <summary>A realm's shapes of closures, by <see cref="ClosureForm"/>: before their own properties are made
/// (<see cref="ShapeKind.Closure"/>) and after (<see cref="ScriptFunction.Settle"/>).</summary>
sealed class ClosureShapes(Realm realm)
{
    readonly Shape[] unsettled = new Shape[(int)ClosureForm.AsyncGenerator + 1], settled = new Shape[(int)ClosureForm.AsyncGenerator + 1];
    Shape prototypeShape;

    /// <summary>A function's new <c>prototype</c> object's, with its <c>constructor</c>.</summary>
    public Shape PrototypeShape => prototypeShape ??= Shape.Root(realm.ObjectPrototype, 2).With("constructor", PropertyFlags.Hidden);

    public static ClosureForm FormOf(FunctionCode code) =>
        code.IsGenerator ? code.IsAsync ? ClosureForm.AsyncGenerator : ClosureForm.Generator
            : code.IsAsync ? ClosureForm.Async
            : code.Kind != FunctionKind.Normal ? ClosureForm.Plain
            : code.Strict ? ClosureForm.Strict : ClosureForm.Sloppy;

    public Shape Unsettled(ClosureForm form) => unsettled[(int)form] ?? MakeUnsettled(form);

    /// <summary>One shape for every form of one prototype, so a site calling <c>f.call</c> sees one.</summary>
    Shape MakeUnsettled(ClosureForm form)
    {
        var shape = form is ClosureForm.Sloppy or ClosureForm.Strict ? Unsettled(ClosureForm.Plain) : Shape.NewClosure(PrototypeOf(form));
        return unsettled[(int)form] = shape;
    }

    public Shape Settled(ClosureForm form) => settled[(int)form] ??= MakeSettled(form);

    Shape MakeSettled(ClosureForm form)
    {
        var shape = Shape.Root(PrototypeOf(form), 0).With("length", PropertyFlags.Configurable).With("name", PropertyFlags.Configurable);
        // Sloppy functions' own legacy properties, as web engines define them (null: no caller is exposed), instead of
        // %Function.prototype%'s throwing accessors (Tech-Debt J9).
        if (form == ClosureForm.Sloppy)
            shape = shape.With("arguments", PropertyFlags.None).With("caller", PropertyFlags.None);
        return form >= ClosureForm.Sloppy ? shape.With("prototype", PropertyFlags.Writable) : shape;
    }

    JsObject PrototypeOf(ClosureForm form) => form switch
    {
        ClosureForm.Async => realm.AsyncFunctionPrototype,
        ClosureForm.Generator => realm.GeneratorFunctionPrototype,
        ClosureForm.AsyncGenerator => realm.AsyncGeneratorFunctionPrototype,
        _ => realm.FunctionPrototype,
    };
}
