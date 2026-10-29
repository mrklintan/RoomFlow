using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;
using RoomFlow.AirPlay.OfflineMf;
using System.Text.Json;

namespace RoomFlow.Tests;

// Only streams, synthetic files, managed gates and measurement JSON. No native objects.
public sealed class OfflineMfReviewCorrectionTests
{
    [Fact]
    public async Task BothPublicClientMessagesAreReadBeforeAnyPeerCheckOrPermit()
    {
        using var control = new MemoryStream(); using var data = new MemoryStream();
        control.Write(OfflineMfClientFirstAdmission.ControlPrefix); control.Write(new byte[192]);
        data.Write(OfflineMfClientFirstAdmission.DataPrefix); data.Write(new byte[24]);
        control.Position = data.Position = 0;
        bool verified = false, permitted = false;
        await OfflineMfClientFirstAdmission.ReadThenVerifyPeersAsync(control, data, () =>
        {
            Assert.Equal(8, control.Position); Assert.Equal(8, data.Position);
            Assert.False(permitted); verified = true;
        }, CancellationToken.None);
        Assert.True(verified); permitted = true;
        Assert.True(permitted); Assert.Equal(192, control.Length - control.Position);
        Assert.Equal(24, data.Length - data.Position);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task InvalidOrTruncatedEitherChannelCannotReachSidOrPermit(bool corruptData, bool truncate)
    {
        byte[] c = OfflineMfClientFirstAdmission.ControlPrefix.ToArray(), d = OfflineMfClientFirstAdmission.DataPrefix.ToArray();
        byte[] invalid = truncate ? [1, 2, 3] : "RFMF-X01"u8.ToArray();
        using var control = new MemoryStream(corruptData ? c : invalid);
        using var data = new MemoryStream(corruptData ? invalid : d);
        bool sid = false, permit = false;
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await OfflineMfClientFirstAdmission.ReadThenVerifyPeersAsync(control, data, () => sid = true, CancellationToken.None);
            permit = true;
        });
        Assert.False(sid); Assert.False(permit);
    }

    [Fact]
    public async Task ForeignPeerAndCancellationPropagateBeforePermit()
    {
        using var c = new MemoryStream(OfflineMfClientFirstAdmission.ControlPrefix.ToArray());
        using var d = new MemoryStream(OfflineMfClientFirstAdmission.DataPrefix.ToArray());
        bool permit = false;
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await OfflineMfClientFirstAdmission.ReadThenVerifyPeersAsync(c, d, () => throw new InvalidDataException("Foreign PID/session/SID"), CancellationToken.None);
            permit = true;
        });
        Assert.False(permit); c.Position = d.Position = 0;
        bool sid = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OfflineMfClientFirstAdmission.ReadThenVerifyPeersAsync(c, d, () => sid = true, new CancellationToken(true)));
        Assert.False(sid);
    }

    [Fact]
    public void FailedCleanupSurvivesDisposedCliScopeAndFreshManagedGate()
    {
        using var fixture = new LockFixture(); var oldGate = new HelperOwnershipGate(); _ = oldGate.Reserve();
        using (var first = ContainmentExecutionLock.Acquire(fixture.Path))
        {
            first.QuarantineBeforeCreation();
            Assert.Throws<IOException>(() => ContainmentExecutionLock.Acquire(fixture.Path));
            // Failed cleanup: no confirmation. Exactly the CLI exception/Dispose path.
        }
        Assert.True(oldGate.IsOccupied); Assert.Equal(32, new FileInfo(fixture.Path).Length);
        var successorGate = new HelperOwnershipGate(); Assert.False(successorGate.IsOccupied);
        for (int i = 0; i < 2; i++) Assert.Throws<IOException>(() => ContainmentExecutionLock.Acquire(fixture.Path));
        Assert.False(successorGate.IsOccupied); // Cannot reach any fresh reservation/child creation.
    }

    [Fact]
    public void ConfirmedOwnerAloneReleasesDurableQuarantineForNextInvocation()
    {
        using var fixture = new LockFixture();
        using (var first = ContainmentExecutionLock.Acquire(fixture.Path))
        {
            Assert.Throws<InvalidOperationException>(first.ConfirmOwnedCleanup);
            first.QuarantineBeforeCreation(); Assert.Throws<InvalidOperationException>(first.QuarantineBeforeCreation);
            first.ConfirmOwnedCleanup();
            Assert.Equal(0, new FileInfo(fixture.Path).Length);
            Assert.Throws<InvalidOperationException>(first.ConfirmOwnedCleanup);
            Assert.Throws<IOException>(() => ContainmentExecutionLock.Acquire(fixture.Path));
        }
        using var successor = ContainmentExecutionLock.Acquire(fixture.Path);
        successor.QuarantineBeforeCreation(); successor.ConfirmOwnedCleanup();
    }

    [Theory]
    [InlineData(1)] [InlineData(31)] [InlineData(33)]
    public void IncompleteOrForeignPersistentMarkerNeverAutomaticallyResets(int bytes)
    {
        using var fixture = new LockFixture(); File.WriteAllBytes(fixture.Path, new byte[bytes]);
        Assert.Throws<IOException>(() => ContainmentExecutionLock.Acquire(fixture.Path));
        Assert.Equal(bytes, new FileInfo(fixture.Path).Length);
    }

    [Theory]
    [InlineData("PlatformShutdown", null, -2147467259)]
    [InlineData("EncoderInit", -1072875852, -2147467259)]
    [InlineData("Decode", -1072875852, -2147467259)]
    [InlineData("Decode", -1072875852, null)]
    public void PrimaryAndIndependentShutdownHresultsRemainDistinct(string stage, int? primary, int? shutdown)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 2, cycle = 0, mode = "OfflineMf", source = new string('B', 40), codecSucceeded = false,
            errorStage = stage, hresult = primary, shutdownHresult = shutdown, failedCycleMetrics = (object?)null, audioQualified = false });
        var error = Assert.Throws<OfflineMfCodecException>(() => OfflineMfMeasurements.Validate(bytes, new('B', 40), 122880));
        Assert.Equal(stage, error.Stage); Assert.Equal(primary, error.NativeHresult); Assert.Equal(shutdown, error.ShutdownHresult);
    }

    [Theory]
    [InlineData(null, null)] [InlineData(-1, -2)] [InlineData(null, 0)]
    public void ShutdownOnlyReportRequiresIndependentNegativeHresult(int? primary, int? shutdown)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 2, cycle = 0, mode = "OfflineMf", source = new string('B', 40), codecSucceeded = false,
            errorStage = "PlatformShutdown", hresult = primary, shutdownHresult = shutdown, failedCycleMetrics = (object?)null, audioQualified = false });
        Assert.Throws<InvalidDataException>(() => OfflineMfMeasurements.Validate(bytes, new('B', 40), 122880));
    }

    private sealed class LockFixture : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RoomFlow-quarantine-" + Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(_directory, ".execution.lock");
        public LockFixture() => Directory.CreateDirectory(_directory);
        public void Dispose() => Directory.Delete(_directory, true);
    }
}
