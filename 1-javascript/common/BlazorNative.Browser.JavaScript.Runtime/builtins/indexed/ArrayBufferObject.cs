namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// An ArrayBuffer or SharedArrayBuffer (ECMA-262 §25.1, §25.2): a byte block, fixed-length or resizable up to
/// <see cref="MaxByteLength"/>. Host code reads and writes the bytes in place through <see cref="Bytes"/>.
/// </summary>
/// <remarks>
/// The block may be larger than <see cref="ByteLength"/> (a resizable buffer keeps its capacity when it shrinks); bytes
/// past the length are always zero, so growing within the capacity needs no clearing. A span from <see cref="Bytes"/>
/// stays valid until the buffer is detached or grows past its capacity, and no script runs while host code holds one.
/// </remarks>
public sealed class ArrayBufferObject : JsObject
{
    byte[] data;
    int byteLength;
    /// <summary>A SharedArrayBuffer's block and length, which every agent's buffer object over it shares.</summary>
    readonly SharedMemory shared;

    /// <summary>The most a resizable buffer may grow to; -1 for a fixed-length one.</summary>
    public readonly int MaxByteLength;

    internal ArrayBufferObject(Shape shape, byte[] data, int byteLength, int maxByteLength) : base(shape)
    {
        this.data = data;
        this.byteLength = byteLength;
        MaxByteLength = maxByteLength;
    }

    internal ArrayBufferObject(Shape shape, SharedMemory memory) : base(shape)
    {
        shared = memory;
        data = memory.Data;
        MaxByteLength = memory.MaxLength;
    }

    /// <summary>A SharedArrayBuffer of <paramref name="realm"/> over <paramref name="memory"/>: another agent's (a
    /// worker's) view of the same bytes, as postMessage hands a SharedArrayBuffer over.</summary>
    public static ArrayBufferObject CreateShared(Realm realm, SharedMemory memory) =>
        new(Shape.Root(realm.SharedArrayBufferPrototype, 0), memory);

    public bool IsShared => shared is not null;

    /// <summary>A SharedArrayBuffer's memory, to hand to another agent; null for an ArrayBuffer.</summary>
    public SharedMemory SharedMemory => shared;

    /// <summary>A new zeroed, fixed-length ArrayBuffer of <paramref name="realm"/>.</summary>
    public static ArrayBufferObject Create(Realm realm, int byteLength) =>
        new(Shape.Root(realm.ArrayBufferPrototype, 0), new byte[byteLength], byteLength, -1);

    /// <summary>A fixed-length ArrayBuffer over <paramref name="bytes"/>, not copied: the buffer owns the array from now on.</summary>
    public static ArrayBufferObject Create(Realm realm, byte[] bytes) =>
        new(Shape.Root(realm.ArrayBufferPrototype, 0), bytes, bytes.Length, -1);

    /// <summary>A copy of <paramref name="bytes"/> in a new fixed-length ArrayBuffer.</summary>
    public static ArrayBufferObject Create(Realm realm, ReadOnlySpan<byte> bytes) => Create(realm, bytes.ToArray());

    public bool IsDetached => data is null;
    public bool IsResizable => MaxByteLength >= 0;
    public int ByteLength => shared is null ? byteLength : shared.Length;

    /// <summary>The buffer's bytes, in place; empty once detached.</summary>
    public Span<byte> Bytes => data is null ? default : data.AsSpan(0, ByteLength);

    /// <summary>The buffer's bytes, in place, for asynchronous host code; empty once detached.</summary>
    public Memory<byte> Memory => data is null ? default : data.AsMemory(0, ByteLength);

    /// <summary>The block itself: views index it at their byte offset.</summary>
    internal byte[] Data => data;

    /// <summary>DetachArrayBuffer (§25.1.3.5); shared buffers cannot be detached.</summary>
    public void Detach()
    {
        if (IsShared)
            throw JsException.TypeError("Cannot detach a SharedArrayBuffer");
        data = null;
        byteLength = 0;
    }

    /// <summary>Takes the block for a transfer: the new buffer gets it without a copy when it fits.</summary>
    internal byte[] TakeForTransfer(int newByteLength)
    {
        var block = data;
        int old = byteLength;
        Detach();
        if (block.Length >= newByteLength)
        {
            if (newByteLength < old)
                block.AsSpan(newByteLength, old - newByteLength).Clear();
            return block;
        }
        var bigger = new byte[newByteLength];
        block.AsSpan(0, old).CopyTo(bigger);
        return bigger;
    }

