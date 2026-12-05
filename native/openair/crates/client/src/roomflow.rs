//! Explicit Start/Stop with capability-selected encrypted authentication. No
//! PairingStore, metadata/media-remote dispatch, CLI overrides or denial retry.
use std::{collections::HashSet, io::{Read, Write}, net::{IpAddr, Shutdown, SocketAddr, TcpStream},
    sync::{Arc, Mutex, mpsc, atomic::{AtomicBool, Ordering}}, thread::JoinHandle, time::{Duration, Instant}};
use openair_audio_codec::AacEncoder;
use crate::continuous_delay::ContinuousDelay;
use crate::logical_fanout::{LogicalQueue, SubmitError};

// 48 AAC input blocks at 44.1 kHz cover two consecutive 500 ms socket
// writes to stereo members, within the existing two-second playout lead.
const ROOM_QUEUE_BLOCKS: usize = 48;
use crate::stream_counters::StreamCounters;
use openair_audio_rtp::{AudioCipher, ControlChannel, build_buffered_audio_block, AAC_44100_F24_2_SSRC};
use openair_rtsp::{Identity, PeerCredentials, StreamFormat, StreamSession};
pub use openair_timing::ptp::{ProbeObservation,PacketObservation};
use openair_timing::{PtpMaster, ptp_now_ns, ptp_ns_to_secs_frac};

#[derive(Clone, Copy, Debug)]
pub enum EngineError { InvalidRequest, Unsupported, Pairing, AccessDenied, Setup, Clock, Codec, Transport, Stopped }
/// Closed scalar-only preparation observation. Stage numbers match Core.PreparationStage.
#[derive(Clone,Copy,Debug)]
pub struct PrepareDiagnostic {pub stage:u8,pub logical:u8,pub member:u8,pub outcome:u8,pub http_status:Option<u16>,pub tlv_error:Option<u8>,pub framing_issue:u8,pub response_protocol:u8,pub response_framing:u8,pub cseq_present:bool,pub audio_route:u8}
impl PrepareDiagnostic {
 pub fn initial()->Self{Self{stage:13,logical:0,member:0,outcome:0,http_status:None,tlv_error:None,framing_issue:0,response_protocol:0,response_framing:0,cseq_present:false,audio_route:0}}
 fn enter(&mut self,stage:u8,logical:u8,member:u8){let audio_route=if self.logical==logical&&self.member==member{self.audio_route}else{0};*self=Self{stage,logical,member,audio_route,..Self::initial()};}
 pub fn io(&mut self,error:&std::io::Error){self.outcome=match error.kind(){std::io::ErrorKind::TimedOut|std::io::ErrorKind::WouldBlock=>1,std::io::ErrorKind::InvalidData=>3,std::io::ErrorKind::UnexpectedEof|std::io::ErrorKind::ConnectionReset|std::io::ErrorKind::BrokenPipe=>4,std::io::ErrorKind::PermissionDenied=>5,_=>2};if let Some(detail)=openair_rtsp::http_auth::failure(error){self.http_status=detail.facts.status;self.framing_issue=detail.reason;self.response_protocol=detail.facts.protocol;self.response_framing=detail.facts.framing;self.cseq_present=detail.facts.cseq_present;if detail.reason==17{self.outcome=8;}}}
 pub fn session(&mut self,error:&openair_rtsp::SessionError){
  use openair_rtsp::SessionError;match error{
   SessionError::CapabilitySchema{issue,facts}=>{self.audio_route=5+*issue as u8;self.outcome=7;self.http_status=facts.status;self.response_protocol=facts.protocol;self.response_framing=facts.framing;self.cseq_present=facts.cseq_present;},
   SessionError::Io(error)=>self.io(error),SessionError::Http(status)=>{self.http_status=Some(*status);self.outcome=if matches!(status,401|403|470){5}else{6};},SessionError::AuthorizationRequired=>{self.http_status=Some(470);self.outcome=5;},SessionError::CredentialsRejected=>self.outcome=5,
   SessionError::Pairing(_)=>{let detail=openair_rtsp::session::PairSetupDiagnostic{stage:0,outcome:0,http_status:None,tlv_error:None,transport_issue:0,pin_requested:false,framing_issue:0,response_protocol:0,response_framing:0,cseq_present:false}.failed(error);self.tlv_error=detail.tlv_error;self.outcome=if detail.outcome==6{8}else{7};},_=>self.outcome=7,
  }
 }
 fn finish(&mut self,error:EngineError){if self.outcome==0{self.outcome=match error{EngineError::InvalidRequest|EngineError::Unsupported=>10,EngineError::AccessDenied=>5,EngineError::Pairing=>8,EngineError::Clock=>12,EngineError::Codec=>9,_=>11};}}
}
#[derive(Clone,Copy,Debug)]
pub struct ClockDiagnostic {pub packets:Option<PacketObservation>,pub logical:u32,pub member:u8,pub observed:bool,pub samples:u8,pub fresh_samples:u8,pub clock_activity_fresh:bool,pub qualified:bool,pub tracked_clocks:u8,pub stage:u8,pub sync_seen:u32,pub follow_up_seen:u32,pub one_step_seen:u32,pub announce_binding_fresh:bool,pub timing_role:u8,pub probe_seen:u32,pub probe_answered:u32,pub fresh_probe_samples:u8,pub probe_settled:bool,pub sender_clock_advertised:bool}
impl ClockDiagnostic {
    pub fn from_observation(logical:u32,member:u8,stage:u8,observation:openair_timing::ptp::ClockObservationDetails)->Self{
        let(observed,samples,fresh_samples,clock_activity_fresh,qualified,tracked_clocks,sync_seen,follow_up_seen,one_step_seen,announce_binding_fresh)=observation;
        Self{packets:None,logical,member,observed,samples,fresh_samples,clock_activity_fresh,qualified,tracked_clocks,stage,sync_seen,follow_up_seen,one_step_seen,announce_binding_fresh,timing_role:if qualified{1}else{0},probe_seen:0,probe_answered:0,fresh_probe_samples:0,probe_settled:false,sender_clock_advertised:false}
    }
    pub fn from_readiness(logical:u32,member:u8,stage:u8,readiness:(openair_timing::ptp::ClockObservationDetails,openair_timing::ptp::ProbeObservation,u8))->Self{
        let(observation,probe,role)=readiness;let mut state=Self::from_observation(logical,member,stage,observation);state.timing_role=role;state.qualified=matches!(role,1|2);state.probe_seen=probe.seen;state.probe_answered=probe.answered;state.fresh_probe_samples=probe.fresh;state.probe_settled=probe.settled;state.sender_clock_advertised=probe.advertised;state
    }
}
fn clock_diagnostics(groups:&[Group],ptp:&PtpMaster,stage:u8)->Vec<ClockDiagnostic>{
 groups.iter().flat_map(|group|group.members.iter().enumerate().map(move |(index,member)|{let peer=member.session().peer_ip();let mut state=ClockDiagnostic::from_readiness(group.id,(index+1)as u8,stage,ptp.readiness_observation(peer));state.packets=Some(ptp.packet_observation(peer));state})).collect()
}

