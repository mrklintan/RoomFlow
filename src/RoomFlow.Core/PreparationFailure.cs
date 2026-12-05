using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
namespace RoomFlow.Core;

// Closed diagnostic facts plus an app-generated local investigation reference; never exception text or protocol secrets.
public enum PreparationStage { Unknown, Factory, Catalog, RoutingReservation, HostLaunch, HostHandshake, MuteWitness, GuardianLaunch, GuardianHandshake, GuardianReservation, ReceiverCredentials, ControllerCredentials, ReceiverPrepare, RequestValidation, ClockStart, EncoderPrepare, ReceiverAuthentication, ReceiverInfo, ReceiverAuthSetup, TimingSetup, StreamSetup, EventChannel, PeerSetup, DataChannel, InitialVolume, ClockQualification, Record, Anchor, WorkerStart, CaptureReady, RoutingCommit, Ready }
public enum PreparationFailureKind { Unknown, Timeout, Io, InvalidFraming, PeerClosed, Denied, HttpRejected, ProtocolInvalid, CryptoRejected, Codec, InvalidRequest, Other, ClockUnqualified }
public enum PreparationCauseKind { Other, RoomFlow, Cancelled, Timeout, InvalidData, Io, Unauthorized, Json, Crypto, Argument, InvalidOperation, NotSupported, Com, Aggregate, TypeInitialization, Invocation, Format, Overflow }
public enum PreparationErrorCode { Unknown, AccessDenied, FileNotFound, PathNotFound, InvalidArgument, NotSupported, ClassNotRegistered, Timeout, Unexpected }
public sealed record PreparationCause(PreparationCauseKind Kind,PreparationErrorCode Code);
public enum ReceiverAudioRoute { Unknown, AdvertisedBufferedPtp, InfoFeaturesRejected, InfoFormatRejected, VerifiedBufferedPtp, AdvertisedFeaturesRejected, InfoInvalidPlist, InfoRootType, InfoFeaturesType, InfoLegacyContainer, InfoLegacyValue, InfoExtendedContainer, InfoExtendedValue, InfoExtendedLimit, InfoConflictingFormats }
public sealed record PreparationFailureDetails(PreparationStage Stage,PreparationFailureKind Outcome,ImmutableArray<PreparationCause> Causes=default,int LogicalOrdinal=0,int MemberOrdinal=0,int? HttpStatus=null,int? TlvError=null,PairSetupFramingIssue FramingIssue=PairSetupFramingIssue.None,int StoredAuthorizationMembers=0,int SessionAuthorizationMembers=0,HttpResponseProtocol ResponseProtocol=HttpResponseProtocol.Unknown,HttpResponseFraming ResponseFraming=HttpResponseFraming.Unknown,bool ResponseCSeqPresent=false,ReceiverAudioRoute AudioRoute=ReceiverAudioRoute.Unknown,ReceiverTargetComparison? TargetComparison=null,SetupInvestigationReference? SetupInvestigation=null);
public sealed record SetupInvestigationReference(string Directory,int FileCount);
public static class PreparationFailures
{
    public static RoomFlowException Wrap(Exception error,PreparationStage stage,ErrorCode code=ErrorCode.SessionFailed)
    {
        if(error is RoomFlowException {Preparation:not null} existing)return existing;
        var known=error as RoomFlowException;
        return new RoomFlowException(known?.Code??code,known?.Message??UserMessage(stage),error)
        {PreparationCheckpoint=known?.PreparationCheckpoint??PreparationCheckpoint.Unknown,TargetChange=known?.TargetChange??ReceiverTargetChange.None,
         Preparation=new(stage,error is TimeoutException or OperationCanceledException?PreparationFailureKind.Timeout:error is EndOfStreamException?PreparationFailureKind.PeerClosed:error is InvalidDataException?PreparationFailureKind.InvalidFraming:error is IOException?PreparationFailureKind.Io:error is UnauthorizedAccessException?PreparationFailureKind.Denied:error is JsonException?PreparationFailureKind.ProtocolInvalid:error is CryptographicException?PreparationFailureKind.CryptoRejected:PreparationFailureKind.Other,Causes(error),TargetComparison:known?.TargetComparison)};
    }
    public static string UserMessage(PreparationStage stage)=>"Playback could not start while "+(stage switch
    {
        PreparationStage.ReceiverCredentials or PreparationStage.ControllerCredentials=>"reading saved receiver authorization",
        PreparationStage.HostLaunch or PreparationStage.HostHandshake=>"starting the audio engine",
        PreparationStage.RoutingReservation or PreparationStage.MuteWitness or PreparationStage.GuardianLaunch or PreparationStage.GuardianHandshake or PreparationStage.GuardianReservation=>"preparing Windows audio routing",
        PreparationStage.ReceiverAuthentication or PreparationStage.ReceiverPrepare=>"authorizing the receiver",
        PreparationStage.ReceiverInfo=>"reading receiver capabilities",
        PreparationStage.EncoderPrepare=>"preparing the audio encoder",
        PreparationStage.ClockStart or PreparationStage.ClockQualification or PreparationStage.Anchor=>"synchronizing the receiver clock",
        PreparationStage.CaptureReady=>"starting Windows audio capture",
        PreparationStage.RoutingCommit=>"switching Windows audio output",
        PreparationStage.TimingSetup or PreparationStage.StreamSetup or PreparationStage.EventChannel or PreparationStage.PeerSetup or PreparationStage.DataChannel or PreparationStage.InitialVolume or PreparationStage.Record=>"preparing the receiver connection",
        _=>"preparing playback"
    })+".";
    public static ImmutableArray<PreparationCause> Causes(Exception error)
    {
        var result=ImmutableArray.CreateBuilder<PreparationCause>();var queue=new Queue<Exception>();var seen=new HashSet<Exception>(ReferenceEqualityComparer.Instance);queue.Enqueue(error);
        while(queue.Count>0 && result.Count<8)
        {
            var current=queue.Dequeue();if(!seen.Add(current))continue;
            var kind=current switch{RoomFlowException=>PreparationCauseKind.RoomFlow,OperationCanceledException=>PreparationCauseKind.Cancelled,TimeoutException=>PreparationCauseKind.Timeout,InvalidDataException=>PreparationCauseKind.InvalidData,IOException=>PreparationCauseKind.Io,UnauthorizedAccessException=>PreparationCauseKind.Unauthorized,JsonException=>PreparationCauseKind.Json,CryptographicException=>PreparationCauseKind.Crypto,ArgumentException=>PreparationCauseKind.Argument,InvalidOperationException=>PreparationCauseKind.InvalidOperation,NotSupportedException=>PreparationCauseKind.NotSupported,COMException=>PreparationCauseKind.Com,TypeInitializationException=>PreparationCauseKind.TypeInitialization,System.Reflection.TargetInvocationException=>PreparationCauseKind.Invocation,FormatException=>PreparationCauseKind.Format,OverflowException=>PreparationCauseKind.Overflow,AggregateException=>PreparationCauseKind.Aggregate,_=>PreparationCauseKind.Other};
            var code=unchecked((uint)current.HResult) switch{0x80070005=>PreparationErrorCode.AccessDenied,0x80070002=>PreparationErrorCode.FileNotFound,0x80070003=>PreparationErrorCode.PathNotFound,0x80070057=>PreparationErrorCode.InvalidArgument,0x80004001 or 0x80070032=>PreparationErrorCode.NotSupported,0x80040154=>PreparationErrorCode.ClassNotRegistered,0x800705B4 or 0x80131505=>PreparationErrorCode.Timeout,0x8000FFFF=>PreparationErrorCode.Unexpected,_=>PreparationErrorCode.Unknown};
            result.Add(new(kind,code));
            if(current is AggregateException aggregate){foreach(var inner in aggregate.InnerExceptions.Take(8-result.Count))queue.Enqueue(inner);}else if(current.InnerException is {} inner)queue.Enqueue(inner);
        }
        return result.ToImmutable();
    }
}
