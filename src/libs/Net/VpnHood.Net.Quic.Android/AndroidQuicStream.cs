using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Quic;
using VpnHood.Net.Quic.Android.Interop;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using static Microsoft.Quic.MsQuic;

namespace VpnHood.Net.Quic.Android;

/// <summary>
/// Adapts a single MsQuic stream to a <see cref="Stream"/>. Inbound data delivered by msquic
/// RECEIVE callback is copied into a <see cref="Pipe"/> that <see cref="ReadAsync(Memory{byte},CancellationToken)"/>
/// drains, up to <see cref="ReceiveBufferLimit"/>: past it the stream's receive events stop until the reader has made
/// room, so the stream's flow control holds the sender. Writes are issued via StreamSend and await it until
/// SEND_COMPLETE (backpressure). Pointer work is confined to <c>unsafe</c> members so the async members compile.
/// </summary>
internal sealed class AndroidQuicStream : Stream
{
    // The most received bytes held for the reader, as much as System.Net.Quic holds. Beyond it MsQuic keeps what
    // arrives, within the stream's flow-control window, which then stops the peer.
    private const int ReceiveBufferLimit = 64 * 1024;

    // How long a disposed stream's close waits for its peer to take the end, before it aborts the stream
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(2);

    // Held around every use of the stream's handle outside its callbacks: a send or a resumed receive never uses it
    // while the close releases it, or after. The callbacks StreamClose may wait for never take it.
    private readonly Lock _handleLock = new();
    private unsafe QUIC_HANDLE* _stream;
    private GCHandle _gch;

