using System.Text;
using System.Text.Json;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class SanitizedDiagnosticsTests
{
 [Fact]public async Task ExportHasOnlyBoundedTypedFieldsAndNeverCopiesPrivateErrorOrReceiverData()
 {
  var diagnostics=new SanitizedDiagnostics("SECRET-not-a-build-fingerprint");for(int count=0;count<1000;count++)diagnostics.Record((ErrorCode)999);
  var id=new ReceiverId("device:AABBCCDDEEFF-private-name");var snapshot=new SessionSnapshot(SessionPhase.Faulted,[id],[],[new(ErrorCode.PairingRejected,@"SECRET PIN 1234 C:\private\song.aiff 192.0.2.1")],true,0,false){CleanupPending=true};
  diagnostics.Update(snapshot,Enumerable.Range(0,100).Select(_=>new ReceiverStreamTelemetry(false,999,9999,false,-1,-1,99999,-1,-1,-1,999)));
  using var destination=new MemoryStream();await diagnostics.ExportSanitizedAsync(destination,default);Assert.InRange(destination.Length,1,65536);
  string json=Encoding.UTF8.GetString(destination.ToArray());Assert.DoesNotContain("SECRET",json);Assert.DoesNotContain("AABB",json);Assert.DoesNotContain("192.0.2.1",json);Assert.DoesNotContain("song",json);Assert.DoesNotContain("1234",json);
  using var document=JsonDocument.Parse(json);var root=document.RootElement;Assert.Equal(128,root.GetProperty("events").GetArrayLength());Assert.Equal(16,root.GetProperty("rooms").GetArrayLength());Assert.Equal("Faulted",root.GetProperty("phase").GetString());Assert.Equal(JsonValueKind.Null,root.GetProperty("sourceFingerprint").ValueKind);Assert.Equal(0,root.GetProperty("rooms")[0].GetProperty("inputFrames").GetInt64());
 }
 [Fact]public async Task ExportRequiresAnExplicitCallerAndHonorsCancelledWrites()
 {
  var diagnostics=new SanitizedDiagnostics(new string('A',64));using var output=new MemoryStream();using var cancellation=new CancellationTokenSource();cancellation.Cancel();
  await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>diagnostics.ExportSanitizedAsync(output,cancellation.Token));Assert.Equal(0,output.Length);
 }
}
