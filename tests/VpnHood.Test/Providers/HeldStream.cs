namespace VpnHood.Test.Providers;

// A connection's stream for a reply's test: it reads the request given, then waits for more until released, as a peer
// that sent a head and holds its body back; and takes each write, or holds it until it is canceled, as a reader that
// has stopped reading
public class HeldStream(byte[] request, bool isWriteHeld) : Stream
{
    private readonly MemoryStream _request = new(request);
    private readonly TaskCompletionSource _readRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _readHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _writeCount;

    public int WriteCount => Volatile.Read(ref _writeCount);

    // completes as a read after the request waits for more, as the drain of a body the peer holds back does
    public Task ReadHeld => _readHeld.Task;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();

    public override long Position {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    // the reads after the request end, as the peer's close
    public void ReleaseReads() => _readRelease.TrySetResult();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await _request.ReadAsync(buffer, cancellationToken);
        if (read > 0)
            return read;

        _readHeld.TrySetResult();
        await _readRelease.Task.WaitAsync(cancellationToken);
        return 0;
    }

    public override void Write(byte[] buffer, int offset, int count) =>
        WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        if (isWriteHeld)
            await Task.Delay(Timeout.Infinite, cancellationToken);

        Interlocked.Increment(ref _writeCount);
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) {
            _readRelease.TrySetResult();
            _request.Dispose();
        }

        base.Dispose(disposing);
    }
}