    /// <summary>HostResizeArrayBuffer / HostGrowSharedArrayBuffer: the caller has checked the bounds.</summary>
    internal void Resize(int newByteLength)
    {
        if (shared is not null)
        {
            shared.Grow(newByteLength);
            return;
        }
        if (newByteLength > data.Length)
        {
            var grown = new byte[Math.Min(MaxByteLength, Math.Max(newByteLength, data.Length * 2))];
            data.AsSpan(0, byteLength).CopyTo(grown);
            data = grown;
        }
        else if (newByteLength < byteLength)
            data.AsSpan(newByteLength, byteLength - newByteLength).Clear();
        byteLength = newByteLength;
    }

    /// <summary>CreateByteDataBlock: a RangeError past what .NET can allocate in one array.</summary>
    internal static byte[] NewBlock(double byteLength)
    {
        if (byteLength > Array.MaxLength)
            throw JsException.RangeError("Array buffer allocation failed");
        try
        {
            return new byte[(int)byteLength];
        }
        catch (OutOfMemoryException)
        {
            throw JsException.RangeError("Array buffer allocation failed");
        }
    }
}

/// <summary>
/// A SharedArrayBuffer's memory (ECMA-262 §25.2): a block every agent's SharedArrayBuffer over it reads and writes, and
/// its length. A growable one is allocated at its maximum, so growing never moves the bytes another agent is using.
/// </summary>
public sealed class SharedMemory
{
    internal readonly byte[] Data;
    volatile int length;

    /// <summary>The most a growable memory may grow to; -1 for a fixed-length one.</summary>
    public readonly int MaxLength;

    /// <summary>A new zeroed memory of <paramref name="length"/> bytes, growable up to <paramref name="maxLength"/>
    /// (-1: fixed).</summary>
    public SharedMemory(int length, int maxLength = -1)
    {
        Data = new byte[maxLength >= 0 ? maxLength : length];
        this.length = length;
        MaxLength = maxLength;
    }

    public int Length => length;

    /// <summary>The bytes, in place, shared with every agent: access them as JavaScript does, through Atomics' lock
    /// where ordering matters.</summary>
    public Span<byte> Bytes => Data.AsSpan(0, length);

    /// <summary>HostGrowSharedArrayBuffer: lengths only grow.</summary>
    internal void Grow(int newLength)
    {
        lock (Data)
            if (newLength > length)
                length = newLength;
    }
}

/// <summary>
/// A view on an <see cref="ArrayBufferObject"/>: a typed array or a DataView. A view whose length tracks a resizable
/// buffer's (<see cref="IsLengthTracking"/>) covers the buffer from <see cref="ByteOffset"/> to its end; any view is out
/// of bounds once its range no longer fits the buffer.
/// </summary>
public abstract class ArrayBufferView : JsObject
{
    public ArrayBufferObject Buffer { get; internal set; }
    public int ByteOffset { get; internal set; }
    /// <summary>The fixed byte length; -1 when the view tracks its buffer's length.</summary>
    internal int FixedByteLength;

    protected ArrayBufferView(Shape shape) : base(shape) { }

    public bool IsLengthTracking => FixedByteLength < 0;

    /// <summary>IsTypedArrayOutOfBounds / IsViewOutOfBounds: detached, or the range no longer fits.</summary>
    public bool IsOutOfBounds
    {
        get
        {
            var b = Buffer;
            if (b.IsDetached)
                return true;
            int length = b.ByteLength;
            return ByteOffset > length || FixedByteLength >= 0 && ByteOffset + FixedByteLength > length;
        }
    }

    /// <summary>The bytes the view covers now; 0 when out of bounds.</summary>
    public virtual int ByteLength => IsOutOfBounds ? 0 : FixedByteLength >= 0 ? FixedByteLength : Buffer.ByteLength - ByteOffset;

    /// <summary>The view's bytes in its buffer, in place; empty when out of bounds.</summary>
    public Span<byte> Bytes => IsOutOfBounds ? default : Buffer.Data.AsSpan(ByteOffset, ByteLength);
}

/// <summary>A DataView (§25.3).</summary>
public sealed class DataViewObject(Shape shape) : ArrayBufferView(shape)
{
}
