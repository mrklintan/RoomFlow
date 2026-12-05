//! Private owned native host. Framed inherited pipes only: never print receiver,
//! credentials, captured audio, metadata, panic payloads or raw OS errors.
use std::{io::{self, Read, Write}, sync::{mpsc, Arc, atomic::{AtomicBool,AtomicU8,Ordering}}, time::{Duration,Instant}};
use openair_capture::process_loopback::ProcessLoopback;
use openair_client::roomflow::{RoomFlowTransport, LogicalTarget, PhysicalTarget, Authentication, EngineError, LogicalState, ClockDiagnostic, PrepareDiagnostic};
use openair_rtsp::{Identity, PeerCredentials};
use serde::Deserialize;
use windows::Win32::{Foundation::{CloseHandle, HANDLE, WAIT_TIMEOUT, GetHandleInformation, SetHandleInformation, HANDLE_FLAG_INHERIT},
    System::Threading::{GetProcessId, GetProcessTimes, WaitForSingleObject}};

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request { id:u64, command:Command }
#[derive(Deserialize)]
#[serde(tag="op", deny_unknown_fields)]
enum Command {
    #[serde(rename="ping")] Ping,
    #[serde(rename="prepare")] Prepare { controller:String, pairing_id:String, signing_seed:[u8;32], groups:Vec<Group>, #[serde(default)] investigation_directory:Option<String> },
    #[serde(rename="pair")] Pair { controller:String, pairing_id:String, signing_seed:[u8;32], address:String },
    #[serde(rename="capture_start")] CaptureStart,
    #[serde(rename="capture_stop")] CaptureStop,
    #[serde(rename="volume")] Volume { logical:u32, percent:u8 },
    #[serde(rename="delay")] Delay { logical:u32, milliseconds:u16, generation:u64, cancel:bool },
    #[serde(rename="stop")] Stop,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Group {id:u32,group_uuid:String,members:Vec<Physical>,volume:u8,delay_ms:u16}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Physical {address:String,device_id:String,authentication:Auth,advertised_features:u64}
#[derive(Deserialize)]
#[serde(tag="mode",deny_unknown_fields)]
enum Auth {
    #[serde(rename="persistent")] Persistent{peer_id:String,ltpk:[u8;32]},
    #[serde(rename="session")] Session{features:u64,status_flags:u32,password_required:bool,access_control:u8,access_type:u8},
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct PinReply {id:u64,pin:Option<String>}
enum Incoming {Request(Request),Audio{id:u64,position:u64,pcm:Vec<i16>},Pin(PinReply), Closed, Invalid}
struct Frame {kind:u8,bytes:Vec<u8>}
struct Parent(HANDLE);
impl Parent {
    fn inherited()->io::Result<Self>{
        let args:Vec<String>=std::env::args().collect();
        if args.len()!=5 || args[1]!="--roomflow-host-v1" {return Err(io::ErrorKind::InvalidInput.into());}
        let handle=HANDLE(isize::from_str_radix(&args[2],16).map_err(|_|io::ErrorKind::InvalidInput)?);
        let pid=args[3].parse::<u32>().map_err(|_|io::ErrorKind::InvalidInput)?;
        let birth=args[4].parse::<u64>().map_err(|_|io::ErrorKind::InvalidInput)?;
        let parent=Self(handle);
        if handle.is_invalid(){return Err(io::ErrorKind::InvalidInput.into());}
        unsafe {
            let mut flags=0;GetHandleInformation(handle,&mut flags).map_err(|_|io::ErrorKind::PermissionDenied)?;
            if flags&HANDLE_FLAG_INHERIT.0==0 || GetProcessId(handle)!=pid {return Err(io::ErrorKind::PermissionDenied.into());}
            let mut created=Default::default();let mut exit=Default::default();let mut kernel=Default::default();let mut user=Default::default();
            GetProcessTimes(handle,&mut created,&mut exit,&mut kernel,&mut user).map_err(|_|io::ErrorKind::PermissionDenied)?;
            let actual=(u64::from(created.dwHighDateTime)<<32)|u64::from(created.dwLowDateTime);
            if actual!=birth || WaitForSingleObject(handle,0)!=WAIT_TIMEOUT {return Err(io::ErrorKind::PermissionDenied.into());}
            SetHandleInformation(handle,HANDLE_FLAG_INHERIT.0,Default::default()).map_err(|_|io::ErrorKind::PermissionDenied)?;
        }
        Ok(parent)
    }
    fn alive(&self)->bool{unsafe{WaitForSingleObject(self.0,0)==WAIT_TIMEOUT}}
}
impl Drop for Parent{fn drop(&mut self){unsafe{let _=CloseHandle(self.0);}}}
fn emit(tx:&mpsc::SyncSender<Frame>,kind:u8,bytes:Vec<u8>)->io::Result<()>{
    if bytes.len()>65536{return Err(io::ErrorKind::InvalidData.into());}
    enqueue(tx, Frame { kind, bytes }, Duration::from_millis(250))
}

fn enqueue(tx: &mpsc::SyncSender<Frame>, mut frame: Frame, timeout: Duration) -> io::Result<()> {
    let deadline = Instant::now() + timeout;
    loop {
        match tx.try_send(frame) {
            Ok(()) => return Ok(()),
            Err(mpsc::TrySendError::Disconnected(_)) => return Err(io::ErrorKind::BrokenPipe.into()),
            Err(mpsc::TrySendError::Full(pending)) => frame = pending,
        }
        let remaining = deadline.saturating_duration_since(Instant::now());
        if remaining.is_zero() { return Err(io::ErrorKind::TimedOut.into()); }
        std::thread::sleep(remaining.min(Duration::from_millis(2)));
    }
}
fn pair_diagnostic_frame(id:u64,state:openair_rtsp::session::PairSetupDiagnostic)->io::Result<Frame>{
    Ok(Frame{kind:9,bytes:serde_json::to_vec(&serde_json::json!({"id":id,"stage":state.stage,"outcome":state.outcome,"http_status":state.http_status,"tlv_error":state.tlv_error,"transport_issue":state.transport_issue,"pin_requested":state.pin_requested,"http_auth":true,"framing_issue":state.framing_issue,"response_protocol":state.response_protocol,"response_framing":state.response_framing,"cseq_present":state.cseq_present})).map_err(|_|io::ErrorKind::InvalidData)?})
}
fn preparation_frame(id:u64,sequence:u16,state:PrepareDiagnostic)->io::Result<Frame>{
 Ok(Frame{kind:10,bytes:serde_json::to_vec(&serde_json::json!({"id":id,"sequence":sequence,"stage":state.stage,"logical":state.logical,"member":state.member,"outcome":state.outcome,"http_status":state.http_status,"tlv_error":state.tlv_error,"framing_issue":state.framing_issue,"response_protocol":state.response_protocol,"response_framing":state.response_framing,"cseq_present":state.cseq_present,"audio_route":state.audio_route})).map_err(|_|io::ErrorKind::InvalidData)?})
}
fn clock_frame(id:u64,states:&[ClockDiagnostic])->io::Result<Frame>{
    if states.is_empty() || states.len()>32{return Err(io::ErrorKind::InvalidData.into());}
    let members:Vec<_>=states.iter().map(|state|serde_json::json!({"logical":state.logical,"member":state.member,"observed":state.observed,"samples":state.samples,"fresh_samples":state.fresh_samples,"clock_activity_fresh":state.clock_activity_fresh,"qualified":state.qualified,"tracked_clocks":state.tracked_clocks,"stage":state.stage,"sync_seen":state.sync_seen,"follow_up_seen":state.follow_up_seen,"one_step_seen":state.one_step_seen,"announce_binding_fresh":state.announce_binding_fresh,"timing_role":state.timing_role,"probe_seen":state.probe_seen,"probe_answered":state.probe_answered,"fresh_probe_samples":state.fresh_probe_samples,"probe_settled":state.probe_settled,"sender_clock_advertised":state.sender_clock_advertised,"packets":state.packets.map(|p|serde_json::json!({"tx_cycles":p.tx_cycles,"tx_failed_cycles":p.tx_failed_cycles,"tx_announces":p.tx_announces,"rx_event":p.rx_event,"rx_general":p.rx_general,"rx_envelope_rejected":p.rx_envelope_rejected,"rx_ignored":p.rx_ignored,"probe_requests":p.probe_requests,"probe_rejected":p.probe_rejected,"probe_responses":p.probe_responses}))})).collect();
    Ok(Frame{kind:8,bytes:serde_json::to_vec(&serde_json::json!({"id":id,"members":members})).map_err(|_|io::ErrorKind::InvalidData)?})
}
fn status_frame(sequence:u64,states:&[LogicalState])->io::Result<Frame>{
    let groups:Vec<_>=states.iter().map(|state|serde_json::json!({"logical":state.id,"active":state.active,"volume":state.volume,"generation":state.generation,"applied_ms":state.applied_ms,"settled":state.settled,"input_frames":state.input_frames,"nonzero_samples":state.nonzero_samples,"peak":state.peak,"encoded_units":state.encoded_units,"sent_units":state.sent_units,"sent_bytes":state.sent_bytes,"fault":state.fault,"cleanup":{"attempted":state.cleanup.attempted,"acknowledged":state.cleanup.acknowledged,"control_joined":state.cleanup.control_joined,"clock_stopped":state.cleanup.clock_stopped}})).collect();
    Ok(Frame{kind:6,bytes:serde_json::to_vec(&serde_json::json!({"sequence":sequence,"groups":groups})).map_err(|_|io::ErrorKind::InvalidData)?})
}
fn terminal_frames(sequence:u64,states:Option<&[LogicalState]>, reason:&str)->io::Result<Vec<Frame>>{
    let mut frames=Vec::new();if let Some(states)=states{frames.push(status_frame(sequence,states)?);}
    frames.push(Frame{kind:7,bytes:serde_json::to_vec(&serde_json::json!({"error":reason}))?});Ok(frames)
}
fn write_frame(sink:&mut impl Write,frame:&Frame)->io::Result<()>{
    let mut header=[0u8;5];header[0]=frame.kind;header[1..].copy_from_slice(&(frame.bytes.len()as u32).to_le_bytes());
    sink.write_all(&header)?;sink.write_all(&frame.bytes)?;sink.flush()
}
fn response(tx:&mpsc::SyncSender<Frame>,id:u64,error:Option<&str>)->io::Result<()>{
    let bytes=serde_json::to_vec(&serde_json::json!({"id":id,"ok":error.is_none(),"error":error})).map_err(|_|io::ErrorKind::InvalidData)?;
    emit(tx,0,bytes)
}
fn input(tx:mpsc::SyncSender<Incoming>){
    let mut source=io::stdin().lock();
    let result=(||->io::Result<()>{loop{
        let mut header=[0u8;5];source.read_exact(&mut header)?;
        let length=u32::from_le_bytes(header[1..].try_into().map_err(|_|io::ErrorKind::InvalidData)?) as usize;
        if length==0 || length>65536{return Err(io::ErrorKind::InvalidData.into());}
        let mut bytes=vec![0u8;length];source.read_exact(&mut bytes)?;
        let item=match header[0]{
            0=>{let parsed=serde_json::from_slice::<Request>(&bytes);bytes.fill(0);Incoming::Request(parsed.map_err(|_|io::ErrorKind::InvalidData)?)},
            1=>{
                if bytes.len()!=4112{return Err(io::ErrorKind::InvalidData.into());}
                let id=u64::from_le_bytes(bytes[..8].try_into().map_err(|_|io::ErrorKind::InvalidData)?);
                let position=u64::from_le_bytes(bytes[8..16].try_into().map_err(|_|io::ErrorKind::InvalidData)?);
                let pcm=bytes[16..].chunks_exact(2).map(|b|i16::from_le_bytes([b[0],b[1]])).collect();bytes.fill(0);
                Incoming::Audio{id,position,pcm}
            },
            4=>{let parsed=serde_json::from_slice::<PinReply>(&bytes);bytes.fill(0);Incoming::Pin(parsed.map_err(|_|io::ErrorKind::InvalidData)?)},
            _=>return Err(io::ErrorKind::InvalidData.into()),
        };
        tx.send(item).map_err(|_|io::ErrorKind::BrokenPipe)?;
    }})();
    let _=tx.send(if matches!(result,Err(ref e) if e.kind()==io::ErrorKind::UnexpectedEof){Incoming::Closed}else{Incoming::Invalid});
}
fn targets(groups:Vec<Group>)->Result<Vec<LogicalTarget>,()>{
    groups.into_iter().map(|g|Ok(LogicalTarget{id:g.id,group_uuid:g.group_uuid,volume:g.volume,delay_ms:g.delay_ms,members:g.members.into_iter().map(|m|Ok(PhysicalTarget{
        address:m.address.parse().map_err(|_|())?,device_id:m.device_id,advertised_features:m.advertised_features,authentication:match m.authentication{
            Auth::Persistent{peer_id,ltpk}=>Authentication::Persistent(PeerCredentials{peer_id:peer_id.into_bytes(),ltpk}),
            Auth::Session{features,status_flags,password_required,access_control,access_type}=>Authentication::Session{features,status_flags,password_required,access_control,access_type},
        },
    })).collect::<Result<Vec<_>,()>>()?})).collect()
}
struct CaptureWorker {stop:Arc<AtomicBool>,failure:Arc<AtomicU8>,thread:Option<std::thread::JoinHandle<()>>}
impl CaptureWorker {
    fn start(output:&mpsc::SyncSender<Frame>)->io::Result<Self>{
        let stop=Arc::new(AtomicBool::new(false));let failure=Arc::new(AtomicU8::new(0));
        let worker_stop=stop.clone();let worker_failure=failure.clone();let output=output.clone();
        let (ready_tx,ready_rx)=mpsc::sync_channel(1);
        let thread=std::thread::Builder::new().name("RoomFlow process loopback MTA".into()).spawn(move||{
            // Construct/use/drop every COM object on this dedicated MTA thread;
            // RTSP requests and feedback cannot stall the capture packet pump.
            let result=(||->io::Result<()>{
                let mut source=match ProcessLoopback::start_excluding_self(){
                    Ok(source)=>{let _=ready_tx.try_send(true);source},
                    Err(_)=>{let _=ready_tx.try_send(false);return Err(io::ErrorKind::Other.into());},
                };
                let mut sequence=0u64;let mut sample_position=0u64;
                while !worker_stop.load(Ordering::Acquire){
                    match source.next_packet(){
                        Ok(Some(packet))=>{
                            let mut bytes=Vec::with_capacity(32+packet.pcm_stereo_le.len());
                            bytes.extend_from_slice(&sequence.to_le_bytes());bytes.extend_from_slice(&sample_position.to_le_bytes());
                            bytes.extend_from_slice(&packet.device_position.to_le_bytes());bytes.extend_from_slice(&packet.qpc_100ns.to_le_bytes());bytes.extend_from_slice(&packet.pcm_stereo_le);
                            sample_position=sample_position.checked_add((packet.pcm_stereo_le.len()/4) as u64).ok_or(io::ErrorKind::InvalidData)?;
                            sequence=sequence.checked_add(1).ok_or(io::ErrorKind::InvalidData)?;
                            emit(&output,2,bytes)?;
                        },Ok(None)=>{},Err(_)=>return Err(io::ErrorKind::Other.into()),
                    }
                }Ok(())
            })();
            if let Err(error) = result {
                let code = if error.kind() == io::ErrorKind::TimedOut { 2 } else { 1 };
                worker_failure.store(code, Ordering::Release);
            }
        })?;
        let worker=Self{stop,failure,thread:Some(thread)};
        if ready_rx.recv_timeout(Duration::from_secs(6))!=Ok(true){return Err(io::ErrorKind::Other.into());}
        Ok(worker)
    }
}
impl Drop for CaptureWorker{fn drop(&mut self){self.stop.store(true,Ordering::Release);if let Some(worker)=self.thread.take(){let _=worker.join();}}}
fn run()->io::Result<()>{
    let parent=Parent::inherited()?;
    let (tx,rx)=mpsc::sync_channel::<Incoming>(4);
    let (out_tx,out_rx)=mpsc::sync_channel::<Frame>(32);
    let writer=std::thread::Builder::new().name("RoomFlow inherited output".into()).spawn(move||->io::Result<()>{
        let mut sink=io::stdout().lock();
        while let Ok(frame)=out_rx.recv(){
            write_frame(&mut sink,&frame)?;
        }Ok(())
    })?;
    let _reader=std::thread::Builder::new().name("RoomFlow inherited input".into()).spawn(move||input(tx))?;
    emit(&out_tx,3,br#"{"protocol":1,"pcmRate":44100,"channels":2,"bits":16,"codec":"mf-aac","runtimeQualified":false}"#.to_vec())?;
    let mut capture:Option<CaptureWorker>=None;let mut transport:Option<RoomFlowTransport>=None;let mut capture_used=false;
    let mut input_position=0u64;let mut last_id=0u64;let mut last_status=Instant::now();let mut status_sequence=0u64;
    let outcome=(||->io::Result<()>{loop{
        if !parent.alive(){return Err(io::ErrorKind::BrokenPipe.into());}
        match capture.as_ref().map(|worker|worker.failure.load(Ordering::Acquire)) {
            Some(1) => return Err(io::ErrorKind::InvalidData.into()),
            Some(2) => return Err(io::ErrorKind::TimedOut.into()),
            _ => {}
        }
        if last_status.elapsed()>=Duration::from_millis(50){
            if let Some(engine)=transport.as_ref(){
                let states=engine.states().map_err(|_|io::ErrorKind::Other)?;
                if states.iter().all(|state|!state.active){return Err(io::ErrorKind::Other.into());}
                let frame=status_frame(status_sequence,&states)?;emit(&out_tx,frame.kind,frame.bytes)?;
                status_sequence=status_sequence.checked_add(1).ok_or(io::ErrorKind::InvalidData)?;
            }
            last_status=Instant::now();
        }
        let incoming=match rx.recv_timeout(Duration::from_millis(100)){
            Ok(item)=>Some(item),Err(mpsc::RecvTimeoutError::Timeout)=>None,Err(_)=>return Err(io::ErrorKind::BrokenPipe.into()),
        };
        if let Some(item)=incoming{match item{
            Incoming::Closed=>break,Incoming::Invalid|Incoming::Pin(_)=>return Err(io::ErrorKind::InvalidData.into()),
            Incoming::Audio{id,position,pcm}=>{
                if id<=last_id || position!=input_position{return Err(io::ErrorKind::InvalidData.into());}last_id=id;
                let result=transport.as_mut().ok_or(io::ErrorKind::InvalidInput)?.send_pcm(&pcm);
                // A terminal failure has no premature negative ACK: its final
                // state is flushed BEFORE the terminal error faults the caller.
                if result.is_err(){return Err(io::ErrorKind::Other.into());}
                response(&out_tx,id,None)?;input_position+=1024;
            },
            Incoming::Request(request)=>{
                if request.id<=last_id{return Err(io::ErrorKind::InvalidData.into());}last_id=request.id;
                let result:Result<bool,&str>=match request.command{
                    Command::Ping=>Ok(false),
                    Command::Pair{controller,pairing_id,mut signing_seed,address}=>{
                        if transport.is_some() || capture_used {Err("pairing-needs-idle-host")} else {
                            let identity=Identity{pairing_id:pairing_id.into_bytes(),signing_seed};signing_seed.fill(0);
                            let paired=(||->Result<PeerCredentials,()>{
                                let address=address.parse().map_err(|_|())?;
                                openair_rtsp::session::pair_setup_roomflow(address,&controller,&identity,&mut || {
                                    let cancelled=||openair_rtsp::SessionError::Io(io::Error::from(io::ErrorKind::Interrupted));
                                    let event=serde_json::to_vec(&serde_json::json!({"id":request.id,"state":"pin-required"})).map_err(|_|cancelled())?;
                                    emit(&out_tx,4,event).map_err(|_|cancelled())?;
                                    pin_reply(rx.recv_timeout(Duration::from_secs(90)),request.id)
                                },&mut |diagnostic|{
                                    emit(&out_tx,9,pair_diagnostic_frame(request.id,diagnostic).map_err(openair_rtsp::SessionError::Io)?.bytes).map_err(openair_rtsp::SessionError::Io)
                                }).map_err(|_|())
                            })();
                            match paired {
                                Ok(peer)=>{
                                    let peer_id=String::from_utf8(peer.peer_id).map_err(|_|io::ErrorKind::InvalidData)?;
                                    emit(&out_tx,5,serde_json::to_vec(&serde_json::json!({"id":request.id,"peer_id":peer_id,"ltpk":peer.ltpk.to_vec()})).map_err(|_|io::ErrorKind::InvalidData)?)?;
                                    Ok(false)
                                },Err(_)=>Err("pairing-failed"),
                            }
                        }
                    },
                    Command::Prepare{controller,pairing_id,mut signing_seed,groups,investigation_directory}=>{
                        if transport.is_some(){Err("engine-already-prepared")}else{
                            let identity=Identity{pairing_id:pairing_id.into_bytes(),signing_seed};signing_seed.fill(0);
                            out_tx.send(preparation_frame(request.id,0,PrepareDiagnostic::initial())?).map_err(|_|io::ErrorKind::BrokenPipe)?;
                            let mut preparation_sequence=1u16;
                            match targets(groups).map_err(|_|EngineError::InvalidRequest).and_then(|groups|RoomFlowTransport::prepare(groups,&controller,&identity,investigation_directory.map(|path|openair_rtsp::setup_observation::SetupInvestigation::new(path.into())),|states|{
                                out_tx.send(clock_frame(request.id,states).map_err(|_|EngineError::Stopped)?).map_err(|_|EngineError::Stopped)
                            },|stage|{
                                if preparation_sequence>=512{return Err(EngineError::Stopped);}
                                let frame=preparation_frame(request.id,preparation_sequence,stage).map_err(|_|EngineError::Stopped)?;preparation_sequence+=1;
                                out_tx.send(frame).map_err(|_|EngineError::Stopped)
                            })){
                                Ok(engine)=>{transport=Some(engine);Ok(false)},Err(EngineError::Unsupported)=>Err("receiver-audio-unsupported"),Err(EngineError::AccessDenied)=>Err("receiver-access-denied"),Err(EngineError::Clock)=>Err("receiver-clock-unqualified"),Err(EngineError::Codec)=>Err("encoder-prepare-failed"),Err(_)=>Err("engine-prepare-failed"),
                            }
                        }
                    },
                    Command::CaptureStart=>{
                        if capture_used{Err("capture-single-use")}else{capture_used=true;match CaptureWorker::start(&out_tx){Ok(value)=>{capture=Some(value);Ok(false)},Err(_)=>Err("capture-start-failed")}}
                    },
                    Command::CaptureStop=>{capture=None;Ok(false)},
                    Command::Volume{logical,percent}=>match transport.as_mut().ok_or("engine-not-prepared").and_then(|t|t.set_volume(logical,percent).map_err(|_|"volume-failed")){Ok(())=>Ok(false),Err(e)=>Err(e)},
                    Command::Delay{logical,milliseconds,generation,cancel}=>match transport.as_mut().ok_or("engine-not-prepared").and_then(|t|t.set_delay(logical,milliseconds,generation,cancel).map_err(|_|"delay-failed")){Ok(())=>Ok(false),Err(e)=>Err(e)},
                    Command::Stop=>{capture=None;let cleanup=if let Some(mut engine)=transport.take(){let result=engine.stop();let states=engine.states().map_err(|_|io::ErrorKind::Other)?;let frame=status_frame(status_sequence,&states)?;emit(&out_tx,frame.kind,frame.bytes)?;status_sequence+=1;result}else{Ok(())};match cleanup{Ok(_)=>Ok(true),Err(_)=>Err("engine-stop-failed")}},
                };
                response(&out_tx,request.id,result.as_ref().err().copied())?;
                match result{Ok(true)=>break,Err("volume-failed"|"delay-failed")=>{},Err(_)=>return Err(io::ErrorKind::Other.into()),_=>{}}
            },
        }}
    }
    Ok(())})();
    if let Err(ref error) = outcome {
        let states=transport.as_ref().map(|engine|engine.states()).transpose().map_err(|_|io::ErrorKind::Other)?;
        let reason = if error.kind() == io::ErrorKind::TimedOut {
            "host-output-timeout"
        } else if capture.as_ref().is_some_and(|worker|worker.failure.load(Ordering::Acquire)==1) {
            "capture-worker-failed"
        } else { "engine-terminal-failure" };
        for frame in terminal_frames(status_sequence,states.as_deref(),reason)?{
            // FIFO admission, followed by writer flush/join below. A healthy
            // reader sees final state before terminal failure/EOF. An unread
            // broken pipe cannot establish delivery; original-owner deadlines
            // still govern failure cleanup, never a fabricated receipt.
            out_tx.send(frame).map_err(|_|io::ErrorKind::BrokenPipe)?;
        }
    }
    // Terminal frames are admitted before any potentially stalled OS cleanup.
    // Captured data may interleave, but FIFO order keeps state before failure.
    drop(capture);
    let cleanup=transport.map(|mut engine|engine.stop()).transpose().map_err(|_|io::Error::from(io::ErrorKind::Other));
    drop(out_tx);writer.join().map_err(|_|io::ErrorKind::Other)??;
    outcome.and(cleanup.map(|_|()))
}
fn main()->std::process::ExitCode{if run().is_ok(){std::process::ExitCode::SUCCESS}else{std::process::ExitCode::from(2)}}

fn pin_reply(reply:Result<Incoming,mpsc::RecvTimeoutError>,id:u64)->Result<String,openair_rtsp::SessionError>{
    let issue=match reply{
        Ok(Incoming::Pin(PinReply{id:actual,pin:Some(pin)})) if actual==id&&valid_pin(&pin)=>return Ok(pin),
        Err(mpsc::RecvTimeoutError::Timeout)=>io::ErrorKind::TimedOut,
        Err(mpsc::RecvTimeoutError::Disconnected)=>io::ErrorKind::BrokenPipe,
        _=>io::ErrorKind::Interrupted,
    };Err(openair_rtsp::SessionError::Io(issue.into()))
}
fn valid_pin(pin:&str)->bool{
    // Accept the receiver's numeric AirPlay PIN or formatted HomeKit setup code.
    pin.len()<=16 && pin.bytes().all(|b|b.is_ascii_digit() || b==b'-') &&
        (4..=8).contains(&pin.bytes().filter(|b|b.is_ascii_digit()).count())
}

#[cfg(test)]mod terminal_tests{
 use super::*;
 #[test]fn roomflow_expired_clock_frame_uses_actual_timing_observation_and_production_mapping(){
  let path=std::env::var("ROOMFLOW_EXPIRED_CLOCK_SCALARS").unwrap();let values:serde_json::Value=serde_json::from_slice(&std::fs::read(path).unwrap()).unwrap();let a=values.as_array().unwrap();assert_eq!(a.len(),10);
  let observation=(a[0].as_bool().unwrap(),a[1].as_u64().unwrap()as u8,a[2].as_u64().unwrap()as u8,a[3].as_bool().unwrap(),a[4].as_bool().unwrap(),a[5].as_u64().unwrap()as u8,a[6].as_u64().unwrap()as u32,a[7].as_u64().unwrap()as u32,a[8].as_u64().unwrap()as u32,a[9].as_bool().unwrap());
  let state=ClockDiagnostic::from_observation(1,1,1,observation);assert!(!state.qualified);assert!(!state.announce_binding_fresh);assert_eq!(state.fresh_samples,3);
  let absent=ClockDiagnostic::from_observation(1,2,1,(false,0,0,false,false,1,0,0,0,false));let frame=clock_frame(1,&[state,absent]).unwrap();
  let mut bytes=Vec::new();write_frame(&mut bytes,&frame).unwrap();let hex:String=bytes.iter().map(|byte|format!("{byte:02X}")).collect();let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(std::env::var("ROOMFLOW_CLOCK_FIXTURE").unwrap()).unwrap();file.write_all(hex.as_bytes()).unwrap();
 }