pub enum Authentication {
    Persistent(PeerCredentials),
    Session{features:u64,status_flags:u32,password_required:bool,access_control:u8,access_type:u8},
}
impl Authentication {
    fn valid(&self)->bool{match self{
        Self::Persistent(peer)=>!peer.peer_id.is_empty() && peer.peer_id.len()<=256 && peer.ltpk!=[0;32],
        Self::Session{features,status_flags,password_required,access_control,access_type}=>
            openair_core::types::Features(*features).supports_transient_pairing() && status_flags&0x288==0 && !password_required && *access_control==0 && *access_type==0,
    }}
}
trait TerminalSession{fn teardown_terminal(&mut self)->bool;fn close_terminal(&self);}
impl TerminalSession for StreamSession{fn teardown_terminal(&mut self)->bool{self.teardown_roomflow().is_ok()}fn close_terminal(&self){self.close_roomflow();}}
struct PreparedSession<T:TerminalSession>{session:Option<T>,armed:bool}
impl<T:TerminalSession> PreparedSession<T>{fn new(session:T)->Self{Self{session:Some(session),armed:false}}fn arm(&mut self){self.armed=true;}fn transfer(mut self)->T{self.session.take().unwrap()}}
impl<T:TerminalSession> std::ops::Deref for PreparedSession<T>{type Target=T;fn deref(&self)->&T{self.session.as_ref().unwrap()}}
impl<T:TerminalSession> std::ops::DerefMut for PreparedSession<T>{fn deref_mut(&mut self)->&mut T{self.session.as_mut().unwrap()}}
impl<T:TerminalSession> Drop for PreparedSession<T>{fn drop(&mut self){if let Some(session)=self.session.as_mut(){if self.armed{let _=session.teardown_terminal();}session.close_terminal();}}}
pub struct PhysicalTarget { pub address:SocketAddr,pub device_id:String,pub authentication:Authentication,pub advertised_features:u64 }
fn auth_error(error:openair_rtsp::SessionError)->EngineError{match error{
    openair_rtsp::SessionError::AuthorizationRequired|openair_rtsp::SessionError::Http(401|403|470)=>EngineError::AccessDenied,
    _=>EngineError::Pairing,
}}
pub struct LogicalTarget { pub id: u32, pub group_uuid: String, pub members: Vec<PhysicalTarget>, pub volume: u8, pub delay_ms:u16 }

