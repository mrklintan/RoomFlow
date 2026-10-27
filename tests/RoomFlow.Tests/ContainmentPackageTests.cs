using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

public sealed class ContainmentPackageTests
{
    [Fact]
    public async Task FramingReadsFragmentedPrefixAndPayloadWithoutLosingBoundaries()
    {
        var first = new HelperControlPacket(Guid.NewGuid(), 1, 7, HelperControlKind.Hello);
        var second = first with { RequestId = 2, Kind = HelperControlKind.Inspect };
        using var buffer = new FragmentedMemory();
        await ControlFrame.WriteAsync(buffer, first.Encode(), CancellationToken.None);
        await ControlFrame.WriteAsync(buffer, second.Encode(), CancellationToken.None);
        buffer.Position = 0;
        Assert.Equal(first, HelperControlPacket.Decode(await ControlFrame.ReadAsync(buffer, CancellationToken.None)));
        Assert.Equal(second, HelperControlPacket.Decode(await ControlFrame.ReadAsync(buffer, CancellationToken.None)));
        Assert.Equal(buffer.Length, buffer.Position);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(4097u)]
    [InlineData(uint.MaxValue)]
    public async Task FrameLengthIsRejectedBeforeAnyPayloadReadOrAllocation(uint size)
    {
        byte[] prefix = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(prefix, size);
        using var buffer = new MemoryStream(prefix);
        await Assert.ThrowsAsync<InvalidDataException>(() => ControlFrame.ReadAsync(buffer, CancellationToken.None));
        Assert.Equal(4, buffer.Position);
    }

    [Fact]
    public async Task TruncatedPrefixAndPayloadCannotBeAcceptedAsAControlPacket()
    {
        foreach (byte[] bytes in new[] { new byte[] { 3 }, new byte[] { 20, 0, 0, 0, 1 } })
        {
            using var buffer = new MemoryStream(bytes);
            await Assert.ThrowsAsync<EndOfStreamException>(() => ControlFrame.ReadAsync(buffer, CancellationToken.None));
        }
    }

    [Theory]
    [InlineData("{\"secret\":\"synthetic\"}")]
    [InlineData("{} trailing")]
    public async Task FramedJsonStillUsesStrictBoundedPacketValidation(string json)
    {
        using var buffer = new MemoryStream(); byte[] bytes = Encoding.UTF8.GetBytes(json);
        await ControlFrame.WriteAsync(buffer, bytes, CancellationToken.None); buffer.Position = 0;
        var error = await Assert.ThrowsAsync<HelperRejectionException>(() => ControlFrame.ReadAsync(buffer, CancellationToken.None));
        Assert.Equal(HelperRejectionReason.InvalidControlFrame, error.Reason); Assert.Null(error.InnerException);
    }

    [Fact]
    [Trait("Evidence", "SyntheticFilesOnly")]
    public void PinnedBundleLocksReviewedPayloadAndRejectsManifestAndSourceSubstitution()
    {
        using var fixture = new BundleFixture();
        using (var package = fixture.Open())
        {
            Assert.Equal(fixture.Executable, package.ExecutablePath);
            Assert.Throws<IOException>(() => File.WriteAllText(fixture.Executable, "changed"));
        }
        Assert.Throws<InvalidDataException>(() => new PinnedContainmentPackage(fixture.ManifestPath, new string('0', 64), fixture.Source));
        Assert.Throws<InvalidDataException>(() => new PinnedContainmentPackage(fixture.ManifestPath, fixture.Hash, new string('2', 40)));
        File.WriteAllText(fixture.Executable, "changed");
        Assert.Throws<InvalidDataException>(() => fixture.Open());
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("duplicate")]
    [InlineData("escape")]
    [InlineData("absolute")]
    [InlineData("bytes")]
    public void BundleCannotExpandBeyondTheExactReviewedFileInventory(string corruption)
    {
        using var fixture = new BundleFixture();
        var manifest = fixture.Manifest;
        switch (corruption)
        {
            case "extra": File.WriteAllText(Path.Combine(fixture.Bundle, "unreviewed.dll"), "unreviewed"); break;
            case "duplicate": manifest = manifest with { Files = [.. manifest.Files, manifest.Files[0]] }; break;
            case "escape": manifest = manifest with { Files = [manifest.Files[0] with { Path = "../outside.exe" }, .. manifest.Files.Skip(1)] }; break;
            case "absolute": manifest = manifest with { Executable = fixture.Executable }; break;
            default: manifest = manifest with { Files = [manifest.Files[0] with { Bytes = 1 }, .. manifest.Files.Skip(1)] }; break;
        }
        fixture.ReplaceManifest(manifest);
        Assert.Throws<InvalidDataException>(() => fixture.Open());
    }

