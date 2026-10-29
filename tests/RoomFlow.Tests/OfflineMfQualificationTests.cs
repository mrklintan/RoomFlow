using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using RoomFlow.AirPlay.OfflineMf;

namespace RoomFlow.Tests;

public sealed class OfflineMfQualificationTests
{
    [Fact]
    public void PackagedContractBindsActualInputAndCurrentReportVocabulary()
    {
        using var contract = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "offline-mf-probe-contract.json")));
        var root = contract.RootElement;
        Assert.Equal(OfflineMfMeasurements.Version, root.GetProperty("measurementsVersion").GetInt32());
        Assert.Equal(OfflineMfMeasurements.LifecycleCount, root.GetProperty("lifecycles").GetInt32());
        byte[] pcm = OfflineMfInput.Create();
        Assert.Equal(pcm.Length, root.GetProperty("inputBytes").GetInt32());
        Assert.Equal(OfflineMfInput.Hash(pcm), root.GetProperty("inputSha256").GetString());
        Assert.False(root.GetProperty("audioQualified").GetBoolean());
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(4)]
    public void CompleteThreeLifecyclesAreRequiredRatherThanBestCycleSelection(int count)
    {
        var cycles = Enumerable.Range(0, count).Select(OfflineMfReportFixture.Cycle).ToArray();
        Assert.Throws<InvalidDataException>(() => Validate(OfflineMfReportFixture.Report(cycles)));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void MissingReplayedOrReorderedLifecycleIsRejected(int index)
    {
        var cycles = Enumerable.Range(0, 3).Select(OfflineMfReportFixture.Cycle).ToArray();
        cycles[index]["cycle"] = 3;
        Assert.Throws<InvalidDataException>(() => Validate(OfflineMfReportFixture.Report(cycles)));
        cycles[index].Remove("asc");
        Assert.Throws<InvalidDataException>(() => Validate(OfflineMfReportFixture.Report(cycles)));
    }

    [Theory]
    [InlineData("leftSupport", -1)] [InlineData("rightSupport", 122880)]
    [InlineData("missingLeft", 0)] [InlineData("unmatchedRight", 0)]
    [InlineData("encodedFrames", 122880)] [InlineData("encoderDrainUnits", -1)]
    [InlineData("decoderDrainFrames", -1)] [InlineData("decoderDrainFrames", 123905)]
    public void UnmeasuredTailSupportOrFrameClaimsCannotPass(string field, int value)
    {
        var cycle = OfflineMfReportFixture.Cycle(0); cycle[field] = value;
        Assert.Throws<InvalidDataException>(() => Validate(OfflineMfReportFixture.Report(cycle, OfflineMfReportFixture.Cycle(1), OfflineMfReportFixture.Cycle(2))));
    }

    [Theory]
    [InlineData(-8192, 114688)] [InlineData(-37, 122880)] [InlineData(0, 122880)] [InlineData(8192, 131072)]
    public void SignedOverlapAccountingUsesAllValidPairs(int lag, int decodedFrames)
    {
        var cycles = Enumerable.Range(0, 3).Select(OfflineMfReportFixture.Cycle).ToArray();
        int support = Enumerable.Range(0, 122880).Count(i => i + lag >= 0 && i + lag < decodedFrames);
        foreach (var cycle in cycles)
        {
            cycle["decodedFrames"] = decodedFrames; cycle["decodedEndTime"] = decodedFrames * 10_000_000L / 44100;
            cycle["leftLag"] = cycle["rightLag"] = lag;
            cycle["leftSupport"] = cycle["rightSupport"] = support;
            cycle["missingLeft"] = cycle["missingRight"] = 122880 - support;
            cycle["unmatchedLeft"] = cycle["unmatchedRight"] = decodedFrames - support;
        }
        Validate(OfflineMfReportFixture.Report(cycles));
    }

    [Fact]
    public void DuplicateNestedMeasurementsAndLegacySingleCycleReportsAreRejected()
    {
        string good = Encoding.UTF8.GetString(OfflineMfReportFixture.Bytes());
        foreach (string bad in new[] { good.Replace("\"cycle\":1", "\"cycle\":1,\"cycle\":1", StringComparison.Ordinal),
            good.Replace("\"version\":2", "\"version\":1", StringComparison.Ordinal),
            good.Replace("\"audioQualified\":false", "\"audioQualified\":true", StringComparison.Ordinal) })
            Assert.Throws<InvalidDataException>(() => OfflineMfMeasurements.Validate(Encoding.UTF8.GetBytes(bad), OfflineMfReportFixture.Source, 122880));
        Assert.InRange(Encoding.UTF8.GetByteCount(good), 1, 4096);
    }

    [Theory]
    [InlineData(true, 0, null, null, true)]
    [InlineData(true, 2, null, null, false)]
    [InlineData(true, null, null, null, false)]
    [InlineData(false, 0, null, null, false)]
    [InlineData(true, 0, true, null, false)]
    [InlineData(true, 0, false, null, false)]
    [InlineData(true, 0, null, true, false)]
    public void CleanupAndCodecCompletionDoNotOverrideAbnormalOrForcedExit(bool complete, int? exitCode, bool? jobKill, bool? returnedKill, bool expected) =>
        Assert.Equal(expected, OfflineMfCleanup.SuccessfulExit(complete, exitCode, jobKill, returnedKill, 100, 200));

    [Theory]
    [InlineData(0, 200, false)] [InlineData(199, 200, true)] [InlineData(200, 200, true)] [InlineData(201, 200, false)]
    public void SuccessfulCodecCannotExceedOriginalWorkDeadline(long stopped, long due, bool expected) =>
        Assert.Equal(expected, OfflineMfCleanup.SuccessfulExit(true, 0, null, null, stopped, due));

    [Fact]
    public void SyntheticInputIncludesSilenceAndIsolatedOppositeChannelImpulses()
    {
        byte[] pcm = OfflineMfInput.Create();
        Assert.Equal(OfflineMfInput.ExpectedSha256, OfflineMfInput.Hash(pcm));
        Assert.All(pcm[..4096], b => Assert.Equal(0, b));
        Assert.All(pcm[(32768 * 4)..(34816 * 4)], b => Assert.Equal(0, b));
        Assert.Equal(6000, BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(1024 * 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(1024 * 4 + 2)));
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(2048 * 4)));
        Assert.Equal(-6000, BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(2048 * 4 + 2)));
    }

    private static void Validate(Dictionary<string, object?> report) =>
        OfflineMfMeasurements.Validate(OfflineMfReportFixture.Bytes(report), OfflineMfReportFixture.Source, 122880);
}