struct EventChannel { socket: TcpStream, failed: Arc<AtomicBool>, thread: Option<JoinHandle<()>> }
impl EventChannel {
    fn open(ip: IpAddr, port: u16, keys: Option<([u8;32],[u8;32])>) -> Result<Self, EngineError> {
        let (read_key, write_key) = keys.ok_or(EngineError::Pairing)?;
        if port == 0 { return Err(EngineError::Setup); }
        let socket = openair_core::net::connect_roomflow(SocketAddr::new(ip, port)).map_err(|_| EngineError::Transport)?;
        let mut reader = socket.try_clone().map_err(|_| EngineError::Transport)?;
        reader.set_read_timeout(Some(Duration::from_millis(500))).map_err(|_| EngineError::Transport)?;
        let mut writer = socket.try_clone().map_err(|_| EngineError::Transport)?;
        let failed = Arc::new(AtomicBool::new(false));let worker_failed = failed.clone();
        let thread = std::thread::Builder::new().name("RoomFlow receiver events".into()).spawn(move || {
            let result = (|| -> std::io::Result<()> {
                let mut rx = openair_crypto::ChaChaChannel::new(&read_key);
                let mut tx = openair_crypto::ChaChaChannel::new(&write_key);
                let mut message = Vec::new();
                loop {
                    let mut length = [0u8;2];
                    // Keep partial-frame reads intact. A timeout after any consumed
                    // byte fails this channel; never start another counter/frame.
                    match reader.read(&mut length[..1]) {
                        Ok(0) => return Err(std::io::ErrorKind::UnexpectedEof.into()),
                        Ok(_) => {},
                        Err(e) if e.kind()==std::io::ErrorKind::TimedOut || e.kind()==std::io::ErrorKind::WouldBlock => continue,
                        Err(e) => return Err(e),
                    }
                    reader.read_exact(&mut length[1..])?;
                    let count = u16::from_le_bytes(length) as usize;
                    if count == 0 || count > 1024 { return Err(std::io::ErrorKind::InvalidData.into()); }
                    let mut frame = vec![0u8; count+18];frame[..2].copy_from_slice(&length);reader.read_exact(&mut frame[2..])?;
                    let plain = rx.decrypt(&frame).map_err(|_| std::io::ErrorKind::InvalidData)?;
                    if message.len()+plain.len()>65536 { return Err(std::io::ErrorKind::InvalidData.into()); }
                    message.extend_from_slice(&plain);
                    while let Some(total)=openair_rtsp::message::message_len(&message) {
                        if total>message.len() || total>65536 { return Err(std::io::ErrorKind::InvalidData.into()); }
                        let request: Vec<u8> = message.drain(..total).collect();
                        let head=openair_rtsp::message::header_block_end(&request).ok_or(std::io::ErrorKind::InvalidData)?;
                        let headers=std::str::from_utf8(&request[..head]).map_err(|_| std::io::ErrorKind::InvalidData)?;
                        let cseq=openair_rtsp::message::header_value(headers,"CSeq").ok_or(std::io::ErrorKind::InvalidData)?;
                        if cseq.is_empty() || cseq.len()>10 || !cseq.bytes().all(|b|b.is_ascii_digit()) {return Err(std::io::ErrorKind::InvalidData.into());}
                        let response=format!("RTSP/1.0 200 OK\r\nCSeq: {cseq}\r\nContent-Length: 0\r\n\r\n");
                        writer.write_all(&tx.encrypt(response.as_bytes()).map_err(|_| std::io::ErrorKind::InvalidData)?)?;
                    }
                }
            })();
            if result.is_err() {worker_failed.store(true,Ordering::Release);}
        }).map_err(|_| EngineError::Transport)?;
        Ok(Self {socket,failed,thread:Some(thread)})
    }
}
impl Drop for EventChannel {
    fn drop(&mut self) {let _=self.socket.shutdown(Shutdown::Both);if let Some(thread)=self.thread.take(){let _=thread.join();}}
}
struct Member { session: Option<StreamSession>, data: TcpStream, cipher: AudioCipher, events: Option<EventChannel>, _control: ControlChannel, closed: bool, clock_binding:Option<(u64,u8)> }
impl Member{fn session(&self)->&StreamSession{self.session.as_ref().unwrap()}fn session_mut(&mut self)->&mut StreamSession{self.session.as_mut().unwrap()}}
impl Drop for Member {
    fn drop(&mut self) {if !self.closed {if let Some(session)=self.session.as_mut(){let _=session.teardown_roomflow();}}let _=self.data.shutdown(Shutdown::Both);}
}
struct Group { id:u32, encoder:AacEncoder, members:Vec<Member>, delay:ContinuousDelay }
impl Drop for Group {fn drop(&mut self){let _=self.encoder.close();}}
#[derive(Clone,Copy,Debug,Default)]pub struct CleanupState{pub attempted:u8,pub acknowledged:u8,pub control_joined:bool,pub clock_stopped:bool}
#[derive(Clone,Copy,Debug)]pub struct LogicalState {pub cleanup:CleanupState,pub id:u32,pub active:bool,pub volume:u8,pub generation:u64,pub applied_ms:u16,pub settled:bool,pub input_frames:u64,pub nonzero_samples:u64,pub peak:u16,pub encoded_units:u64,pub sent_units:u64,pub sent_bytes:u64,pub fault:u8}
fn publish_counters(state:&mut LogicalState,counters:&StreamCounters){state.input_frames=counters.input_frames;state.nonzero_samples=counters.nonzero_samples;state.peak=counters.peak;state.encoded_units=counters.encoded_units;state.sent_units=counters.sent_units;state.sent_bytes=counters.sent_bytes;}
#[derive(Clone,Copy)]
struct Controls {volume:u8,generation:u64,delay_ms:u16,cancel:bool}
trait GroupControl{fn volume(&mut self,value:u8)->Result<(),EngineError>;fn feedback(&mut self)->Result<(),EngineError>;fn close(&mut self)->bool;}
struct ControlMember{session:StreamSession,events:EventChannel,closed:bool}
impl GroupControl for ControlMember{
 fn volume(&mut self,value:u8)->Result<(),EngineError>{self.session.set_volume(volume_db(value)).map_err(|_|EngineError::Transport)}
 fn feedback(&mut self)->Result<(),EngineError>{self.session.feedback().map_err(|_|EngineError::Transport)}
 fn close(&mut self)->bool{if self.closed{return false;}self.closed=true;let acknowledged=self.session.teardown_roomflow().is_ok();let _=self.events.socket.shutdown(Shutdown::Both);if let Some(worker)=self.events.thread.take(){let _=worker.join();}acknowledged}
}
impl Drop for ControlMember{fn drop(&mut self){if !self.closed{let _=self.close();}}}
fn run_control<C:GroupControl>(mut members:Vec<C>,controls:Arc<Mutex<Controls>>,state:Arc<Mutex<LogicalState>>,stop:Arc<AtomicBool>,failed:Arc<AtomicBool>){
 let mut confirmed=state.lock().unwrap().volume;let mut feedback=Instant::now();
 let result=(||->Result<(),EngineError>{while !stop.load(Ordering::Acquire){
  let requested=controls.lock().map_err(|_|EngineError::Stopped)?.volume;
  if requested!=confirmed{let mut all=true;for member in &mut members{if stop.load(Ordering::Acquire){all=false;break;}member.volume(requested)?;}if all{confirmed=requested;state.lock().map_err(|_|EngineError::Stopped)?.volume=requested;}}
  if feedback.elapsed()>=Duration::from_secs(1){for member in &mut members{if stop.load(Ordering::Acquire){break;}member.feedback()?;}feedback=Instant::now();}
  std::thread::park_timeout(Duration::from_millis(25));
 }Ok(())})();
 if result.is_err()&&!stop.load(Ordering::Acquire){failed.store(true,Ordering::Release);stop.store(true,Ordering::Release);if let Ok(mut state)=state.lock(){state.active=false;state.fault=2;}}
 let attempted=members.len()as u8;let mut acknowledged=0;for member in &mut members{if member.close(){acknowledged+=1;}}
 if let Ok(mut state)=state.lock(){state.cleanup.attempted=attempted;state.cleanup.acknowledged=acknowledged;}
}
// Nonblocking sends retain the offset within an encrypted block. Backpressure
// can clear before playout even when it lasts longer than a socket timeout.
fn write_audio_block(
    socket: &mut impl Write, mut bytes: &[u8], mut may_send: impl FnMut() -> Result<(), EngineError>,
) -> Result<(), EngineError> {
    use std::io::ErrorKind;
    while !bytes.is_empty() {
        may_send()?;
        match socket.write(bytes) {
            Ok(0) => return Err(EngineError::Transport),
            Ok(count) => bytes = &bytes[count..],
            Err(error) if error.kind() == ErrorKind::WouldBlock =>
                std::thread::park_timeout(Duration::from_millis(2)),
            Err(error) if error.kind() == ErrorKind::Interrupted => continue,
            Err(_) => return Err(EngineError::Transport),
        }
    }
    Ok(())
}