    [Theory]
    [InlineData(3, 1, "Inspection.RootHelperOnly.v1")]
    [InlineData(4, 1, "Inspection.RootHelperOnly.v1")]
    [InlineData(4, 2, "Inspection.AllowAuxiliary.v1")]
    [InlineData(4, 2, "")]
    [InlineData(4, 2, "Inspection.RootHelperOnly.v1")]
    [InlineData(5, 1, "Inspection.RootHelperOnly.v1")]
    [InlineData(5, 2, "Inspection.AllowAuxiliary.v1")]
    [InlineData(5, 2, "Inspection.RootHelperOnly.v1")]
    [InlineData(6, 1, "Inspection.RootHelperOnly.v1")]
    [InlineData(6, 2, "Inspection.AllowAuxiliary.v1")]
    [InlineData(6, 2, "Inspection.RootHelperOnly.v1")]
    [InlineData(7, 1, "Inspection.RootHelperOnly.v1")]
    [InlineData(7, 2, "Inspection.AllowAuxiliary.v1")]
    [InlineData(7, 2, "Inspection.RootHelperOnly.v1")]
    [InlineData(8, 1, "Inspection.RootHelperOnly.v1")]
    [InlineData(8, 2, "Inspection.AllowAuxiliary.v1")]
    public void LegacyOrUnknownAccountingPolicyCannotBeActivated(int version, int schema, string policy)
    {
        using var fixture = new BundleFixture();
        fixture.ReplaceManifest(fixture.Manifest with { Version = version, AccountingSchema = schema, InspectionPolicy = policy });
        Assert.Throws<InvalidDataException>(() => fixture.Open());
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("legacy-mask")]
    [InlineData("combined-mask")]
    [InlineData("subsystem")]
    public void UnknownLaunchContractCannotActivateOtherwiseValidPinnedBundle(string changed)
    {
        using var fixture = new BundleFixture();
        fixture.ReplaceManifest(changed switch
        {
            "profile" => fixture.Manifest with { LaunchProfile = "Unreviewed.v1" },
            "legacy-mask" => fixture.Manifest with { HelperCreationFlags = 0x08080404 },
            "combined-mask" => fixture.Manifest with { HelperCreationFlags = 0x0808040c },
            _ => fixture.Manifest with { HelperSubsystem = 2 }
        });
        Assert.Throws<InvalidDataException>(() => fixture.Open());
    }

    [Fact]
    public void EvidenceMustBeFreshInsideTheAssignedArtifactsRoot()
    {
        using var fixture = new BundleFixture(); using var package = fixture.Open();
        Assert.Throws<InvalidDataException>(() => package.RequireEvidenceDirectory(Path.Combine(fixture.Root, "elsewhere")));
        string evidence = Path.Combine(fixture.Root, "artifacts", "containment-evidence", "synthetic");
        Assert.Equal(evidence, package.RequireEvidenceDirectory(evidence));
        File.WriteAllText(Path.Combine(evidence, "existing.json"), "preserve");
        Assert.Throws<InvalidDataException>(() => package.RequireEvidenceDirectory(evidence));
    }

    [Fact]
    public void CaseVocabularyRejectsNumericAndUnknownModes()
    {
        Assert.Throws<ArgumentException>(() => ContainmentArguments.ParseCase("0"));
        Assert.Throws<ArgumentException>(() => ContainmentArguments.ParseCase("activate-mf"));
        Assert.Throws<ArgumentException>(() => ContainmentArguments.ParseCase("inspection"));
    }

    [Theory]
    [InlineData("C:\\path with spaces\\", "\"C:\\path with spaces\\\\\"")]
    [InlineData("x\"y", "\"x\\\"y\"")]
    [InlineData("", "\"\"")]
    public void NativeCommandArgumentsPreserveQuotesAndTrailingBackslashes(string input, string expected)
        => Assert.Equal(expected, ContainmentArguments.Quote(input));

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("duplicate")]
    [InlineData("reordered")]
    public void VersionEightRequiresExactCompiledCasePolicies(string change)
    {
        using var fixture = new BundleFixture(); var policies = fixture.Manifest.CasePolicies!;
        fixture.ReplaceManifest(fixture.Manifest with { CasePolicies = change switch
        {
            "missing" => null,
            "extra" => [.. policies, "Descendant.RootLeaf.v1"],
            "duplicate" => [policies[0], policies[0], policies[2]],
            _ => [policies[0], policies[2], policies[1]]
        } });
        Assert.Throws<InvalidDataException>(() => fixture.Open());
    }
    private sealed class FragmentedMemory : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
            => base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], token);
    }

    private sealed class BundleFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "RoomFlow-P03-inert-files-" + Guid.NewGuid().ToString("N"));
        public string Bundle { get; }
        public string Executable => Path.Combine(Bundle, "RoomFlow.Containment.exe");
        public string ManifestPath => Path.Combine(Bundle, "containment-manifest.json");
        public string Source { get; } = new('1', 40);
        public string Hash { get; private set; } = "";
        public ContainmentManifest Manifest { get; private set; }
        public BundleFixture()
        {
            Bundle = Path.Combine(Root, "artifacts", "run", "containment", Source, "win-x64"); Directory.CreateDirectory(Bundle);
            string[] names = ["RoomFlow.Containment.exe", "RoomFlow.Containment.dll", "RoomFlow.AirPlay.dll"];
            foreach (string name in names) File.WriteAllText(Path.Combine(Bundle, name), "Synthetic file only. Never executed.");
            var files = names.Select(n => new ContainmentFile(n, new FileInfo(Path.Combine(Bundle, n)).Length,
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(Bundle, n)))))).ToArray();
            Manifest = new(8, Source, Root, "RoomFlow.Containment.exe", files, Environment.OSVersion.VersionString, 2, ProcessAccountingContract.Policy,
                InertLaunchContract.Profile, InertLaunchContract.CreationFlags, InertLaunchContract.Subsystem,
                ContainmentCasePolicy.Cases.Select(ContainmentCasePolicy.For).ToArray()); ReplaceManifest(Manifest);
        }
        public void ReplaceManifest(ContainmentManifest manifest)
        {
            Manifest = manifest; File.WriteAllBytes(ManifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest));
            Hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ManifestPath)));
        }
        public PinnedContainmentPackage Open() => new(ManifestPath, Hash, Source);
        public void Dispose() => Directory.Delete(Root, true); // Only this generated, retained test root.
    }
}
