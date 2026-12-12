namespace BlazorNative.Browser.Web.Network;

/// <summary>A response body that, read to its end, gives what it read to the cache; read in part or past the limit, it gives nothing.</summary>
internal sealed class CachingStream(Stream inner, long limit, Action<byte[]> complete) : Stream
{
    private MemoryStream _copy = new MemoryStream();

    public override int Read(byte[] buffer, int offset, int count) => Took(buffer.AsSpan(offset, inner.Read(buffer, offset, count)));

    public override int Read(Span<byte> buffer) => Took(buffer[..inner.Read(buffer)]);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default)
    {
        int read = await inner.ReadAsync(buffer, cancellation).ConfigureAwait(false);
        return Took(buffer.Span[..read]);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellation)
        => ReadAsync(buffer.AsMemory(offset, count), cancellation).AsTask();

    private int Took(ReadOnlySpan<byte> read)
    {
        if (_copy == null)
            return read.Length;
        if (read.Length == 0)
        {
            byte[] bytes = _copy.ToArray();
            _copy = null;
            complete(bytes);
        }
        else if (_copy.Length + read.Length > limit)
            _copy = null;
        else
            _copy.Write(read);
        return read.Length;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A body stream that disposes the response it came with, which returns the connection to its origin's pool.</summary>
internal sealed class OwningStream(Stream inner, IDisposable owner) : Stream
{
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

    public override int Read(Span<byte> buffer) => inner.Read(buffer);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default) => inner.ReadAsync(buffer, cancellation);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellation) => inner.ReadAsync(buffer, offset, count, cancellation);

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            owner.Dispose();
        }
        base.Dispose(disposing);
    }
}