struct GroupWorker {id:u32,queue:LogicalQueue<Vec<i16>>,controls:Arc<Mutex<Controls>>,state:Arc<Mutex<LogicalState>>,stop:Arc<AtomicBool>,thread:Option<JoinHandle<Result<(),EngineError>>>,control_thread:Option<JoinHandle<()>>,timelines:Vec<(IpAddr,u64,u8)>}
impl GroupWorker {
    fn start(mut group:Group,play_origin:u64,volume:u8)->Result<Self,EngineError>{
        let id=group.id;
        let timelines=group.members.iter().map(|member|member.clock_binding.map(|(clock,role)|(member.session().peer_ip(),clock,role)).ok_or(EngineError::Clock)).collect::<Result<Vec<_>,_>>()?;
        let controls=Arc::new(Mutex::new(Controls{volume,generation:0,delay_ms:group.delay.requested_ms(),cancel:false}));
        let state=Arc::new(Mutex::new(LogicalState{cleanup:CleanupState::default(),id,active:true,volume,generation:0,applied_ms:0,settled:group.delay.requested_ms()==0,input_frames:0,nonzero_samples:0,peak:0,encoded_units:0,sent_units:0,sent_bytes:0,fault:0}));
        let (queue,rx,active)=LogicalQueue::<Vec<i16>>::new(ROOM_QUEUE_BLOCKS);let stop=Arc::new(AtomicBool::new(false));
        let control_failed=Arc::new(AtomicBool::new(false));
        let event_failures:Vec<_>=group.members.iter().map(|member|member.events.as_ref().unwrap().failed.clone()).collect();
        let control_members:Vec<_>=group.members.iter_mut().map(|member|{member.closed=true;ControlMember{session:member.session.take().unwrap(),events:member.events.take().unwrap(),closed:false}}).collect();
        let (cc,cs,ct,cf)=(controls.clone(),state.clone(),stop.clone(),control_failed.clone());
        let control_thread=std::thread::Builder::new().name("RoomFlow logical control".into()).spawn(move||run_control(control_members,cc,cs,ct,cf)).map_err(|_|EngineError::Transport)?;
        let worker_controls=controls.clone();let worker_state=state.clone();let worker_stop=stop.clone();
        let thread=match std::thread::Builder::new().name("RoomFlow logical audio".into()).spawn(move||{
            let mut counters=StreamCounters::default();
            let result=(||->Result<(),EngineError>{
                let mut previous=Controls{volume,generation:0,delay_ms:group.delay.requested_ms(),cancel:false};let mut delay_token=0;
                while !worker_stop.load(Ordering::Acquire) && active.load(Ordering::Acquire){
                    let pcm=match rx.recv_timeout(Duration::from_millis(100)){Ok(pcm)=>pcm,Err(mpsc::RecvTimeoutError::Timeout)=>continue,Err(_)=>break};
                    counters.observe(&pcm);
                    let desired=*worker_controls.lock().map_err(|_|EngineError::Stopped)?;
                    if control_failed.load(Ordering::Acquire){return Err(EngineError::Transport);}
                    if desired.generation!=previous.generation {
                        delay_token=group.delay.set_target(desired.delay_ms).map_err(|_|EngineError::InvalidRequest)?;
                    }
                    if desired.cancel && (!previous.cancel || desired.generation!=previous.generation){let _=group.delay.cancel_target(delay_token).map_err(|_|EngineError::InvalidRequest)?;}
                    previous=desired;
                    let delayed=group.delay.process_block(&pcm).map_err(|_|EngineError::Codec)?;
                    let units=group.encoder.encode(&delayed.pcm_stereo).map_err(|_|EngineError::Codec)?;
                    counters.encoded_units=counters.encoded_units.saturating_add(units.len()as u64);
                    for unit in units {
                        if unit.payload.len()>65497{return Err(EngineError::Codec);}
                        let deadline=play_origin.checked_add(unit.encoded_origin_samples.checked_mul(1_000_000_000).ok_or(EngineError::Clock)?/44100).ok_or(EngineError::Clock)?;
                        if ptp_now_ns().saturating_add(20_000_000)>=deadline{return Err(EngineError::Clock);}
                        let sequence=u32::try_from(unit.encoded_origin_samples/1024).map_err(|_|EngineError::Clock)?;
                        for (member_index,member) in group.members.iter_mut().enumerate() {
                            if event_failures[member_index].load(Ordering::Acquire){return Err(EngineError::Transport);}
                            let block=build_buffered_audio_block(&mut member.cipher,sequence,unit.encoded_origin_samples as u32,AAC_44100_F24_2_SSRC,&unit.payload);
                            write_audio_block(&mut member.data, &block, || {
                                if worker_stop.load(Ordering::Acquire) { return Err(EngineError::Stopped); }
                                if ptp_now_ns().saturating_add(20_000_000) >= deadline { return Err(EngineError::Clock); }
                                Ok(())
                            })?;
                            counters.sent_bytes=counters.sent_bytes.saturating_add(block.len()as u64);
                        }
                        counters.sent_units=counters.sent_units.saturating_add(1);
                    }
                    let mut status=worker_state.lock().map_err(|_|EngineError::Stopped)?;
                    // Never resurrect a group removed by bounded fanout overflow.
                    if !status.active {break;}
                    publish_counters(&mut status,&counters);
                    status.generation=desired.generation;status.applied_ms=delayed.applied_ms;status.settled=delayed.settled;
                }Ok(())
            })();
            if let Ok(mut status)=worker_state.lock(){status.active=false;publish_counters(&mut status,&counters);status.fault=if worker_stop.load(Ordering::Acquire){status.fault}else{match result{Ok(())=>status.fault,Err(EngineError::Codec)=>3,Err(EngineError::Clock)=>4,Err(_)=>2}};}
            // Stereo members share one worker/encoder and fail as a single room.
            worker_stop.store(true,Ordering::Release);
            for member in &mut group.members{let _=member.data.shutdown(Shutdown::Both);}
            let _=result;group.encoder.close().map_err(|_|EngineError::Codec)
        }){Ok(worker)=>worker,Err(_)=>{stop.store(true,Ordering::Release);let _=control_thread.join();return Err(EngineError::Transport);}};
        Ok(Self{id,queue,controls,state,stop,thread:Some(thread),control_thread:Some(control_thread),timelines})
    }
    fn deactivate(&self){self.queue.deactivate();self.stop.store(true,Ordering::Release);if let Ok(mut state)=self.state.lock(){state.active=false;}}
    fn stop_queue(&self, reason: SubmitError) {
        if let Ok(mut state) = self.state.lock() {
            if state.fault == 0 {
                state.fault = match reason { SubmitError::Full => 1, SubmitError::Closed => 2 };
            }
            state.active = false;
        }
        self.stop.store(true, Ordering::Release);
    }
}
impl Drop for GroupWorker {fn drop(&mut self){self.deactivate();if let Some(worker)=self.thread.take(){let _=worker.join();}if let Some(worker)=self.control_thread.take(){let _=worker.join();}}}
pub struct RoomFlowTransport {groups:Vec<GroupWorker>,_ptp:Option<PtpMaster>,poisoned:bool}

