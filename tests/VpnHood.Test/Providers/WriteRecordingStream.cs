namespace VpnHood.Test.Providers;

// A connection's stream for a reply's test: it reads the request given, then as ended by its peer, and keeps each write
// apart, as a TLS stream sends each write in records of its own
public class WriteRecordingStream(byte[] request) : Stream
{
    private readonly MemoryStream _request = new(request);
    private readonly List<ReadOnlyMemory<byte>> _writes = [];

    public IReadOnlyList<ReadOnlyMemory<byte>> Writes => _writes;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();

    public override long Position {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => _request.Read(buffer, offset, count);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        return _request.ReadAsync(buffer, cancellationToken);
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        _writes.Add(buffer.AsSpan(offset, count).ToArray());
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _writes.Add(buffer.ToArray());
        return ValueTask.CompletedTask;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _request.Dispose();

        base.Dispose(disposing);
    }
}
