using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using RoomFlow.Core;

namespace RoomFlow.WindowsAudio;

// The launcher supplies original retained lifetimes on both ends. CurrentUserOnly
// and PID matching are both required: another same-user process is not our peer.
public static class GuardianPipe
{
    public static string NewName() => "RoomFlow-audio-" + Guid.NewGuid().ToString("N");

    public static async Task RunHelperAsync(string pipeName, RetainedProcessLifetime ui,
        RetainedProcessLifetime engine, IAudioRouting routing, CancellationToken shutdown)
    {
        ValidateName(pipeName);
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 4096, 4096);
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        connect.CancelAfter(TimeSpan.FromSeconds(10));
        // An abandoned startup cannot leave a helper waiting indefinitely.
        await pipe.WaitForConnectionAsync(connect.Token).ConfigureAwait(false);
        VerifyPeer(pipe.SafePipeHandle, ui, client: true);
        await RunControlAsync(pipe, ui, engine, routing, shutdown).ConfigureAwait(false);
    }

    internal static async Task RunControlAsync(Stream pipe, IGuardianLifetime ui,
        IGuardianLifetime engine, IAudioRouting routing, CancellationToken shutdown)
    {
        var channel = new ChannelLifetime();
        var guardian = new RoutingGuardian(routing, ui, engine, channel);
        Task ownership = guardian.RunAsync(shutdown);
        Task commands = ServeAsync(pipe, guardian, channel);
        await Task.WhenAny(ownership, commands).ConfigureAwait(false);
        channel.End();
        // If UI/engine death won, unblock a pending pipe read/write. This happens
        // independently of rollback, whose persistent COM work may still be busy.
        pipe.Dispose();
        try { await commands.ConfigureAwait(false); }
        finally { await ownership.ConfigureAwait(false); }
    }

    public static async Task<GuardianRoutingClient> ConnectAsync(string pipeName,
        RetainedProcessLifetime helper, CancellationToken cancellationToken)
    {
        ValidateName(pipeName);
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(10000, cancellationToken).ConfigureAwait(false);
            VerifyPeer(pipe.SafePipeHandle, helper, client: false);
            return new GuardianRoutingClient(pipe, helper);
        }
        catch { pipe.Dispose(); throw; }
    }

    private static async Task ServeAsync(Stream pipe, RoutingGuardian guardian, ChannelLifetime channel)
    {
        RoutingLease? lease = null;
        var requests = Channel.CreateBounded<GuardianMessage>(new BoundedChannelOptions(1)
        {
            SingleReader = true, SingleWriter = true, AllowSynchronousContinuations = false
        });
        // Keep a read outstanding while COM work is running. Otherwise a UI that
        // closes its pipe during Commit would not be noticed until Commit returned.
        Task reader = ReadRequestsAsync(pipe, requests.Writer, channel);
        try
        {
            await foreach (GuardianMessage request in requests.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                GuardianMessage response;
                try
                {
                    switch (request.Operation)
                    {
                        case "prepare" when request.Transaction == Guid.Empty:
                            if (lease is not null) throw new InvalidDataException("A routing lease already exists.");
                            lease = await guardian.PrepareAsync(default).ConfigureAwait(false);
                            break;
                        case "commit" when lease is not null && request.Transaction == lease.TransactionId:
                            await guardian.CommitAsync(lease, default).ConfigureAwait(false);
                            break;
                        case "restore" when lease is not null && request.Transaction == lease.TransactionId:
                            await guardian.RestoreAsync(lease, default).ConfigureAwait(false);
                            lease = null;
                            break;
                        case "recover" when lease is null && request.Transaction == Guid.Empty:
                            await guardian.RecoverAsync(default).ConfigureAwait(false);
                            break;
                        default: throw new InvalidDataException("Invalid routing command or transaction.");
                    }
                    response = new(1, request.Sequence, request.Operation, lease?.TransactionId ?? Guid.Empty,
                        request.Operation == "prepare" ? lease!.CaptureEndpointId : null, null);
                }
                catch (RoomFlowException error)
                {
                    // No OS error text, endpoint identity, stack or journal path crosses diagnostics.
                    response = new(1, request.Sequence, request.Operation, Guid.Empty, null, error.Code.ToString());
                }
                await GuardianWire.WriteAsync(pipe, response, default).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            channel.End();
            pipe.Dispose();
            await reader.ConfigureAwait(false);
        }
    }

    private static async Task ReadRequestsAsync(Stream pipe, ChannelWriter<GuardianMessage> requests, ChannelLifetime channel)
    {
        long expectedSequence = 1;
        try
        {
            while (true)
            {
                GuardianMessage request = await GuardianWire.ReadAsync(pipe, default).ConfigureAwait(false);
                if (request.Sequence != expectedSequence++ || request.Version != 1 || request.Error is not null || request.Endpoint is not null)
                    throw new InvalidDataException("Invalid guardian request.");
                // The client serializes calls. Extra queued commands are a protocol
                // failure rather than an unbounded backlog that hides disconnects.
                if (!requests.TryWrite(request)) throw new InvalidDataException("The guardian request queue is full.");
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException or JsonException) { }
        finally { requests.TryComplete(); channel.End(); }
    }

    private static void ValidateName(string name)
    {
        if (name.Length != 47 || !name.StartsWith("RoomFlow-audio-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(name.AsSpan(15), "N", out _)) throw new ArgumentException("Invalid session pipe name.", nameof(name));
    }

    private static void VerifyPeer(SafePipeHandle pipe, RetainedProcessLifetime expected, bool client)
    {
        if (expected.Ended.IsCompleted) throw new IOException("The retained guardian peer has ended.");
        bool success = client ? GetNamedPipeClientProcessId(pipe, out uint id) : GetNamedPipeServerProcessId(pipe, out id);
        if (!success || id != expected.ProcessId || expected.Ended.IsCompleted)
            throw new IOException("The guardian pipe peer does not match its retained process.");
    }

    private sealed class ChannelLifetime : IGuardianLifetime
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Ended => _ended.Task;
        public void End() => _ended.TrySetResult();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint client);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint server);
}

public sealed class GuardianRoutingClient : IAudioRouting, IAsyncDisposable
{
    private readonly Stream _pipe;
    private readonly IGuardianLifetime _helper;
    private readonly SemaphoreSlim _serial = new(1);
    private long _sequence;
    private int _closed;
    internal GuardianRoutingClient(Stream pipe, IGuardianLifetime helper) { _pipe = pipe; _helper = helper; }

    public async Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken)
    {
        var response = await CallAsync("prepare", Guid.Empty, cancellationToken).ConfigureAwait(false);
        if (response.Transaction == Guid.Empty || string.IsNullOrWhiteSpace(response.Endpoint) || response.Endpoint.Length > 1024)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw new IOException("Invalid guardian lease response.");
        }
        return new(response.Transaction, response.Endpoint);
    }
    public async Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken) =>
        _ = await CallAsync("commit", lease.TransactionId, cancellationToken).ConfigureAwait(false);
    public async Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken) =>
        _ = await CallAsync("restore", lease.TransactionId, cancellationToken).ConfigureAwait(false);
    public async Task RecoverAsync(CancellationToken cancellationToken) =>
        _ = await CallAsync("recover", Guid.Empty, cancellationToken).ConfigureAwait(false);

    private async Task<GuardianMessage> CallAsync(string operation, Guid transaction, CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
            if (_helper.Ended.IsCompleted) throw new IOException("The audio guardian has ended.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            long sequence = checked(++_sequence);
            await GuardianWire.WriteAsync(_pipe, new(1, sequence, operation, transaction, null, null), timeout.Token).ConfigureAwait(false);
            var response = await GuardianWire.ReadAsync(_pipe, timeout.Token).ConfigureAwait(false);
            if (response.Version != 1 || response.Sequence != sequence || response.Operation != operation)
                throw new InvalidDataException("The guardian response does not match its request.");
            if (response.Error is not null)
            {
                if (response.Transaction != Guid.Empty || response.Endpoint is not null ||
                    !Enum.TryParse<ErrorCode>(response.Error, out var code) || !Enum.IsDefined(code) ||
                    Enum.GetName(code) != response.Error)
                    throw new InvalidDataException("Invalid guardian error code.");
                throw new RoomFlowException(code, "The audio guardian could not complete the routing operation.");
            }
            bool validShape = operation switch
            {
                "prepare" => response.Transaction != Guid.Empty && !string.IsNullOrWhiteSpace(response.Endpoint) &&
                    response.Endpoint.Length <= 1024 && !response.Endpoint.Contains('\0'),
                "commit" => response.Transaction == transaction && transaction != Guid.Empty && response.Endpoint is null,
                "restore" or "recover" => response.Transaction == Guid.Empty && response.Endpoint is null,
                _ => false
            };
            if (!validShape) throw new InvalidDataException("The guardian response does not match its routing transaction.");
            return response;
        }
        catch
        {
            // A timed-out or cancelled read may have consumed part of a frame.
            // Close permanently: never retry on a desynchronized control channel.
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally { _serial.Release(); }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0) _pipe.Dispose();
        return ValueTask.CompletedTask;
    }
}