fn validate(targets:&[LogicalTarget], controller:&str, identity:&Identity) -> Result<(),EngineError> {
    if targets.is_empty() || targets.len()>16 || controller.is_empty() || controller.len()>256 ||
        identity.pairing_id.is_empty() || identity.pairing_id.len()>256 {return Err(EngineError::InvalidRequest);}
    let mut ids=HashSet::new();let mut addresses=HashSet::new();let mut device_ids=HashSet::new();let mut groups=HashSet::new();
    for target in targets {
        if !ids.insert(target.id) || target.volume>100 || target.delay_ms>1000 || target.delay_ms%5!=0 || target.members.is_empty() || target.members.len()>2 ||
            target.group_uuid.len()!=36 || !groups.insert(&target.group_uuid) {return Err(EngineError::InvalidRequest);}
        for (i,b) in target.group_uuid.bytes().enumerate() {
            if [8,13,18,23].contains(&i) {if b!=b'-'{return Err(EngineError::InvalidRequest);}}
            else if !b.is_ascii_hexdigit(){return Err(EngineError::InvalidRequest);}
        }
        for member in &target.members {
            if member.address.port()==0 || member.address.ip().is_unspecified() || member.address.ip().is_multicast() ||
                member.device_id.is_empty() || member.device_id.len()>256 || !member.authentication.valid() ||
                member.advertised_features&openair_rtsp::stream::ROOMFLOW_AUDIO_FEATURES!=openair_rtsp::stream::ROOMFLOW_AUDIO_FEATURES ||
                !addresses.insert(member.address.ip()) || !device_ids.insert(&member.device_id) {return Err(EngineError::InvalidRequest);}
        }
    }
    Ok(())
}
fn volume_db(percent:u8)->f32 {if percent==0 {-144.0} else {-30.0+30.0*f32::from(percent)/100.0}}

