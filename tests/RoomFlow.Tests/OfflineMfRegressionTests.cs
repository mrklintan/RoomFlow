using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.OfflineMf;

namespace RoomFlow.Tests;

// Pure protocol and synthetic file tests. Never construct/run a supervisor or native/codec object.
public sealed class OfflineMfRegressionTests
{
    private static OfflineMfBinding Good() => new(10, 100, 20, 90, Guid.NewGuid(), new('A',64), new('B',40),
        new('C',64), new('D',64), 20100, 1000, 4096);

    [Fact]
    public void WorkAndReapDeadlinesCannotBeResetByRepeatedStops()
    {
        var b=new OfflineMfBudget(100,1000);Assert.Equal(20100,b.WorkDue);Assert.Equal(TimeSpan.Zero,b.RemainingReap(100));
        b.Stop(200);Assert.Equal(TimeSpan.FromSeconds(3),b.RemainingReap(200));b.Stop(3000);
        Assert.Equal(200,b.FirstStop);Assert.Equal(TimeSpan.FromMilliseconds(200),b.RemainingReap(3000));Assert.Equal(TimeSpan.Zero,b.RemainingReap(3200));
        Assert.Throws<OverflowException>(()=>new OfflineMfBudget(long.MaxValue-1,1000));
        var binding=Good() with{WorkDue=30100};Assert.Throws<InvalidDataException>(()=>new OfflineMfAdmission(binding).Hello(binding,100));
    }

    [Fact]
    public void ExactWireBindingRoundTripsAndInspectionCannotDecodeAsOfflinePermit()
    {
        var b = Good(); var packet = b.Encode(OfflineMfKind.OfflineMf);
        Assert.Equal(192, packet.Length); var decoded = OfflineMfBinding.Decode(packet);
        Assert.Equal(OfflineMfKind.OfflineMf, decoded.Kind); Assert.Equal(b, decoded.Binding);
        Assert.Throws<InvalidDataException>(() => OfflineMfBinding.Decode("{\"version\":1,\"kind\":\"Inspect\"}"u8));
        foreach (int count in new[] { 0,1,8,191,193,65536 }) Assert.Throws<InvalidDataException>(() => OfflineMfBinding.Decode(new byte[count]));
        foreach (int offset in new[] { 0,8,12 }) { var bad = packet.ToArray(); bad[offset] = 0; Assert.Throws<InvalidDataException>(() => OfflineMfBinding.Decode(bad)); }
    }

