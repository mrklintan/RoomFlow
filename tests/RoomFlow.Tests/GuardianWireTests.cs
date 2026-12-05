using System.Buffers.Binary;
using System.Text;
using RoomFlow.Core;
using RoomFlow.WindowsAudio;

namespace RoomFlow.Tests;

public sealed class GuardianWireTests
{
    [Fact]
    public async Task ClientUsesActualVersionedSequentialTransactionMessages()
    {
        Guid transaction = Guid.NewGuid();
        using var replies = new MemoryStream();
        await GuardianWire.WriteAsync(replies, new(1, 1, "prepare", transaction, "capture", null), default);
        await GuardianWire.WriteAsync(replies, new(1, 2, "commit", transaction, null, null), default);
        await GuardianWire.WriteAsync(replies, new(1, 3, "restore", Guid.Empty, null, null), default);
        var transport = new ScriptedStream(replies.ToArray());
        await using var client = new GuardianRoutingClient(transport, new Lifetime());
        var lease = await client.PrepareAsync(default);
        await client.CommitAsync(lease, default);
        await client.RestoreAsync(lease, default);
        transport.Written.Position = 0;
        var prepare = await GuardianWire.ReadAsync(transport.Written, default);
        var commit = await GuardianWire.ReadAsync(transport.Written, default);
        var restore = await GuardianWire.ReadAsync(transport.Written, default);
        Assert.Equal((1L, "prepare", Guid.Empty), (prepare.Sequence, prepare.Operation, prepare.Transaction));
        Assert.Equal((2L, "commit", transaction), (commit.Sequence, commit.Operation, commit.Transaction));
        Assert.Equal((3L, "restore", transaction), (restore.Sequence, restore.Operation, restore.Transaction));
        Assert.Null(commit.Endpoint);
    }

    [Theory]
    [InlineData("{\"Version\":1,\"Version\":1,\"Sequence\":1,\"Operation\":\"prepare\"}")]
    [InlineData("{\"Version\":1,\"Sequence\":1,\"Operation\":\"execute\"}")]
    [InlineData("{\"Version\":1,\"Sequence\":1,\"Operation\":\"prepare\",\"Unexpected\":true}")]
    [InlineData("{\"Version\":1,\"Sequence\":1,\"Operation\":\"prepare\",\"Transaction\":\"00000000-0000-0000-0000-000000000001\",\"Endpoint\":\"capture\"}")]
    public async Task MalformedFramesCloseClientPermanentlyWithoutASecondWrite(string json)
    {
        var transport = new ScriptedStream(Frame(json));
        await using var client = new GuardianRoutingClient(transport, new Lifetime());
        await Assert.ThrowsAnyAsync<Exception>(() => client.PrepareAsync(default));
        Assert.True(transport.Closed);
        long written = transport.Written.Length;
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.PrepareAsync(default));
        Assert.Equal(written, transport.Written.Length);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4097)]
    public async Task InvalidAdvertisedLengthIsRejectedBeforePayloadAllocation(int size)
    {
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, size);
        await Assert.ThrowsAsync<InvalidDataException>(() => GuardianWire.ReadAsync(new MemoryStream(header), default));
    }

    [Fact]
    public async Task TruncatedFrameCannotBeReusedForAnotherCommand()
    {
        byte[] truncated = Frame("{}")[..5];
        var transport = new ScriptedStream(truncated);
        await using var client = new GuardianRoutingClient(transport, new Lifetime());
        await Assert.ThrowsAsync<EndOfStreamException>(() => client.PrepareAsync(default));
        Assert.True(transport.Closed);
    }

    [Fact]
    public async Task MismatchedResponseSequenceFailsClosed()
    {
        using var replies = new MemoryStream();
        await GuardianWire.WriteAsync(replies, new(1, 2, "prepare", Guid.NewGuid(), "capture", null), default);
        var transport = new ScriptedStream(replies.ToArray());
        await using var client = new GuardianRoutingClient(transport, new Lifetime());
        await Assert.ThrowsAsync<InvalidDataException>(() => client.PrepareAsync(default));
        Assert.True(transport.Closed);
    }

    [Theory]
    [InlineData("commit", true, false)]
    [InlineData("commit", false, false)]
    [InlineData("commit", true, true)]
    [InlineData("restore", true, false)]
    [InlineData("restore", false, true)]
    [InlineData("recover", true, false)]
    [InlineData("recover", false, true)]
    public async Task MatchingSequenceCannotAcceptWrongTransactionOrUnexpectedEndpoint(string operation, bool wrongTransaction, bool endpoint)
    {
        Guid owned = Guid.NewGuid();
        using var replies = new MemoryStream();
        if (operation != "recover")
            await GuardianWire.WriteAsync(replies, new(1, 1, "prepare", owned, "capture", null), default);
        long sequence = operation == "recover" ? 1 : 2;
        Guid responseTransaction = wrongTransaction ? Guid.NewGuid() : Guid.Empty;
        await GuardianWire.WriteAsync(replies, new(1, sequence, operation, responseTransaction, endpoint ? "unexpected" : null, null), default);
        var transport = new ScriptedStream(replies.ToArray());
        await using var client = new GuardianRoutingClient(transport, new Lifetime());
        RoutingLease? lease = operation == "recover" ? null : await client.PrepareAsync(default);
        Task call = operation switch
        {
            "commit" => client.CommitAsync(lease!, default),
            "restore" => client.RestoreAsync(lease!, default),
            _ => client.RecoverAsync(default)
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => call);
        Assert.True(transport.Closed);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("RestoreFailed", true)]
    public async Task ErrorResponsesCannotCarryNumericCodesOrLeaseData(string error, bool endpoint)
    {
        using var replies = new MemoryStream();
        await GuardianWire.WriteAsync(replies, new(1, 1, "prepare", Guid.Empty, endpoint ? "unexpected" : null, error), default);
        var transport = new ScriptedStream(replies.ToArray());
        await using var client = new GuardianRoutingClient(transport, new Lifetime());
        await Assert.ThrowsAsync<InvalidDataException>(() => client.PrepareAsync(default));
        Assert.True(transport.Closed);
    }

    private static byte[] Frame(string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        byte[] bytes = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, body.Length);
        body.CopyTo(bytes, 4);
        return bytes;
    }
    private sealed class Lifetime : IGuardianLifetime
    {
        public Task Ended { get; } = new TaskCompletionSource().Task;
    }
    private sealed class ScriptedStream(byte[] replies) : Stream
    {
        private readonly MemoryStream _read = new(replies);
        public MemoryStream Written { get; } = new();
        public bool Closed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _read.Read(buffer, offset, Math.Min(count, 2));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _read.ReadAsync(buffer[..Math.Min(buffer.Length, 2)], cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => Written.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => Written.WriteAsync(buffer, cancellationToken);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }
}