impl RoomFlowTransport {
    pub fn prepare(targets:Vec<LogicalTarget>, controller:&str, identity:&Identity, investigation:Option<openair_rtsp::setup_observation::SetupInvestigation>, mut diagnostic:impl FnMut(&[ClockDiagnostic])->Result<(),EngineError>,mut progress:impl FnMut(PrepareDiagnostic)->Result<(),EngineError>) -> Result<Self,EngineError> {
        let mut stage=PrepareDiagnostic::initial();
        let result=(||{
        progress(stage)?;
        validate(&targets,controller,identity)?;
        let peers:Vec<IpAddr>=targets.iter().flat_map(|g|g.members.iter().map(|m|m.address.ip())).collect();
        stage.enter(14,0,0);progress(stage)?;
        let ptp=PtpMaster::start_multi(&peers).map_err(|error|{stage.io(&error);EngineError::Clock})?;
        let volumes:Vec<u8>=targets.iter().map(|target|target.volume).collect();
        let mut groups=Vec::new();
        for (group_index,target) in targets.into_iter().enumerate() {
            let ordinal=(group_index+1)as u8;
            let group_peers:Vec<IpAddr>=target.members.iter().map(|m|m.address.ip()).collect();
            let delay=ContinuousDelay::with_initial_delay(target.delay_ms).map_err(|_|EngineError::InvalidRequest)?;
            stage.enter(15,ordinal,0);progress(stage)?;
            let mut group=Group{id:target.id,encoder:AacEncoder::new().map_err(|_| EngineError::Codec)?,members:Vec::new(),delay};
            for (member_index,member) in target.members.into_iter().enumerate() {
                let member_ordinal=(member_index+1)as u8;
                stage.enter(16,ordinal,member_ordinal);stage.audio_route=1;progress(stage)?;
                // One preselected authentication route only. Rejected saved
                // credentials or receiver access denials never trigger session fallback.
                let connection=match member.authentication{
                    Authentication::Persistent(peer)=>openair_rtsp::session::pair_verify_roomflow(member.address,controller,identity.clone(),peer),
                    Authentication::Session{..}=>openair_rtsp::session::pair_transient_roomflow(member.address,controller),
                }.map_err(|error|{stage.session(&error);auth_error(error)})?;
                let mut session=PreparedSession::new(StreamSession::from_connection(connection).map_err(|error|{stage.session(&error);EngineError::Setup})?);
                if let Some(writer)=&investigation{session.investigate_setup(writer.clone(),ordinal.into(),member_ordinal.into());}
                stage.enter(17,ordinal,member_ordinal);progress(stage)?;
                // Required authentication failure never becomes a warning/skip.
                let info=session.roomflow_audio_info().map_err(|error|{stage.session(&error);EngineError::Setup})?;
                if !info.permits(member.advertised_features){stage.audio_route=if info.conflicting_formats{14}else if info.aac_buffered==Some(false){3}else{2};return Err(EngineError::Unsupported);}
                stage.audio_route=if info.features.is_some(){4}else{1};
                let features=info.features.unwrap_or(member.advertised_features);
                if openair_core::types::Features(features).needs_auth_setup(){stage.enter(18,ordinal,member_ordinal);progress(stage)?;session.auth_setup().map_err(|error|{stage.session(&error);EngineError::Pairing})?;}
                stage.enter(19,ordinal,member_ordinal);progress(stage)?;
                let control=ControlChannel::bind().map_err(|error|{stage.io(&error);EngineError::Transport})?;
                session.arm();
                session.setup_roomflow_timing(controller,&target.group_uuid,ptp.clock_id).map_err(|error|{stage.session(&error);EngineError::Setup})?;
                if !ptp.confirm_advertised_clock(member.address.ip(),ptp.clock_id){return Err(EngineError::Clock);}
                stage.enter(21,ordinal,member_ordinal);progress(stage)?;
                let events=EventChannel::open(member.address.ip(),session.ports.event_port,session.event_keys())?;
                stage.enter(26,ordinal,member_ordinal);progress(stage)?;
                session.record(0,0).map_err(|error|{stage.session(&error);EngineError::Setup})?;
                stage.enter(20,ordinal,member_ordinal);progress(stage)?;
                session.setup_stream(StreamFormat::AacBuffered,control.port).map_err(|error|{stage.session(&error);EngineError::Setup})?;
                stage.enter(22,ordinal,member_ordinal);progress(stage)?;
                session.set_roomflow_peers(&group_peers).map_err(|error|{stage.session(&error);EngineError::Clock})?;
                stage.enter(23,ordinal,member_ordinal);progress(stage)?;
                let data=openair_core::net::connect_roomflow(SocketAddr::new(member.address.ip(),session.ports.data_port)).map_err(|error|{stage.io(&error);EngineError::Transport})?;
                data.set_nonblocking(true).map_err(|error|{stage.io(&error);EngineError::Transport})?;
                let cipher=AudioCipher::new(&session.shk);
                stage.enter(24,ordinal,member_ordinal);progress(stage)?;
                session.set_volume(volume_db(target.volume)).map_err(|error|{stage.session(&error);EngineError::Transport})?;
                group.members.push(Member{session:Some(session.transfer()),data,cipher,events:Some(events),_control:control,closed:false,clock_binding:None});
            }
            groups.push(group);
        }
        // All requested physical members must reach RECORD before any PCM is
        // accepted. No member dropping, replacement, reconnect or fallback.
        stage.enter(25,0,0);progress(stage)?;
        let clock_deadline=Instant::now()+Duration::from_secs(5);
        while groups.iter().flat_map(|group|group.members.iter()).any(|member|ptp.ready_timeline_for(member.session().peer_ip()).is_none()){
            if Instant::now()>=clock_deadline{diagnostic(&clock_diagnostics(&groups,&ptp,1))?;return Err(EngineError::Clock);}
            std::thread::sleep(Duration::from_millis(25));
        }
        diagnostic(&clock_diagnostics(&groups,&ptp,0))?;
        let play_origin=ptp_now_ns().checked_add(2_000_000_000).ok_or(EngineError::Clock)?;
        for (group_index,group) in groups.iter_mut().enumerate() {for (member_index,member) in group.members.iter_mut().enumerate() {
            stage.enter(27,(group_index+1)as u8,(member_index+1)as u8);progress(stage)?;
            let(timeline,role)=ptp.ready_timeline_for(member.session().peer_ip()).ok_or(EngineError::Clock)?;
            member.clock_binding=Some((timeline.gm_id,role));
            let (secs,frac)=anchor_time(play_origin,timeline.offset_ns)?;
            member.session_mut().set_rate_anchor(timeline.gm_id,0,secs,frac,1).map_err(|error|{stage.session(&error);EngineError::Clock})?;
        }}
        stage.enter(28,0,0);progress(stage)?;
        let workers=groups.into_iter().zip(volumes).map(|(group,volume)|GroupWorker::start(group,play_origin,volume)).collect::<Result<Vec<_>,_>>()?;
        stage.enter(31,0,0);progress(stage)?;
        Ok(Self{groups:workers,_ptp:Some(ptp),poisoned:false})
        })();
        if let Err(error)=result{stage.finish(error);progress(stage)?;}
        result
    }
    pub fn states(&self)->Result<Vec<LogicalState>,EngineError>{self.groups.iter().map(|group|group.state.lock().map(|state|{let mut snapshot=*state;snapshot.active &= group.queue.active();snapshot}).map_err(|_|EngineError::Stopped)).collect()}
    pub fn send_pcm(&mut self,pcm:&[i16])->Result<(),EngineError>{
        if self.poisoned{return Err(EngineError::Stopped);}
        if pcm.len()!=2048{return Err(EngineError::InvalidRequest);}
        let ptp=self._ptp.as_ref().ok_or(EngineError::Stopped)?;
        let pcm=Arc::new(pcm.to_vec());let mut remaining=0;
        for group in &self.groups {
            if !group.state.lock().map_err(|_|EngineError::Stopped)?.active {continue;}
            if group.timelines.iter().any(|(peer,clock,role)|ptp.ready_timeline_for(*peer).is_none_or(|(current,current_role)|current.gm_id!=*clock||current_role!=*role)){group.deactivate();if let Ok(mut state)=group.state.lock(){state.fault=4;}continue;}
            // Never wait for another room's codec, feedback or TCP stream.
            match group.queue.submit(pcm.clone()) {
                Ok(()) => remaining += 1,
                Err(reason) => group.stop_queue(reason),
            }
        }
        if remaining==0{self.poisoned=true;return Err(EngineError::Transport);}Ok(())
    }
    pub fn set_volume(&mut self,logical:u32,percent:u8)->Result<(),EngineError>{
        if self.poisoned || percent>100{return Err(EngineError::InvalidRequest);}
        let group=self.groups.iter().find(|g|g.id==logical).ok_or(EngineError::InvalidRequest)?;
        if !group.state.lock().map_err(|_|EngineError::Stopped)?.active{return Err(EngineError::Transport);}
        group.controls.lock().map_err(|_|EngineError::Stopped)?.volume=percent;Ok(())
    }
    pub fn set_delay(&mut self,logical:u32,milliseconds:u16,generation:u64,cancel:bool)->Result<(),EngineError>{
        if self.poisoned || milliseconds>1000 || milliseconds%5!=0 || generation==0{return Err(EngineError::InvalidRequest);}
        let group=self.groups.iter().find(|g|g.id==logical).ok_or(EngineError::InvalidRequest)?;
        if !group.state.lock().map_err(|_|EngineError::Stopped)?.active{return Err(EngineError::Transport);}
        let mut controls=group.controls.lock().map_err(|_|EngineError::Stopped)?;
        if cancel {if controls.generation==generation{controls.cancel=true;}}
        else {if generation<=controls.generation{return Err(EngineError::InvalidRequest);}controls.generation=generation;controls.delay_ms=milliseconds;controls.cancel=false;}Ok(())
    }
    pub fn stop(&mut self)->Result<(),EngineError>{
        self.poisoned=true;for group in &self.groups{group.deactivate();}
        let mut failed=false;for group in &mut self.groups{
            if let Some(worker)=group.thread.take(){failed|=!matches!(worker.join(),Ok(Ok(())));}
            if let Some(worker)=group.control_thread.take(){let joined=worker.join().is_ok();failed|=!joined;if let Ok(mut state)=group.state.lock(){state.cleanup.control_joined=joined;}}
        }
        // Release every selected clock/socket before the stop ACK, even when a
        // prior runtime fault or remote TEARDOWN acknowledgement failed.
        drop(self._ptp.take());for group in &self.groups{if let Ok(mut state)=group.state.lock(){state.cleanup.clock_stopped=true;}}
        if failed{Err(EngineError::Transport)}else{Ok(())}
    }
}