    [Fact]
    public void SharedRustDotNetFixtureAndTypedCodecCauseKeepTheirExactWireValues()
    {
        var b=Good() with{Generation=Guid.Parse("01020304-0506-0708-090a-0b0c0d0e0f10")};
        byte[] golden=Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"offline-mf-permit.hex")).Trim());
        Assert.Equal(golden,b.Encode(OfflineMfKind.OfflineMf));Assert.Equal(b,OfflineMfBinding.Decode(golden).Binding);
        var e=new OfflineMfCodecException("Decode",unchecked((int)0xC00D36B4));
        Assert.Equal("Decode",e.Stage);Assert.Equal(unchecked((int)0xC00D36B4),e.NativeHresult);
        Assert.Null(new OfflineMfCodecException("Input",null).NativeHresult);
    }

    [Fact]
    public void EveryForeignIdentityAndAuthorityFieldPoisonsAdmissionWithoutRetry()
    {
        var b = Good();
        foreach (var foreign in new[] { b with { ChildPid=11 }, b with { ChildCreated=101 }, b with { ParentPid=21 }, b with { ParentCreated=91 },
            b with { Generation=Guid.NewGuid() }, b with { Nonce=new('E',64) }, b with { Source=new('E',40) }, b with { Manifest=new('E',64) },
            b with { InputHash=new('E',64) }, b with { WorkDue=20101 }, b with { Frequency=999 }, b with { InputBytes=8192 } })
        {
            var a = new OfflineMfAdmission(b); a.Hello(b,100);
            Assert.Throws<InvalidDataException>(() => a.Permit(OfflineMfKind.OfflineMf,foreign,101)); Assert.True(a.Poisoned);
            Assert.Throws<InvalidDataException>(() => a.Permit(OfflineMfKind.OfflineMf,b,102));
        }
    }

    [Fact]
    public void SingleUsePermitCannotUpgradeInspectReplayCancelOrExpiredState()
    {
        var b = Good(); var a = new OfflineMfAdmission(b);
        Assert.Throws<InvalidDataException>(() => a.Permit(OfflineMfKind.OfflineMf,b,100));
        foreach (var kind in Enum.GetValues<OfflineMfKind>().Where(k=>k!=OfflineMfKind.OfflineMf))
        { a = new(b); a.Hello(b,100); Assert.Throws<InvalidDataException>(()=>a.Permit(kind,b,101)); }
        a = new(b); a.Hello(b,100); a.Permit(OfflineMfKind.OfflineMf,b,101);
        Assert.Throws<InvalidDataException>(()=>a.Permit(OfflineMfKind.OfflineMf,b,102));
        a = new(b); a.Hello(b,100); a.Cancel(); Assert.Throws<InvalidDataException>(()=>a.Permit(OfflineMfKind.OfflineMf,b,101));
        a = new(b); Assert.Throws<InvalidDataException>(()=>a.Hello(b,b.WorkDue));
    }

    [Fact]
    public void PcmWireCapacityCreditsAndUncertainWritesAreFailClosed()
    {
        var w = new OfflinePcmWindow(); byte[] block = new byte[4096];
        for (int i=0;i<8;i++) { var f=w.Queue(block); Assert.Equal((ulong)i,BinaryPrimitives.ReadUInt64LittleEndian(f)); Assert.True(f.Length<=65536); }
        Assert.Throws<InvalidDataException>(()=>w.Queue(block)); Assert.True(w.Poisoned);
        w=new();w.Queue(block);Assert.Throws<InvalidDataException>(()=>w.Acknowledge(1));Assert.True(w.Poisoned);
        w=new();w.Queue(block);w.UncertainSubmission();Assert.Throws<InvalidDataException>(()=>w.Queue(block));Assert.Throws<InvalidDataException>(()=>w.Acknowledge(0));
        w=new();w.Queue(block);Assert.Throws<InvalidDataException>(()=>w.End());Assert.True(w.Poisoned);Assert.Throws<InvalidDataException>(()=>w.Acknowledge(0));
        w=new();w.Queue(block);w.Acknowledge(0);var end=w.End();Assert.Equal(24,end.Length);Assert.Equal(1ul,BinaryPrimitives.ReadUInt64LittleEndian(end));Assert.Throws<InvalidDataException>(()=>w.Queue(block));
        w=new();for(ulong i=0;i<8;i++){w.Queue(block);w.Acknowledge(i);}Assert.Throws<InvalidDataException>(()=>w.Queue(block));
    }

    [Theory]
    [InlineData(48000,2,16,4096)]
    [InlineData(44100,1,16,4096)]
    [InlineData(44100,2,32,4096)]
    [InlineData(44100,2,16,4095)]
    [InlineData(44100,2,16,65536)]
    [InlineData(44100,2,16,0)]
    public void WrongFormatLengthAndOversizeCannotEnterPcmQueue(int rate,int channels,int bits,int bytes)
    { var w=new OfflinePcmWindow();Assert.Throws<InvalidDataException>(()=>w.Queue(new byte[bytes],rate,channels,bits));Assert.True(w.Poisoned); }

    [Fact]
    public void SyntheticInputIsDeterministicBoundedAndChannelDistinct()
    {
        var a=OfflineMfInput.Create();var b=OfflineMfInput.Create();Assert.Equal(a,b);Assert.Equal(OfflinePcmWindow.MaximumInputBytes,a.Length);
        Assert.Equal(OfflineMfInput.Hash(a),Convert.ToHexString(SHA256.HashData(b)));
        Assert.Contains(a.Chunk(4),s=>s[0]!=s[2] || s[1]!=s[3]);
        Assert.All(a.Chunk(2),s=>Assert.InRange(BinaryPrimitives.ReadInt16LittleEndian(s),-6000,6000));
    }

    [Fact]
    public void MeasurementsCannotTrustSuccessFlagOverActualFormatChannelOrCountFacts()
    {
        OfflineMfMeasurements.Validate(OfflineMfReportFixture.Bytes(), new('B', 40), 122880);
        foreach (var change in new (string, object)[] { ("rate", 48000), ("inputFrames", 100), ("accessUnits", 129), ("payload", "forbidden"),
            ("encodedFrames", 123905), ("encodedEndTime", 20), ("missingRight", 0), ("leftSupport", 0), ("encoderDrainUnits", 122), ("decoderDrainFrames", 123905) })
        {
            var bad = OfflineMfReportFixture.Cycle(1); bad[change.Item1] = change.Item2;
            var bytes = OfflineMfReportFixture.Bytes(OfflineMfReportFixture.Report(OfflineMfReportFixture.Cycle(0), bad, OfflineMfReportFixture.Cycle(2)));
            Assert.Throws<InvalidDataException>(() => OfflineMfMeasurements.Validate(bytes, new('B', 40), 122880));
        }
        foreach (var change in new (string, object)[] { ("leftCorrelation", .3), ("crossRight", .94), ("candidateCriteriaPassed", false) })
        {
            var bad = OfflineMfReportFixture.Cycle(2); bad[change.Item1] = change.Item2;
            var bytes = OfflineMfReportFixture.Bytes(OfflineMfReportFixture.Report(OfflineMfReportFixture.Cycle(0), OfflineMfReportFixture.Cycle(1), bad));
            var error = Assert.Throws<OfflineMfCodecException>(() => OfflineMfMeasurements.Validate(bytes, new('B', 40), 122880));
            Assert.Equal("Metrics", error.Stage); Assert.Equal(2, error.CycleIndex);
        }
        var duplicate = Encoding.UTF8.GetString(OfflineMfReportFixture.Bytes()).Replace("\"version\":2", "\"version\":2,\"version\":2", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => OfflineMfMeasurements.Validate(Encoding.UTF8.GetBytes(duplicate), new('B', 40), 122880));
    }

    [Fact]
    public void CodecFailurePreservesActualStageAndHresultWithoutInventingCleanupCause()
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new{version=2,cycle=0,mode="OfflineMf",source=new string('B',40),codecSucceeded=false,errorStage="Decode",hresult=unchecked((int)0xC00D36B4),shutdownHresult=(int?)null,failedCycleMetrics=(object?)null,audioQualified=false});
        var failure=Assert.Throws<OfflineMfCodecException>(()=>OfflineMfMeasurements.Validate(bytes,new('B',40),122880));
        Assert.Equal("Decode",failure.Stage);Assert.Equal(unchecked((int)0xC00D36B4),failure.NativeHresult);
        var bad=Encoding.UTF8.GetString(bytes).Replace("Decode","untrusted",StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(()=>OfflineMfMeasurements.Validate(Encoding.UTF8.GetBytes(bad),new('B',40),122880));
    }

    [Fact]
    public void RealFinalQueryAndLifetimeFailuresRetainRawCauseWithoutCodecRelabel()
    {
        var empty=new JobAccountingQuery(true,1,0,0,0);var pids=new JobPidQuery(true,0,0,4,8,[],0);
        Assert.Null(OfflineMfCleanup.FinalEmpty(empty,pids,empty,1));
        var denied=OfflineMfCleanup.FinalEmpty(empty with{Succeeded=false,NativeError=5},pids with{Succeeded=false,NativeError=87},empty,1);
        Assert.Equal(new AccountingRejection(AccountingReason.QueryFailed,AccountingStatus.Incomplete,AccountingPhase.Final,5),denied);
        Assert.Equal(87,OfflineMfCleanup.FinalEmpty(empty,pids,empty with{Succeeded=false,NativeError=87},1)!.NativeError);
        Assert.Equal(AccountingReason.LifetimeAccountingGap,OfflineMfCleanup.FinalEmpty(empty with{TotalProcesses=2},pids,empty with{TotalProcesses=2},1)!.Reason);
        Assert.Equal(AccountingReason.UnstableInventory,OfflineMfCleanup.FinalEmpty(empty,pids,empty with{TotalProcesses=2},1)!.Reason);
        Assert.Equal(AccountingReason.FinalJobNotProvenEmpty,OfflineMfCleanup.FinalEmpty(empty,pids with{Assigned=1,Listed=1,Pids=[10]},empty,1)!.Reason);
        Assert.Equal(0,OfflineMfCleanup.FinalEmpty(empty with{NativeError=5},pids,empty,1)!.NativeError);
    }

    [Fact]
    public void FileOnlyPackageLocksExactInventoryAndRejectsChangedBytesAndForeignSource()
    {
        using var f=new PackageFixture();
        using(var p=f.Open()) {Assert.Equal(f.Helper,p.HelperPath);Assert.Throws<IOException>(()=>File.Open(f.Helper,FileMode.Open,FileAccess.Write,FileShare.ReadWrite));}
        Assert.Throws<InvalidDataException>(()=>new OfflineMfPackage(f.ManifestPath,new('0',64),f.Source));
        Assert.Throws<InvalidDataException>(()=>new OfflineMfPackage(f.ManifestPath,f.Hash,new('E',40)));
        File.WriteAllText(f.Helper,"changed");Assert.Throws<InvalidDataException>(()=>f.Open());
    }

    [Theory]
    [InlineData("traversal")]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("mode")]
    [InlineData("version")]
    [InlineData("lifecycles")]
    [InlineData("input")]
    [InlineData("duplicate")]
    [InlineData("duplicate-file")]
    public void ManifestCannotSubstitutePathFileSetOrProtocolLimits(string mutation)
    {
        using var f=new PackageFixture();
        if(mutation=="traversal") f.Change(f.Manifest with{Files=[f.Manifest.Files[0] with{Path="../escape.exe"},..f.Manifest.Files.Skip(1)]});
        if(mutation=="extra") File.WriteAllText(Path.Combine(Path.GetDirectoryName(f.Helper)!,"extra.txt"),"extra");
        if(mutation=="missing") File.Delete(f.Helper);
        if(mutation=="mode") f.Change(f.Manifest with{WireFrameBytes=65537});
        if(mutation=="version") f.Change(f.Manifest with{Version=1});
        if(mutation=="lifecycles") f.Change(f.Manifest with{Lifecycles=1});
        if(mutation=="input") f.Change(f.Manifest with{InputSha256=new('0',64)});
        if(mutation=="duplicate") File.WriteAllText(f.ManifestPath,File.ReadAllText(f.ManifestPath).Replace("\"Version\":3","\"Version\":3,\"Version\":3",StringComparison.Ordinal));
        if(mutation=="duplicate-file") File.WriteAllText(f.ManifestPath,File.ReadAllText(f.ManifestPath).Replace("\"Bytes\":","\"Bytes\":0,\"Bytes\":",StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(()=>f.Open());
    }

    private sealed class PackageFixture:IDisposable
    {
        private readonly string _root=Path.Combine(Path.GetTempPath(),"RoomFlow-offline-file-"+Guid.NewGuid().ToString("N"));
        public string Source=>new('B',40);
        public string ManifestPath{get;}
        public string Helper{get;}
        public string Hash=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ManifestPath)));
        public OfflineMfManifest Manifest{get;private set;}
        public PackageFixture()
        {
            string folder=Path.Combine(_root,"artifacts","run","offline-mf",Source,"win-x64");Directory.CreateDirectory(folder);
            string[] names=["roomflow-offline-mf.exe","RoomFlow.OfflineMf.exe","RoomFlow.OfflineMf.dll","RoomFlow.AirPlay.dll"];
            var files=names.Select(name=>{string p=Path.Combine(folder,name);byte[] bytes=Encoding.UTF8.GetBytes("Synthetic fixture. Never executed. "+name);File.WriteAllBytes(p,bytes);return new ContainmentFile(name,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes)));}).ToArray();
            Helper=Path.Combine(folder,names[0]);ManifestPath=Path.Combine(folder,"offline-mf-manifest.json");
            Manifest=new(3,Source,_root,Environment.OSVersion.VersionString,names[0],names[1],InertLaunchContract.Profile,InertLaunchContract.CreationFlags,65536,8,OfflineMfMeasurements.Version,OfflineMfMeasurements.LifecycleCount,OfflineMfInput.ExpectedSha256,1,Enum.GetValues<OfflineMfCase>().Select(OfflineMfInertContract.Policy).ToArray(),files);Change(Manifest);
        }
        public void Change(OfflineMfManifest value){Manifest=value;File.WriteAllText(ManifestPath,JsonSerializer.Serialize(value));}
        public OfflineMfPackage Open()=>new(ManifestPath,Hash,Source);
        public void Dispose(){PinnedContainmentPackage.RequireWithin(_root,Path.GetTempPath());if(Directory.Exists(_root))Directory.Delete(_root,true);}
    }
}
