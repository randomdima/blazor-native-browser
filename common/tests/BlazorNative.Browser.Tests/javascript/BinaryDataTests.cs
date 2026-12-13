using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>ArrayBuffer, typed arrays and DataView through compiled code's element fast paths, and the span API host
/// code (the DOM bindings) reads and writes their bytes with, in place.</summary>
public class BinaryDataTests
{
    static (Realm, JsValue) Run(string source)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        return (realm, ScriptCompiler.Evaluate(realm, source, new CompileOptions()));
    }

    [Theory]
    [InlineData("var a = new Uint8Array(4); for (var i = 0; i < 6; i++) a[i] = i * 100; a.join()", "0,100,200,44")]
    [InlineData("var a = new Uint8ClampedArray([300, -5, 1.5, 2.5]); a.join()", "255,0,2,2")]
    [InlineData("var a = new Float32Array([1.1]); a[-0] + ',' + a['-0'] + ',' + a[1] + ',' + ('1' in a)", "1.100000023841858,undefined,undefined,false")]
    [InlineData("var b = new ArrayBuffer(8); new DataView(b).setInt32(0, 0x01020304); new Uint8Array(b).join()", "1,2,3,4,0,0,0,0")]
    [InlineData("var b = new ArrayBuffer(2, { maxByteLength: 8 }); var a = new Uint16Array(b); b.resize(8); a[3] = 7; a.length + ',' + a[3]", "4,7")]
    [InlineData("var b = new ArrayBuffer(4); var c = b.transfer(); b.detached + ',' + b.byteLength + ',' + c.byteLength", "true,0,4")]
    [InlineData("var a = Float64Array.of(3, NaN, -0, 0, -1).sort(); Object.is(a[1], -0) + ',' + a.join()", "true,-1,0,0,3,NaN")]
    // Compiled code's inline element path: in range, out of range, and after the buffer is detached by a transfer.
    [InlineData("var a = new Float64Array([1.5, 2.5]); var s = 0; for (var i = 0; i < 3; i++) s += a[i] || 0; a[5] = 1; a[1] = '4'; s += a[1]; a.buffer.transfer(); s + ',' + a[0] + ',' + a.length", "8,undefined,0")]
    public void Script(string source, string expected) => Assert.Equal(expected, Conversions.ToDisplayString(Run(source).Item2));

    [Fact]
    public void HostWritesSeenByScript()
    {
        var (realm, f) = Run("(function (a) { return a[0] + a[1]; })");
        var ta = TypedArrayObject.Create(realm, TypedArrayKind.Int32, 2);
        ta.AsSpan<int>()[0] = 40;
        ta.AsSpan<int>()[1] = 2;
        Assert.Equal(42, Operators.Call(f, JsValue.Undefined, [ta]).D);
    }

    [Fact]
    public void ScriptWritesSeenByHostWithoutCopy()
    {
        var bytes = new byte[4];
        var (realm, f) = Run("(function (b) { new Uint8Array(b, 1, 2).fill(9); })");
        var buffer = ArrayBufferObject.Create(realm, bytes);
        Operators.Call(f, JsValue.Undefined, [buffer]);
        Assert.Equal([0, 9, 9, 0], bytes);
        Assert.Equal(4, buffer.Bytes.Length);
    }
}