 #[test]fn roomflow_sender_clock_frame_uses_actual_measured_role_mapping(){let values:serde_json::Value=serde_json::from_slice(&std::fs::read(std::env::var("ROOMFLOW_SENDER_CLOCK_SCALARS").unwrap()).unwrap()).unwrap();let a=values.as_array().unwrap();let probe=openair_client::roomflow::ProbeObservation{advertised:a[0].as_bool().unwrap(),seen:a[1].as_u64().unwrap()as u32,answered:a[2].as_u64().unwrap()as u32,fresh:a[3].as_u64().unwrap()as u8,settled:a[4].as_bool().unwrap(),qualified:true};let state=ClockDiagnostic::from_readiness(1,1,0,((false,0,0,false,false,0,0,0,0,false),probe,a[5].as_u64().unwrap()as u8));assert!(state.qualified);assert_eq!(state.timing_role,2);let mut bytes=Vec::new();write_frame(&mut bytes,&clock_frame(1,&[state]).unwrap()).unwrap();let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(std::env::var("ROOMFLOW_SENDER_CLOCK_FIXTURE").unwrap()).unwrap();file.write_all(bytes.iter().map(|byte|format!("{byte:02X}")).collect::<String>().as_bytes()).unwrap();}
 #[test]fn roomflow_pin_timeout_is_distinct_from_cancel_and_disconnection(){
  for(reply,want)in [(Err(mpsc::RecvTimeoutError::Timeout),io::ErrorKind::TimedOut),(Err(mpsc::RecvTimeoutError::Disconnected),io::ErrorKind::BrokenPipe),(Ok(Incoming::Pin(PinReply{id:1,pin:None})),io::ErrorKind::Interrupted)]{
   match pin_reply(reply,1){Err(openair_rtsp::SessionError::Io(error))=>assert_eq!(error.kind(),want),_=>panic!("unexpected PIN result")}
  }
  assert_eq!(pin_reply(Ok(Incoming::Pin(PinReply{id:1,pin:Some("1234".into())})),1).unwrap(),"1234");
 }
 #[test]fn roomflow_http_framing_failure_reaches_actual_pair_serializer_without_private_header_data(){
  let raw=b"HTTP/1.1 200 OK\r\nServer: PrivateDevice\r\nContent-Length: 0\r\nTransfer-Encoding: chunked\r\n\r\n";
  let error=openair_rtsp::http_auth::read_response(&mut std::io::Cursor::new(raw)).unwrap_err();let state=openair_rtsp::session::PairSetupDiagnostic{stage:2,outcome:0,http_status:None,tlv_error:None,transport_issue:0,pin_requested:false,framing_issue:0,response_protocol:0,response_framing:0,cseq_present:false}.failed(&openair_rtsp::SessionError::Io(error));
  assert_eq!(state.http_status,Some(200));assert_eq!(state.framing_issue,5);let frame=pair_diagnostic_frame(1,state).unwrap();assert!(!String::from_utf8_lossy(&frame.bytes).contains("PrivateDevice"));
  if let Ok(path)=std::env::var("ROOMFLOW_HTTP_FAILURE_FIXTURE"){let mut bytes=Vec::new();write_frame(&mut bytes,&frame).unwrap();let hex:String=bytes.iter().map(|byte|format!("{byte:02X}")).collect();let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(path).unwrap();file.write_all(hex.as_bytes()).unwrap();}
 }
 #[test]fn roomflow_pair_diagnostic_serializer_is_scalar_only_before_pin(){
  let frame=pair_diagnostic_frame(1,openair_rtsp::session::PairSetupDiagnostic{stage:3,outcome:3,http_status:Some(403),tlv_error:None,transport_issue:0,pin_requested:false,framing_issue:0,response_protocol:0,response_framing:0,cseq_present:false}).unwrap();assert_eq!(frame.kind,9);
  if let Ok(path)=std::env::var("ROOMFLOW_PAIR_FIXTURE"){let mut bytes=Vec::new();write_frame(&mut bytes,&frame).unwrap();let hex:String=bytes.iter().map(|byte|format!("{byte:02X}")).collect();let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(path).unwrap();file.write_all(hex.as_bytes()).unwrap();}
 }
 #[test]fn roomflow_cleanup_final_state_frame_reports_acknowledgements_separately_from_closed_workers(){
  let state=LogicalState{cleanup:openair_client::roomflow::CleanupState{attempted:2,acknowledged:1,control_joined:true,clock_stopped:true},id:1,active:false,volume:25,generation:0,applied_ms:0,settled:true,input_frames:1024,nonzero_samples:10,peak:100,encoded_units:1,sent_units:1,sent_bytes:300,fault:1};
  let frame=status_frame(0,&[state]).unwrap();if let Ok(path)=std::env::var("ROOMFLOW_CLEANUP_FIXTURE"){let mut bytes=Vec::new();write_frame(&mut bytes,&frame).unwrap();let hex:String=bytes.iter().map(|byte|format!("{byte:02X}")).collect();let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(path).unwrap();file.write_all(hex.as_bytes()).unwrap();}
 }
 #[test]fn roomflow_capability_schema_failure_frame_preserves_stage_and_closed_response_facts(){
  let mut state=PrepareDiagnostic::initial();state.stage=17;state.logical=1;state.member=1;
  let error=openair_rtsp::stream::parse_roomflow_audio_info(b"not a plist").unwrap_err();state.session(&error);assert_eq!(state.audio_route,6);assert_eq!(state.outcome,7);
  state.session(&openair_rtsp::SessionError::CapabilitySchema{issue:openair_rtsp::stream::CapabilitySchemaIssue::ExtendedValue,facts:openair_rtsp::http_auth::Facts{status:Some(200),protocol:3,framing:1,cseq_present:true}});
  let frame=preparation_frame(1,0,state).unwrap();assert_eq!(state.audio_route,12);
  if let Ok(path)=std::env::var("ROOMFLOW_INFO_SCHEMA_FIXTURE"){let mut bytes=Vec::new();write_frame(&mut bytes,&frame).unwrap();let hex:String=bytes.iter().map(|byte|format!("{byte:02X}")).collect();let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(path).unwrap();file.write_all(hex.as_bytes()).unwrap();}
 }
 #[test]fn roomflow_packet_clock_frame_exports_only_observations_without_qualifying(){
  let mut state=ClockDiagnostic::from_observation(1,1,1,(false,0,0,false,false,0,0,0,0,false));
  state.packets=Some(openair_client::roomflow::PacketObservation{tx_cycles:9,tx_failed_cycles:2,tx_announces:3,rx_event:5,rx_general:2,rx_envelope_rejected:1,rx_ignored:1,probe_requests:4,probe_rejected:1,probe_responses:3});
  let frame=clock_frame(1,&[state]).unwrap();let data:serde_json::Value=serde_json::from_slice(&frame.bytes).unwrap();assert_eq!(data["members"][0]["packets"]["tx_cycles"],9);assert_eq!(data["members"][0]["qualified"],false);
  if let Ok(path)=std::env::var("ROOMFLOW_PACKET_CLOCK_FIXTURE"){let mut bytes=Vec::new();write_frame(&mut bytes,&frame).unwrap();let hex:String=bytes.iter().map(|byte|format!("{byte:02X}")).collect();let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(path).unwrap();file.write_all(hex.as_bytes()).unwrap();}
 }
 #[test]fn roomflow_clock_frame_is_bounded_and_contains_only_member_scalars(){
  let states=[ClockDiagnostic{packets:None,logical:1,member:1,observed:true,samples:3,fresh_samples:3,clock_activity_fresh:true,qualified:true,tracked_clocks:1,stage:1,sync_seen:3,follow_up_seen:3,one_step_seen:0,announce_binding_fresh:true,timing_role:1,probe_seen:0,probe_answered:0,fresh_probe_samples:0,probe_settled:false,sender_clock_advertised:false},ClockDiagnostic{packets:None,logical:1,member:2,observed:false,samples:0,fresh_samples:0,clock_activity_fresh:false,qualified:false,tracked_clocks:1,stage:1,sync_seen:0,follow_up_seen:0,one_step_seen:0,announce_binding_fresh:false,timing_role:0,probe_seen:0,probe_answered:0,fresh_probe_samples:0,probe_settled:false,sender_clock_advertised:false}];
  let frame=clock_frame(1,&states).unwrap();assert_eq!(frame.kind,8);let data:serde_json::Value=serde_json::from_slice(&frame.bytes).unwrap();assert_eq!(data["members"].as_array().unwrap().len(),2);assert!(clock_frame(1,&[]).is_err());
  if let Ok(path)=std::env::var("ROOMFLOW_CLOCK_FIXTURE"){
   let mut bytes=Vec::new();write_frame(&mut bytes,&frame).unwrap();let hex:String=bytes.iter().map(|byte|format!("{byte:02X}")).collect();let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(path).unwrap();file.write_all(hex.as_bytes()).unwrap();
  }
 }
 #[test]fn actual_terminal_producer_orders_final_last_room_before_failure(){
  let state=LogicalState{cleanup:Default::default(),id:1,active:false,volume:25,generation:0,applied_ms:0,settled:false,input_frames:1024,nonzero_samples:100,peak:12000,encoded_units:1,sent_units:1,sent_bytes:250,fault:3};
  let frames=terminal_frames(0,Some(&[state]),"engine-terminal-failure").unwrap();assert_eq!(frames.iter().map(|frame|frame.kind).collect::<Vec<_>>(),vec![6,7]);
  let mut bytes=Vec::new();for frame in &frames{write_frame(&mut bytes,frame).unwrap();}
  if let Ok(path)=std::env::var("ROOMFLOW_TERMINAL_FIXTURE"){
   let hex:String=bytes.iter().map(|byte|format!("{byte:02X}")).collect();let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(path).unwrap();file.write_all(hex.as_bytes()).unwrap();
  }
 }
}