#[cfg(test)]mod auth_policy_tests{
 use super::*;
 #[test]fn encrypted_session_requires_capability_and_no_access_restrictions(){
  for bit in [43,48]{let mode=Authentication::Session{features:1u64<<bit,status_flags:0,password_required:false,access_control:0,access_type:0};assert!(mode.valid());}
  for flags in [8,128,512]{assert!(!Authentication::Session{features:1<<48,status_flags:flags,password_required:false,access_control:0,access_type:0}.valid());}
  for(features,pw,acl,act)in[(0,false,0,0),(1<<48,true,0,0),(1<<48,false,1,0),(1<<48,false,0,2)]{assert!(!Authentication::Session{features,status_flags:0,password_required:pw,access_control:acl,access_type:act}.valid());}
 }
 #[test]fn rejected_persistent_identity_cannot_be_reclassified_as_session(){assert!(!Authentication::Persistent(PeerCredentials{peer_id:vec![1],ltpk:[0;32]}).valid());assert!(matches!(auth_error(openair_rtsp::SessionError::AuthorizationRequired),EngineError::AccessDenied));}
}

fn anchor_time(origin:u64,offset:i64)->Result<(u64,u64),EngineError>{let play=origin.checked_add_signed(offset).ok_or(EngineError::Clock)?;Ok(ptp_ns_to_secs_frac(play))}
#[cfg(test)]mod roomflow_anchor_tests{use super::*;#[test]fn roomflow_common_physical_instant_uses_measured_offset_sign_without_overflow_or_fraction_loss(){let origin=10_750_000_000u64;for offset in [-500_000_000i64,0,500_000_000]{let(secs,frac)=anchor_time(origin,offset).unwrap();let expected=origin.checked_add_signed(offset).unwrap();assert_eq!(secs,expected/1_000_000_000);assert_eq!(frac,(((expected%1_000_000_000)as u128)<<64).checked_div(1_000_000_000).unwrap()as u64);let body=openair_rtsp::stream::roomflow_anchor_body(u64::MAX,0,secs,frac,1).unwrap();let mut wire=vec![];plist::to_writer_binary(&mut wire,&body).unwrap();let decoded:plist::Value=plist::from_bytes(&wire).unwrap();assert_eq!(decoded.as_dictionary().unwrap()["networkTimeFrac"].as_signed_integer().unwrap()as u64,frac);}assert!(anchor_time(0,-1).is_err());assert!(anchor_time(u64::MAX,1).is_err());}}