internal sealed record GuardianMessage(int Version, long Sequence, string Operation, Guid Transaction, string? Endpoint, string? Error);
internal static class GuardianWire
{
    private static readonly JsonSerializerOptions Json = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public static async Task WriteAsync(Stream stream, GuardianMessage message, CancellationToken cancellationToken)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (body.Length is <= 0 or > 4096) throw new InvalidDataException("Invalid guardian frame size.");
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
    public static async Task<GuardianMessage> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is <= 0 or > 4096) throw new InvalidDataException("Invalid guardian frame size.");
        byte[] body = new byte[size];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid guardian frame.");
        HashSet<string> members = new(StringComparer.Ordinal);
        foreach (var member in document.RootElement.EnumerateObject())
            if (!members.Add(member.Name)) throw new InvalidDataException("Duplicate guardian field.");
        if (!members.SetEquals(["Version", "Sequence", "Operation", "Transaction", "Endpoint", "Error"]))
            throw new InvalidDataException("The guardian frame must contain every protocol field exactly once.");
        var message = JsonSerializer.Deserialize<GuardianMessage>(body, Json) ?? throw new InvalidDataException("Invalid guardian frame.");
        if (message.Operation is not ("prepare" or "commit" or "restore" or "recover")) throw new InvalidDataException("Unknown guardian operation.");
        return message;
    }
}
