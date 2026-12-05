using System.Threading.Channels;
using RoomFlow.Core;
using RoomFlow.WindowsAudio;

namespace RoomFlow.Tests;

public sealed class GuardianControlTests
{
    [Fact]
    public async Task ActualControlLoopDetectsDisconnectWhileRoutingCommitIsStillRunning()
    {
        var (clientPipe, serverPipe) = MemoryPipe.Pair();
        var backend = new Routing();
        Task helper = GuardianPipe.RunControlAsync(serverPipe, new Lifetime(), new Lifetime(), backend, default);
        await using var client = new GuardianRoutingClient(clientPipe, new Lifetime());
        var lease = await client.PrepareAsync(default);
        Task commit = client.CommitAsync(lease, default);
        await backend.Committing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await client.DisposeAsync();
        await backend.CancelObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Native COM may not honor cancellation immediately: rollback cannot race it.
        Assert.Equal(0, backend.Restores);
        backend.Release.TrySetResult();
        await Assert.ThrowsAnyAsync<IOException>(() => commit.WaitAsync(TimeSpan.FromSeconds(5)));
        await helper.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, backend.Restores);
        Assert.False(backend.Changed);
    }

    private sealed class Lifetime : IGuardianLifetime
    {
        public Task Ended { get; } = new TaskCompletionSource().Task;
    }
    private sealed class Routing : IAudioRouting
    {
        public TaskCompletionSource Committing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancelObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Restores { get; private set; }
        public bool Changed { get; private set; }
        public Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken) => Task.FromResult(new RoutingLease(Guid.NewGuid(), "capture"));
        public async Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken)
        {
            Changed = true;
            using var registration = cancellationToken.Register(() => CancelObserved.TrySetResult());
            Committing.TrySetResult();
            await Release.Task;
        }
        public Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken)
        {
            Restores++;
            Changed = false;
            return Task.CompletedTask;
        }
        public Task RecoverAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // Memory-only duplex byte stream. This exercises the actual helper/control
    // protocol and cancellation ordering without opening an OS pipe or process.
    internal sealed class MemoryPipe(Channel<byte[]> incoming, Channel<byte[]> outgoing) : Stream
    {
        private byte[]? _current;
        private int _offset;
        public static (MemoryPipe Client, MemoryPipe Server) Pair()
        {
            var a = Channel.CreateUnbounded<byte[]>();
            var b = Channel.CreateUnbounded<byte[]>();
            return (new(a, b), new(b, a));
        }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_current is null || _offset == _current.Length)
            {
                if (!await incoming.Reader.WaitToReadAsync(cancellationToken)) return 0;
                if (!incoming.Reader.TryRead(out _current)) continue;
                _offset = 0;
            }
            int count = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;
            return count;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!outgoing.Writer.TryWrite(buffer.ToArray())) throw new IOException("The memory peer disconnected.");
            return ValueTask.CompletedTask;
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            outgoing.Writer.TryComplete();
            incoming.Writer.TryComplete();
            base.Dispose(disposing);
        }
    }
}