#[cfg(test)]mod roomflow_cleanup_control_tests{
 use super::*;
 fn state()->Arc<Mutex<LogicalState>>{Arc::new(Mutex::new(LogicalState{cleanup:Default::default(),id:1,active:true,volume:25,generation:0,applied_ms:0,settled:true,input_frames:0,nonzero_samples:0,peak:0,encoded_units:0,sent_units:0,sent_bytes:0,fault:0}))}
 struct Fake{index:u8,calls:Arc<Mutex<Vec<(u8,u8)>>>,closed:Arc<Mutex<Vec<u8>>>,entered:mpsc::Sender<()>,release:Arc<Mutex<mpsc::Receiver<bool>>>,first:Arc<AtomicBool>}
 impl GroupControl for Fake{
  fn volume(&mut self,value:u8)->Result<(),EngineError>{self.calls.lock().unwrap().push((self.index,value));if self.first.swap(false,Ordering::AcqRel){self.entered.send(()).unwrap();if !self.release.lock().unwrap().recv_timeout(Duration::from_secs(2)).unwrap(){return Err(EngineError::Transport);}}Ok(())}
  fn feedback(&mut self)->Result<(),EngineError>{Ok(())}
  fn close(&mut self)->bool{self.closed.lock().unwrap().push(self.index);self.index==2}
 }
 fn wait(mut condition:impl FnMut()->bool){let end=Instant::now()+Duration::from_secs(2);while !condition(){assert!(Instant::now()<end);std::thread::yield_now();}}
 #[test]fn roomflow_cleanup_control_stalled_volume_does_not_block_pcm_and_confirms_only_captured_both_member_acks(){
  let calls=Arc::new(Mutex::new(Vec::new()));let closed=Arc::new(Mutex::new(Vec::new()));let(tx,rx)=mpsc::channel();let(release_tx,release_rx)=mpsc::channel();let release=Arc::new(Mutex::new(release_rx));let first=Arc::new(AtomicBool::new(true));
  let members=(1..=2).map(|index|Fake{index,calls:calls.clone(),closed:closed.clone(),entered:tx.clone(),release:release.clone(),first:first.clone()}).collect();
  let controls=Arc::new(Mutex::new(Controls{volume:70,generation:0,delay_ms:0,cancel:false}));let state=state();let stop=Arc::new(AtomicBool::new(false));let failed=Arc::new(AtomicBool::new(false));let(c,s,t,f)=(controls.clone(),state.clone(),stop.clone(),failed.clone());
  let worker=std::thread::spawn(move||run_control(members,c,s,t,f));rx.recv_timeout(Duration::from_secs(2)).unwrap();assert_eq!(state.lock().unwrap().volume,25);
  // Hold the stereo reader for 44 blocks (about one second of audio)
  // while the control worker is waiting for the first member's volume reply.
  let (queue, audio, _) = LogicalQueue::<u8>::new(ROOM_QUEUE_BLOCKS);
  for sequence in 0..44 { queue.submit(Arc::new(sequence)).unwrap(); }
  for expected in 0..44 { assert_eq!(*audio.try_recv().unwrap(), expected); }
  assert!(queue.active());
  controls.lock().unwrap().volume=30;controls.lock().unwrap().volume=50;release_tx.send(true).unwrap();wait(||state.lock().unwrap().volume==50);stop.store(true,Ordering::Release);worker.join().unwrap();
  assert_eq!(*calls.lock().unwrap(),vec![(1,70),(2,70),(1,50),(2,50)]);assert_eq!(*closed.lock().unwrap(),vec![1,2]);assert!(!failed.load(Ordering::Acquire));let state=state.lock().unwrap();assert_eq!(state.cleanup.attempted,2);assert_eq!(state.cleanup.acknowledged,1);assert!(!state.cleanup.control_joined);
 }
 #[test]fn roomflow_cleanup_control_stop_during_old_io_error_closes_all_without_spurious_runtime_fault(){
  let calls=Arc::new(Mutex::new(Vec::new()));let closed=Arc::new(Mutex::new(Vec::new()));let(tx,rx)=mpsc::channel();let(release_tx,release_rx)=mpsc::channel();let release=Arc::new(Mutex::new(release_rx));let first=Arc::new(AtomicBool::new(true));let members=(1..=2).map(|index|Fake{index,calls:calls.clone(),closed:closed.clone(),entered:tx.clone(),release:release.clone(),first:first.clone()}).collect();
  let controls=Arc::new(Mutex::new(Controls{volume:70,generation:0,delay_ms:0,cancel:false}));let state=state();let stop=Arc::new(AtomicBool::new(false));let failed=Arc::new(AtomicBool::new(false));let(c,s,t,f)=(controls,state.clone(),stop.clone(),failed.clone());let worker=std::thread::spawn(move||run_control(members,c,s,t,f));rx.recv_timeout(Duration::from_secs(2)).unwrap();stop.store(true,Ordering::Release);release_tx.send(false).unwrap();worker.join().unwrap();assert_eq!(*closed.lock().unwrap(),vec![1,2]);assert!(!failed.load(Ordering::Acquire));assert_eq!(state.lock().unwrap().fault,0);
 }
 #[test]fn roomflow_cleanup_control_feedback_stall_keeps_audio_queue_drainable_and_stop_joins_all(){
  struct Feedback(Fake);impl GroupControl for Feedback{fn volume(&mut self,value:u8)->Result<(),EngineError>{self.0.volume(value)}fn feedback(&mut self)->Result<(),EngineError>{self.0.volume(25)}fn close(&mut self)->bool{self.0.close()}}
  let calls=Arc::new(Mutex::new(Vec::new()));let closed=Arc::new(Mutex::new(Vec::new()));let(tx,rx)=mpsc::channel();let(release_tx,release_rx)=mpsc::channel();let release=Arc::new(Mutex::new(release_rx));let first=Arc::new(AtomicBool::new(true));let members=(1..=2).map(|index|Feedback(Fake{index,calls:calls.clone(),closed:closed.clone(),entered:tx.clone(),release:release.clone(),first:first.clone()})).collect();
  let controls=Arc::new(Mutex::new(Controls{volume:25,generation:0,delay_ms:0,cancel:false}));let state=state();let stop=Arc::new(AtomicBool::new(false));let failed=Arc::new(AtomicBool::new(false));let(c,s,t,f)=(controls,state.clone(),stop.clone(),failed.clone());let worker=std::thread::spawn(move||run_control(members,c,s,t,f));rx.recv_timeout(Duration::from_secs(2)).unwrap();
  let(queue,audio,_)=LogicalQueue::<u8>::new(8);for n in 0..64{queue.submit(Arc::new(n)).unwrap();assert_eq!(*audio.recv_timeout(Duration::from_secs(1)).unwrap(),n);}assert!(queue.active());stop.store(true,Ordering::Release);release_tx.send(false).unwrap();worker.join().unwrap();assert_eq!(*closed.lock().unwrap(),vec![1,2]);assert!(!failed.load(Ordering::Acquire));assert_eq!(state.lock().unwrap().fault,0);
 }
 #[test]fn roomflow_cleanup_control_partial_setup_guard_closes_on_failure_and_transfers_once(){
  struct Session(Arc<Mutex<(u8,u8)>>);impl TerminalSession for Session{fn teardown_terminal(&mut self)->bool{self.0.lock().unwrap().0+=1;false}fn close_terminal(&self){self.0.lock().unwrap().1+=1;}}
  let counts=Arc::new(Mutex::new((0,0)));{let mut guard=PreparedSession::new(Session(counts.clone()));guard.arm();}assert_eq!(*counts.lock().unwrap(),(1,1));
  {let mut guard=PreparedSession::new(Session(counts.clone()));guard.arm();let mut session=guard.transfer();assert_eq!(*counts.lock().unwrap(),(1,1));session.teardown_terminal();session.close_terminal();}assert_eq!(*counts.lock().unwrap(),(2,2));
 }
}

#[cfg(test)]
mod audio_write_tests {
    use super::*;
    use std::io::{self, ErrorKind};

    #[derive(Default)]
    struct PausingSocket { received: Vec<u8>, attempts: usize }
    impl Write for PausingSocket {
        fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
            self.attempts += 1;
            if self.attempts == 2 { return Err(ErrorKind::WouldBlock.into()); }
            let count = bytes.len().min(2);
            self.received.extend_from_slice(&bytes[..count]);
            Ok(count)
        }
        fn flush(&mut self) -> io::Result<()> { Ok(()) }
    }

    #[test]
    fn twenty_minutes_of_blocks_remain_ordered_across_partial_writes_and_backpressure() {
        let mut socket = PausingSocket::default();
        for seq in 0..52_000u32 {
            write_audio_block(&mut socket, &seq.to_le_bytes(), || Ok(())).unwrap();
        }
        assert_eq!(socket.received.len(), 52_000 * 4);
        for (seq, block) in socket.received.chunks_exact(4).enumerate() {
            assert_eq!(block, (seq as u32).to_le_bytes());
        }
    }

    #[test]
    fn expired_block_stops_before_writing_the_remaining_bytes() {
        let mut socket = PausingSocket::default();
        let mut checks = 0;
        let result = write_audio_block(&mut socket, &[1,2,3,4], || {
            checks += 1;
            if checks > 2 { Err(EngineError::Clock) } else { Ok(()) }
        });
        assert!(matches!(result, Err(EngineError::Clock)));
        assert_eq!(socket.received, [1,2]);
    }
}
