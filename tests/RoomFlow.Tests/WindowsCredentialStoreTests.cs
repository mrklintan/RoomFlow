using System.Security.Cryptography;
using System.Text;
using RoomFlow.Core;
using RoomFlow.WindowsAudio;

namespace RoomFlow.Tests;

public sealed class WindowsCredentialStoreTests
{
    [Fact]
    public async Task PersistenceUsesProtectedEnvelopeAndPurposeHashWithoutReceiverOrPlaintext()
    {
        using var state = new State();
        var store = new WindowsCredentialStore(state.Path, new SyntheticProtector());
        var receiver = new ReceiverId("synthetic-private-receiver");
        byte[] original = "synthetic-credential-never-write-plaintext"u8.ToArray();
        await store.SaveAsync(receiver, original, default);
        var files = Directory.GetFiles(state.Path, "*.credential");
        string file = Assert.Single(files);
        Assert.DoesNotContain(receiver.Value, file, StringComparison.Ordinal);
        byte[] written = File.ReadAllBytes(file);
        Assert.False(Contains(written, original));
        Assert.False(Contains(written, Encoding.UTF8.GetBytes(receiver.Value)));
        var reopened = new WindowsCredentialStore(state.Path, new SyntheticProtector());
        Assert.Equal(original, await reopened.LoadAsync(receiver, default));
        Assert.Equal("synthetic-credential-never-write-plaintext"u8.ToArray(), original);
        await store.DeleteAsync(receiver, default);
        Assert.Null(await store.LoadAsync(receiver, default));
    }

    [Fact]
    public async Task CopyingAnotherReceiversEnvelopeDoesNotTransferItsCredentials()
    {
        using var state = new State();
        var store = new WindowsCredentialStore(state.Path, new SyntheticProtector());
        var first = new ReceiverId("first");
        var second = new ReceiverId("second");
        await store.SaveAsync(first, new byte[] { 1, 2, 3 }, default);
        string firstPath = Assert.Single(Directory.GetFiles(state.Path, "*.credential"));
        await store.SaveAsync(second, new byte[] { 4, 5, 6 }, default);
        string secondPath = Assert.Single(Directory.GetFiles(state.Path, "*.credential"), p => p != firstPath);
        File.Copy(firstPath, secondPath, true);
        await Assert.ThrowsAsync<CryptographicException>(() => store.LoadAsync(second, default));
        Assert.Equal(new byte[] { 1, 2, 3 }, await store.LoadAsync(first, default));
    }

    [Fact]
    public async Task CancellationBeforePublishPreservesEarlierCredentialAndRemovesOwnedTemporary()
    {
        using var state = new State();
        var protector = new SyntheticProtector();
        var store = new WindowsCredentialStore(state.Path, protector);
        var receiver = new ReceiverId("first");
        await store.SaveAsync(receiver, new byte[] { 1, 2, 3 }, default);
        using var cancel = new CancellationTokenSource();
        protector.AfterProtect = cancel.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(receiver, new byte[] { 9 }, cancel.Token));
        Assert.Empty(Directory.GetFiles(state.Path, "*.writing"));
        Assert.Equal(new byte[] { 1, 2, 3 }, await store.LoadAsync(receiver, default));
    }

    [Fact]
    public async Task OversizedOrUnrecognizedPersistentEnvelopeFailsWithoutUnprotecting()
    {
        using var state = new State();
        var protector = new SyntheticProtector();
        var store = new WindowsCredentialStore(state.Path, protector);
        var receiver = new ReceiverId("first");
        await store.SaveAsync(receiver, new byte[] { 1 }, default);
        string path = Assert.Single(Directory.GetFiles(state.Path, "*.credential"));
        File.WriteAllBytes(path, new byte[70000]);
        await Assert.ThrowsAsync<CryptographicException>(() => store.LoadAsync(receiver, default));
        File.WriteAllBytes(path, new byte[100]);
        await Assert.ThrowsAsync<CryptographicException>(() => store.LoadAsync(receiver, default));
        Assert.Equal(0, protector.UnprotectCalls);
    }

    [Fact]
    public async Task FirstControllerCreationCannotReplaceAnExistingIdentityAcrossStoreInstances()
    {
        using var state = new State();
        var first = new WindowsCredentialStore(state.Path, new SyntheticProtector());
        var second = new WindowsCredentialStore(state.Path, new SyntheticProtector());
        var controller = new ReceiverId("synthetic-controller");
        Assert.True(await first.IsEmptyAsync(default));
        Assert.True(await first.SaveIfMissingAsync(controller, new byte[] { 1, 2, 3 }, default));
        Assert.False(await second.SaveIfMissingAsync(controller, new byte[] { 9, 9, 9 }, default));
        Assert.False(await second.IsEmptyAsync(default));
        Assert.Equal(new byte[] { 1, 2, 3 }, await second.LoadAsync(controller, default));
    }

    [Fact]
    public async Task CorruptionInsideADecryptableEnvelopeFailsItsApplicationIntegrityCheck()
    {
        using var state = new State(); var protector = new SyntheticProtector(); var store = new WindowsCredentialStore(state.Path, protector);
        var receiver = new ReceiverId("first"); await store.SaveAsync(receiver, new byte[] { 1, 2, 3 }, default);
        string path = Assert.Single(Directory.GetFiles(state.Path, "*.credential"));
        byte[] bytes = File.ReadAllBytes(path); bytes[^1] ^= 1; File.WriteAllBytes(path, bytes);
        await Assert.ThrowsAsync<CryptographicException>(() => store.LoadAsync(receiver, default));
        Assert.Equal(1, protector.UnprotectCalls);
    }

    private static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;
    // Deliberately NOT cryptography; only tests persistence/purpose binding without
    // invoking Windows DPAPI or reading any real credential/application state.
    private sealed class SyntheticProtector : IUserSecretProtector
    {
        public Action? AfterProtect { get; set; }
        public int UnprotectCalls { get; private set; }
        public byte[] Protect(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> purpose)
        {
            byte[] result = new byte[purpose.Length + secret.Length];
            purpose.CopyTo(result);
            for (int i = 0; i < secret.Length; i++) result[purpose.Length + i] = (byte)(secret[i] ^ 0xA5);
            AfterProtect?.Invoke();
            return result;
        }
        public byte[] Unprotect(ReadOnlySpan<byte> protectedSecret, ReadOnlySpan<byte> purpose)
        {
            UnprotectCalls++;
            if (protectedSecret.Length <= purpose.Length || !protectedSecret[..purpose.Length].SequenceEqual(purpose))
                throw new CryptographicException("Synthetic wrong purpose.");
            byte[] result = protectedSecret[purpose.Length..].ToArray();
            for (int i = 0; i < result.Length; i++) result[i] ^= 0xA5;
            return result;
        }
    }
    private sealed class State : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RoomFlow-credential-test-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