#[cfg(test)]mod preparation_diagnostic_tests{
 use super::*;
 #[test]fn roomflow_preparation_actual_session_classifier_and_host_serializer_emit_safe_scalar_fixture(){
  let error=openair_rtsp::SessionError::Http(403);let mut stage=PrepareDiagnostic::initial();stage.stage=17;stage.logical=1;stage.member=1;stage.session(&error);
  assert_eq!(stage.outcome,5);assert_eq!(stage.http_status,Some(403));let frame=preparation_frame(1,1,stage).unwrap();let mut bytes=Vec::new();write_frame(&mut bytes,&preparation_frame(1,0,PrepareDiagnostic{stage:17,logical:1,member:1,..PrepareDiagnostic::initial()}).unwrap()).unwrap();write_frame(&mut bytes,&frame).unwrap();
  if let Ok(path)=std::env::var("ROOMFLOW_PREPARATION_FIXTURE"){std::fs::write(path,bytes.iter().map(|byte|format!("{byte:02X}")).collect::<String>()).unwrap();}
  let value:serde_json::Value=serde_json::from_slice(&frame.bytes).unwrap();assert_eq!(value["stage"],17);assert_eq!(value["outcome"],5);assert_eq!(value.as_object().unwrap().len(),13);
 }
 #[test]fn roomflow_preparation_io_crypto_and_http_categories_never_use_error_text(){
  let mut stage=PrepareDiagnostic::initial();stage.session(&openair_rtsp::SessionError::Io(io::Error::new(io::ErrorKind::TimedOut,"secretPIN-device-address")));assert_eq!(stage.outcome,1);let frame=preparation_frame(1,0,stage).unwrap();assert!(!String::from_utf8(frame.bytes).unwrap().contains("secretPIN"));
  stage.session(&openair_rtsp::SessionError::CredentialsRejected);assert_eq!(stage.outcome,5);
  let error=openair_rtsp::http_auth::read_response(&mut io::Cursor::new(b"HTTP/1.1 200 OK\r\nContent-Length: 0\r\nTransfer-Encoding: chunked\r\n\r\n")).unwrap_err();stage.session(&openair_rtsp::SessionError::Io(error));assert_eq!(stage.outcome,3);assert_eq!(stage.http_status,Some(200));assert_eq!(stage.framing_issue,5);
 }
}