    // Never pauses its writer: the limit above bounds it, so a flush always completes at once
    private readonly Pipe _recvPipe = new(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0,
        useSynchronizationContext: false));
    private readonly ConcurrentDictionary<IntPtr, TaskCompletionSource> _pendingSends = new();

    // SHUTDOWN_COMPLETE, the stream's last event: StreamClose before it resets the stream, and after it waits for nothing
    private readonly TaskCompletionSource _shutdownComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The end of the close the disposal starts, which DisposeAsync waits for: the handle's close, or the end of the
    // wait after the abort without MsQuic's report of the shutdown, so it comes within the two waits' limits
    private readonly TaskCompletionSource _closeEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _receiveBufferedBytes; // in the pipe, not read yet
    private int _receivePaused; // 1 while MsQuic holds the receive events back, as a receive took less than it was given
    private bool _disposed;

    // The pipe's reader is the reading side's, and is completed once, so the pipe gives its buffers back: by the
    // disposal where no read is under way, else by that read once it has copied and advanced
    private readonly Lock _readLock = new();
    private bool _isReading;
    private bool _isReaderCompleted;

    // room to take up the receive events again: at half the limit, so a slow reader does not resume them per read
    private bool HasReceiveRoom => Interlocked.Read(ref _receiveBufferedBytes) <= ReceiveBufferLimit / 2;

    private AndroidQuicStream()
    {
    }

    /// <summary>Opens a new client-initiated bidirectional stream on the given connection.</summary>
    public static unsafe AndroidQuicStream OpenOutbound(QUIC_HANDLE* connection)
    {
        var stream = new AndroidQuicStream();
        stream._gch = GCHandle.Alloc(stream);
        try {
            QUIC_HANDLE* handle = null;
            ThrowIfFailure(MsQuicApi.Table->StreamOpen(connection, QUIC_STREAM_OPEN_FLAGS.NONE,
                &StreamCallback, (void*)GCHandle.ToIntPtr(stream._gch), &handle));
            stream._stream = handle;
            ThrowIfFailure(MsQuicApi.Table->StreamStart(handle, QUIC_STREAM_START_FLAGS.IMMEDIATE));
            return stream;
        }
        catch {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Adopts a peer-initiated stream handle (sets our callback on it).</summary>
    public static unsafe AndroidQuicStream FromInbound(QUIC_HANDLE* handle)
    {
        var stream = new AndroidQuicStream { _stream = handle };
        stream._gch = GCHandle.Alloc(stream);
        MsQuicApi.Table->SetCallbackHandler(handle,
            (delegate* unmanaged[Cdecl]<QUIC_HANDLE*, void*, QUIC_STREAM_EVENT*, int>)&StreamCallback,
            (void*)GCHandle.ToIntPtr(stream._gch));
        return stream;
    }

    // Only the inbound queue calls this, before ownership passes to an accepting caller. Its atomic
    // disposal guard also prevents a second cleanup from closing the same native handle.
    public void Discard()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // The queue is closed only during connection shutdown. Its close will complete the stream shutdown as well if
        // MsQuic could not allocate this separate abort operation.
        if (!_shutdownComplete.Task.IsCompleted)
            Abort();

        CompleteReaderUnlessReading();
        StartClose();
        base.Dispose(true);
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        BeginRead();
        try {
            var result = await _recvPipe.Reader.ReadAsync(cancellationToken).Vhc();
            var seq = result.Buffer;
            if (result.IsCanceled) {
                // the disposal ends a read under way, which takes nothing
                _recvPipe.Reader.AdvanceTo(seq.Start);
                throw new ObjectDisposedException(GetType().FullName);
            }

            if (seq.IsEmpty && result.IsCompleted) {
                _recvPipe.Reader.AdvanceTo(seq.End);
                return 0; // EOF
            }

            var n = (int)Math.Min(seq.Length, buffer.Length);
            seq.Slice(0, n).CopyTo(buffer.Span);
            _recvPipe.Reader.AdvanceTo(seq.GetPosition(n));

            // room again for what MsQuic holds back: its receive events go on
            Interlocked.Add(ref _receiveBufferedBytes, -n);
            if (HasReceiveRoom && Interlocked.CompareExchange(ref _receivePaused, 0, 1) == 1)
                ResumeReceive();

            return n;
        }
        finally {
            EndRead();
        }
    }

    // One read at a time, as a stream allows: a second one is refused before it takes the reading side, as its end
    // would give that side up under the first one's copy, and the disposal would complete the reader there
    private void BeginRead()
    {
        lock (_readLock) {
            ObjectDisposedException.ThrowIf(_disposed || _isReaderCompleted, this);
            if (_isReading)
                throw new InvalidOperationException("Another read is under way on this stream.");

            _isReading = true;
        }
    }

    private void EndRead()
    {
        lock (_readLock) {
            _isReading = false;
            if (!_disposed || _isReaderCompleted)
                return;

            _isReaderCompleted = true;
        }

        _recvPipe.Reader.Complete();
    }

    private void CompleteReaderUnlessReading()
    {
        lock (_readLock) {
            if (_isReading || _isReaderCompleted)
                return;

            _isReaderCompleted = true;
        }

        _recvPipe.Reader.Complete();
    }

    private unsafe void ResumeReceive()
    {
        int status;
        lock (_handleLock) {
            if (_disposed || _stream == null)
                return; // disposed meanwhile: nothing more to receive

            status = MsQuicApi.Table->StreamReceiveSetEnabled(_stream, 1);
        }

        // a stream whose receives stay off would stall its reader for good: the reader gets the error instead
        if (StatusFailed(status))
            _recvPipe.Writer.Complete(new IOException($"Could not resume the QUIC stream's receives. status=0x{(uint)status:x}"));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().VhWaitSync();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return;

        cancellationToken.ThrowIfCancellationRequested();
        var tcs = PostSend(buffer.Span);
        await using var reg = cancellationToken.Register(static state => {
            if (state is TaskCompletionSource completion)
                completion.TrySetCanceled();
        }, tcs);
        await tcs.Task.Vhc(); // completed on SEND_COMPLETE
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) =>
        WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().VhWaitSync();

    // One native block holds [QUIC_BUFFER][data] so both survive until SEND_COMPLETE.
    private unsafe TaskCompletionSource PostSend(ReadOnlySpan<byte> data)
    {
        var len = data.Length;
        var block = (byte*)NativeMemory.Alloc((nuint)(sizeof(QUIC_BUFFER) + len));
        var qb = (QUIC_BUFFER*)block;
        var dataPtr = block + sizeof(QUIC_BUFFER);
        data.CopyTo(new Span<byte>(dataPtr, len));
        qb->Length = (uint)len;
        qb->Buffer = dataPtr;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int status;
        lock (_handleLock) {
            // not on a handle the disposal has closed, or is closing
            if (_disposed || _stream == null) {
                NativeMemory.Free(block);
                throw new ObjectDisposedException(nameof(AndroidQuicStream));
            }

            _pendingSends[(IntPtr)block] = tcs;
            status = MsQuicApi.Table->StreamSend(_stream, qb, 1, QUIC_SEND_FLAGS.NONE, block);
        }

        if (StatusFailed(status)) {
            _pendingSends.TryRemove((IntPtr)block, out _);
            NativeMemory.Free(block);
            ThrowIfFailure(status);
        }
        return tcs;
    }

    private unsafe int OnEvent(QUIC_STREAM_EVENT* evt)
    {
        switch (evt->Type) {
            case QUIC_STREAM_EVENT_TYPE.RECEIVE:
                return OnReceive(evt);

            case QUIC_STREAM_EVENT_TYPE.SEND_COMPLETE:
                var ctx = (IntPtr)evt->SEND_COMPLETE.ClientContext;
                if (_pendingSends.TryRemove(ctx, out var tcs)) {
                    if (evt->SEND_COMPLETE.Canceled != 0)
                        tcs.TrySetException(new IOException("QUIC send was canceled."));
                    else
                        tcs.TrySetResult();
                }
                if (ctx != IntPtr.Zero)
                    NativeMemory.Free((void*)ctx);
                break;

            case QUIC_STREAM_EVENT_TYPE.PEER_SEND_SHUTDOWN:
                _recvPipe.Writer.Complete(); // EOF for the reader
                break;

            case QUIC_STREAM_EVENT_TYPE.PEER_SEND_ABORTED:
                _recvPipe.Writer.Complete(new IOException(
                    $"QUIC peer aborted send. error=0x{evt->PEER_SEND_ABORTED.ErrorCode:x}"));
                break;

            case QUIC_STREAM_EVENT_TYPE.SHUTDOWN_COMPLETE:
                _recvPipe.Writer.Complete();
                FailPendingSends();
                break;
        }
        return QUIC_STATUS_SUCCESS;
    }

    // Takes what fits under the limit and tells MsQuic how much that was. Less than it was given stops the stream's
    // receive events until the reader has made room (ReadAsync), as System.Net.Quic does it: what MsQuic then keeps
    // fills the stream's flow-control window, and the peer stops sending.
    private unsafe int OnReceive(QUIC_STREAM_EVENT* evt)
    {
        ref var receive = ref evt->RECEIVE;
        var room = ReceiveBufferLimit - Interlocked.Read(ref _receiveBufferedBytes);
        long taken = 0;
        for (uint i = 0; i < receive.BufferCount && taken < room; i++) {
            var buffer = receive.Buffers[i];
            var length = (int)Math.Min(buffer.Length, room - taken);
            if (length == 0)
                continue;

            new ReadOnlySpan<byte>(buffer.Buffer, length).CopyTo(_recvPipe.Writer.GetSpan(length));
            _recvPipe.Writer.Advance(length);
            taken += length;
        }

        if (taken > 0) {
            Interlocked.Add(ref _receiveBufferedBytes, taken);
            _ = _recvPipe.Writer.FlushAsync(); // wakes the reader; complete at once, as the pipe never pauses its writer
        }

        if ((ulong)taken == receive.TotalBufferLength)
            return QUIC_STATUS_SUCCESS;

        // The rest stays with MsQuic. The reader takes the events up again once it has made room; where it made that
        // room just now, before the mark below, it found nothing to take up, and they go on from here.
        receive.TotalBufferLength = (ulong)taken;
        Volatile.Write(ref _receivePaused, 1);
        return HasReceiveRoom && Interlocked.CompareExchange(ref _receivePaused, 0, 1) == 1
            ? QUIC_STATUS_CONTINUE
            : QUIC_STATUS_SUCCESS;
    }

    private void FailPendingSends()
    {
        foreach (var key in _pendingSends.Keys)
            if (_pendingSends.TryRemove(key, out var tcs))
                tcs.TrySetException(new IOException("QUIC stream shut down."));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int StreamCallback(QUIC_HANDLE* stream, void* ctx, QUIC_STREAM_EVENT* evt)
    {
        if (GCHandle.FromIntPtr((IntPtr)ctx).Target is not AndroidQuicStream self)
            return QUIC_STATUS_SUCCESS;
        try {
            return self.OnEvent(evt);
        }
        catch {
            return QUIC_STATUS_SUCCESS;
        }
        finally {
            if (evt->Type == QUIC_STREAM_EVENT_TYPE.SHUTDOWN_COMPLETE)
                self._shutdownComplete.TrySetResult();
        }
    }

    // Off the disposing thread and the native callback: StreamClose blocks until the stream's callbacks have drained,
    // and the shutdown event may have come already, so an await alone would not keep it off the callback's thread
    private void StartClose()
    {
        _ = Task.Run(CloseWhenShutDown);
    }

    // The handle goes after SHUTDOWN_COMPLETE, then the callbacks' handle, as no callback comes after that event
    private async Task CloseWhenShutDown()
    {
        try {
            // StreamClose before that event would hold this thread for as long as MsQuic's worker holds the stream: a
            // stream its abort has not ended yet is waited for on no thread, and DisposeAsync waits no longer
            if (HasHandle() && !await WaitForShutdownOrAbort().Vhc()) {
                VhLogger.Instance.LogError(
                    "AndroidQuic: a stream did not shut down after its abort; it is closed once it does.");

                _closeEnded.TrySetResult();
                await _shutdownComplete.Task.Vhc();
            }

            CloseResources();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "AndroidQuic: could not close a stream.");
        }
        finally {
            _closeEnded.TrySetResult();
        }
    }

    // the peer's taking of the stream's end within the limit, else MsQuic's abort, whose SHUTDOWN_COMPLETE needs no peer
    private async Task<bool> WaitForShutdownOrAbort()
    {
        if (await WaitForShutdown().Vhc())
            return true;

        VhLogger.Instance.LogDebug("AndroidQuic: a stream's end was not taken within {Timeout}; aborting it.",
            ShutdownTimeout);

        Abort();
        return await WaitForShutdown().Vhc();
    }

    private async Task<bool> WaitForShutdown()
    {
        try {
            await _shutdownComplete.Task.WaitAsync(ShutdownTimeout).Vhc();
            return true;
        }
        catch (TimeoutException) {
            return false;
        }
    }

    private unsafe bool HasHandle()
    {
        lock (_handleLock) {
            return _stream != null;
        }
    }

    // MsQuic's quick discard: SHUTDOWN_COMPLETE comes without waiting for the peer. MsQuic requires both abort flags
    // with IMMEDIATE, even for a receive-only stream
    private void Abort()
    {
        lock (_handleLock) {
            Shutdown(QUIC_STREAM_SHUTDOWN_FLAGS.ABORT_SEND | QUIC_STREAM_SHUTDOWN_FLAGS.ABORT_RECEIVE |
                     QUIC_STREAM_SHUTDOWN_FLAGS.IMMEDIATE);
        }
    }

    // under the handle lock
    private unsafe void Shutdown(QUIC_STREAM_SHUTDOWN_FLAGS flags)
    {
        if (_stream == null)
            return;

        var status = MsQuicApi.Table->StreamShutdown(_stream, flags, 0);
        if (StatusFailed(status))
            VhLogger.Instance.LogDebug("AndroidQuic: could not shut a stream down. Flags: {Flags}, Status: 0x{Status:x}",
                flags, (uint)status);
    }

    private unsafe void CloseResources()
    {
        lock (_handleLock) {
            if (_stream != null) {
                MsQuicApi.Table->StreamClose(_stream); // waits for nothing after SHUTDOWN_COMPLETE
                _stream = null;
            }
        }

        // the reader is the reading side's: a read may still be copying out of the pipe
        try { _recvPipe.Writer.Complete(); } catch { /* ignore */ }
        FailPendingSends();
        if (_gch.IsAllocated) _gch.Free();
    }

    // The quick close never waits: it ends the stream with its peer as System.Net.Quic's close does, a FIN after what was
    // written and the peer told to stop sending, ends what waits on the stream, and leaves the handle to its close
    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        lock (_handleLock) {
            Shutdown(QUIC_STREAM_SHUTDOWN_FLAGS.ABORT_RECEIVE);
            Shutdown(QUIC_STREAM_SHUTDOWN_FLAGS.GRACEFUL);
        }

        _recvPipe.Reader.CancelPendingRead();
        CompleteReaderUnlessReading();
        FailPendingSends();
        StartClose();
        base.Dispose(disposing);
    }

    // The waiting close (rule 13): the quick one, then its end, once the peer has taken the stream's end or the stream
    // was aborted after the limit, so a connection closed after it cuts nothing the stream sent
    public override async ValueTask DisposeAsync()
    {
        Dispose();
        await _closeEnded.Task.Vhc();
    }
}