#[cfg(test)]mod control_framing_diagnostic_tests{
 use super::*;
 #[test]fn roomflow_control_actual_reader_failure_passes_classifier_and_serializer_without_response_values(){
  let error=openair_rtsp::connection::read_bounded_control_plain(&mut io::Cursor::new(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nContent-Length: bad\r\nServer: PRIVATEDEVICE\r\n\r\n")).unwrap_err();
  let mut state=PrepareDiagnostic{stage:22,logical:1,member:1,..PrepareDiagnostic::initial()};state.io(&error);assert_eq!(state.outcome,3);assert_eq!(state.http_status,Some(200));assert_eq!(state.framing_issue,4);assert_eq!(state.response_protocol,3);assert!(state.cseq_present);
  let mut bytes=Vec::new();write_frame(&mut bytes,&preparation_frame(1,0,PrepareDiagnostic{stage:22,logical:1,member:1,..PrepareDiagnostic::initial()}).unwrap()).unwrap();let frame=preparation_frame(1,1,state).unwrap();assert!(!String::from_utf8(frame.bytes.clone()).unwrap().contains("PRIVATEDEVICE"));write_frame(&mut bytes,&frame).unwrap();
  let denial=openair_rtsp::connection::read_bounded_control_plain(&mut io::Cursor::new(b"RTSP/1.0 501 Not Implemented\r\nCSeq: 7\r\n\r\n")).unwrap();let status=openair_rtsp::connection::status_code(&denial).unwrap();assert_eq!(status,501);let mut rejected=PrepareDiagnostic::initial();rejected.session(&openair_rtsp::SessionError::Http(status));assert_eq!(rejected.outcome,6);assert_eq!(rejected.http_status,Some(501));
  if let Ok(path)=std::env::var("ROOMFLOW_CONTROL_FIXTURE"){std::fs::write(path,bytes.iter().map(|byte|format!("{byte:02X}")).collect::<String>()).unwrap();}
 }
}

#[cfg(test)]mod setup_investigation_tests{
 use super::*;
 #[test]fn roomflow_setup_prepare_optional_path_is_strict_and_backward_compatible(){for extra in ["",",\"investigation_directory\":null",",\"investigation_directory\":\"C:/synthetic/setup-attempt\""]{let json=format!("{{\"id\":1,\"command\":{{\"op\":\"prepare\",\"controller\":\"synthetic\",\"pairing_id\":\"synthetic\",\"signing_seed\":{:?},\"groups\":[]{} }}}}",[0u8;32],extra);let request:Request=serde_json::from_str(&json).unwrap();assert!(matches!(request.command,Command::Prepare{..}));}assert!(serde_json::from_str::<Request>(r#"{"id":1,"command":{"op":"prepare","controller":"synthetic","pairing_id":"synthetic","signing_seed":[],"groups":[],"raw_keys":true}}"#).is_err());}
}

#[cfg(test)]
mod output_queue_tests {
    use super::*;

    fn frame(value: u8) -> Frame { Frame { kind: 2, bytes: vec![value] } }

    #[test]
    fn stalled_reader_receives_both_frames_in_order() {
        let (tx, rx) = mpsc::sync_channel(1);
        enqueue(&tx, frame(1), Duration::ZERO).unwrap();
        let reader = std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(20));
            assert_eq!(rx.recv().unwrap().bytes, [1]);
            assert_eq!(rx.recv().unwrap().bytes, [2]);
        });
        enqueue(&tx, frame(2), Duration::from_secs(1)).unwrap();
        reader.join().unwrap();
    }

    #[test]
    fn distinguishes_a_stalled_reader_from_a_closed_pipe() {
        let (tx, rx) = mpsc::sync_channel(1);
        enqueue(&tx, frame(1), Duration::ZERO).unwrap();
        assert_eq!(enqueue(&tx, frame(2), Duration::ZERO).unwrap_err().kind(), io::ErrorKind::TimedOut);
        drop(rx);
        assert_eq!(enqueue(&tx, frame(2), Duration::ZERO).unwrap_err().kind(), io::ErrorKind::BrokenPipe);
    }
}
