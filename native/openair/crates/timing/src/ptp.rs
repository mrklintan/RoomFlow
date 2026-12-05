//! Minimal IEEE 1588 PTP *master* — just enough for AirPlay 2 receivers.
//!
//! Shairport Sync's companion daemon `nqptp` is listen-only: it qualifies a
//! clock from Announce messages and derives offsets from two-step
//! Sync + Follow_Up pairs. No BMCA, no Delay_Req handling needed (that comes
//! with HomePod in Step 6's full implementation).
//!
//! Ports 319 (event: Sync) and 320 (general: Announce, Follow_Up), unicast to
//! the receiver. On Windows these ports need no elevation; on Linux this will
//! move behind the ptp-helper binary.
use std::net::{IpAddr, SocketAddr, UdpSocket};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use tracing::{debug, info, warn};

mod sender_readiness;
mod packet_observation;
pub use packet_observation::PacketObservation;
pub use sender_readiness::ProbeObservation;
/// Where our PTP clock identity is persisted so it survives restarts.
fn clock_id_path() -> Option<std::path::PathBuf> {
    openair_core::config::config_file("ptp_clock_id")
}

/// Generate a fresh locally-administered EUI-64 clock identity.
///
/// Sets the locally-administered bit and clears the multicast bit, so a
/// generated identity can never collide with a real MAC-derived one.
fn generate_clock_id() -> u64 {
    let seed = ptp_now_ns() ^ (std::process::id() as u64).rotate_left(32);
    let mut bytes = seed.to_be_bytes();
    bytes[0] = (bytes[0] | 0b0000_0010) & 0b1111_1110; // local, unicast
    u64::from_be_bytes(bytes)
}

/// Read the clock identity from `path`, generating and persisting one if the
/// file is missing or unreadable. Split from [`stable_clock_id`] so tests can
/// point it at a temporary file instead of the real config directory.
fn clock_id_from_file(path: &std::path::Path) -> u64 {
    if let Ok(text) = std::fs::read_to_string(path) {
        if let Ok(id) = u64::from_str_radix(text.trim(), 16) {
            if id != 0 {
                return id;
            }
        }
    }

    let id = generate_clock_id();
    let write = path
        .parent()
        .map(std::fs::create_dir_all)
        .unwrap_or(Ok(()))
        .and_then(|()| std::fs::write(path, format!("{id:016x}")));
    match write {
        Ok(()) => info!(
            clock_id = format!("{id:016x}"),
            "generated PTP clock identity"
        ),
        Err(e) => warn!("could not persist PTP clock identity (will differ next run): {e}"),
    }
    id
}

/// Our PTP clock identity, **stable across runs**.
///
/// IEEE 1588 clockIdentity is an EUI-64 derived from the interface MAC and is
/// expected to be constant for the life of a clock — receivers (and Shairport's
/// `nqptp`) key their timing state on it. Generating a fresh one per process
/// makes us look like a brand-new grandmaster on every launch, so the identity
/// is generated once and persisted. Falls back to a per-process value if no
/// config directory is available.
fn stable_clock_id() -> u64 {
    match clock_id_path() {
        Some(p) => clock_id_from_file(&p),
        None => generate_clock_id(),
    }
}

/// Our PTP clock time: nanoseconds since the Unix epoch.
/// (The epoch is arbitrary as long as anchor times use the same timeline.)
pub fn ptp_now_ns() -> u64 {
    let now = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default();
    now.as_secs() * 1_000_000_000 + u64::from(now.subsec_nanos())
}

/// Split PTP nanoseconds into (seconds, 2^-64 second fraction) for
/// SETRATEANCHORTIME's networkTimeSecs/networkTimeFrac.
pub fn ptp_ns_to_secs_frac(ns: u64) -> (u64, u64) {
    let secs = ns / 1_000_000_000;
    let rem_ns = ns % 1_000_000_000;
    // frac = rem_ns / 1e9 * 2^64, computed as ((rem << 32) / 1e9) << 32
    let frac = ((rem_ns << 32) / 1_000_000_000) << 32;
    (secs, frac)
}

/// Read a 10-byte PTP timestamp (u16 sec_hi, u32 sec_lo, u32 ns) as total ns.
fn read_ptp_timestamp(buf:&[u8])->Option<u64>{
    if buf.len()!=10{return None;}let seconds=u64::from_be_bytes([0,0,buf[0],buf[1],buf[2],buf[3],buf[4],buf[5]]);let nanos=u32::from_be_bytes(buf[6..10].try_into().ok()?);if nanos>=1_000_000_000{return None;}seconds.checked_mul(1_000_000_000)?.checked_add(u64::from(nanos))
}

/// Write a 10-byte PTP timestamp (u16 sec_hi, u32 sec_lo, u32 ns) into `buf`.
fn write_ptp_timestamp(buf: &mut [u8], ns_total: u64) {
    let secs = ns_total / 1_000_000_000;
    let ns = (ns_total % 1_000_000_000) as u32;
    buf[0..2].copy_from_slice(&((secs >> 32) as u16).to_be_bytes());
    buf[2..6].copy_from_slice(&((secs & 0xFFFF_FFFF) as u32).to_be_bytes());
    buf[6..10].copy_from_slice(&ns.to_be_bytes());
}

const MSG_SYNC: u8 = 0x0;
const MSG_DELAY_REQ: u8 = 0x1;
const MSG_FOLLOW_UP: u8 = 0x8;
const MSG_DELAY_RESP: u8 = 0x9;
const MSG_ANNOUNCE: u8 = 0xB;

fn header(
    msg_type: u8,
    length: u16,
    flags: u16,
    clock_id: &[u8; 8],
    seq: u16,
    control: u8,
) -> [u8; 34] {
    let mut h = [0u8; 34];
    h[0] = 0x10 | (msg_type & 15); // AirPlay gPTP profile
    h[1] = 0x02; // PTPv2
    h[2..4].copy_from_slice(&length.to_be_bytes());
    // domain 0, reserved
    h[6..8].copy_from_slice(&(flags | 0x0408).to_be_bytes());
    // correctionField + reserved stay zero
    h[20..28].copy_from_slice(clock_id);
    h[28..30].copy_from_slice(&1u16.to_be_bytes()); // sourcePortID
    h[30..32].copy_from_slice(&seq.to_be_bytes());
    h[32] = control;
    h[33] = 0; // logMessagePeriod
    h
}

fn build_announce(clock_id: &[u8; 8], seq: u16) -> [u8; 76] {
    let mut m = [0u8; 76];
    m[..34].copy_from_slice(&header(MSG_ANNOUNCE, 76, 0x0000, clock_id, seq, 5));
    // originTimestamp zeros (34..44)
    m[44..46].copy_from_slice(&0u16.to_be_bytes()); // currentUtcOffset
    m[47] = 128; // sender policy priority; quality remains software/unknown
    m[48..52].copy_from_slice(&0xF8FE_FFFFu32.to_be_bytes()); // clockQuality
    m[52] = 248; // grandmasterPriority2
    m[53..61].copy_from_slice(clock_id); // grandmasterIdentity
                                         // stepsRemoved 0
    m[63] = 0xA0; // timeSource: internal oscillator, no GPS/accuracy claim
    m[64..68].copy_from_slice(&[0,8,0,8]);m[68..76].copy_from_slice(clock_id); // PATH_TRACE
    m
}

fn build_sync(clock_id: &[u8; 8], seq: u16) -> [u8; 44] {
    let mut m = [0u8; 44];
    // two-step flag set — real timestamp follows in Follow_Up
    m[..34].copy_from_slice(&header(MSG_SYNC, 44, 0x0200, clock_id, seq, 0));
    m
}

fn build_follow_up(clock_id: &[u8; 8], seq: u16, sync_time_ns: u64) -> [u8; 96] {
    let mut m = [0u8; 96];
    m[..34].copy_from_slice(&header(MSG_FOLLOW_UP, 96, 0x0000, clock_id, seq, 2));
    write_ptp_timestamp(&mut m[34..44], sync_time_ns);
    m[44..54].copy_from_slice(&[0,3,0,28,0,0x80,0xC2,0,0,1]);
    m[76..86].copy_from_slice(&[0,3,0,16,0,0x0D,0x93,0,0,4]);m[86..94].copy_from_slice(clock_id);
    m
}

/// Build a Delay_Resp for a received Delay_Req.
///
/// Apple's PTP slave (tvOS/HomePod) does full IEEE 1588 E2E delay
/// measurement: it sends Delay_Req to the master and will not consider its
/// clock calibrated until it gets Delay_Resp back. (nqptp never sends
/// Delay_Req, which is why Shairport receivers work without this.)
///
/// Layout: 34-byte header (type 0x9, length 54, control 0x03) ||
/// receiveTimestamp (10) || requestingPortIdentity (10, copied from the
/// request's sourcePortIdentity).
#[cfg(test)]
fn build_delay_resp(clock_id: &[u8; 8], req: &[u8], t4_ns: u64) -> Option<[u8; 54]> {
    if req.len() < 44 {
        return None;
    }
    let seq = u16::from_be_bytes([req[30], req[31]]);
    let mut m = [0u8; 54];
    m[..34].copy_from_slice(&header(MSG_DELAY_RESP, 54, 0x0000, clock_id, seq, 3));
    m[4] = req[4]; // mirror domainNumber
    m[8..16].copy_from_slice(&req[8..16]); // mirror correctionField
    m[33] = req[33]; // logMessageInterval
    write_ptp_timestamp(&mut m[34..44], t4_ns);
    m[44..54].copy_from_slice(&req[20..30]); // requestingPortIdentity
    Some(m)
}

/// A foreign PTP master we are tracking (e.g. an Apple TV's own clock).
///
/// Apple receivers run their own grandmaster and (at least tvOS) never
/// slave to a third-party sender's clock. The AirPlay 2 timing-group model
/// makes this legal: anchors must simply be expressed on the *elected*
/// grandmaster's timeline — which can be the receiver itself. So when a
/// foreign master is active we yield (BMCA-style) and translate our anchor
/// times onto its timeline instead.
#[derive(Debug, Clone, Copy)]
struct ForeignMaster {
    /// Grandmaster identity from its Announce messages.
    gm_id: u64,
    /// Which peer this master lives on — timelines are chosen per receiver:
    /// a receiver that runs (and follows) its own clock gets anchors on that
    /// clock; everyone else gets anchors on ours. Clock distribution BETWEEN
    /// receivers is deliberately not relied on (hardware-verified failure:
    /// an Apple TV's clock never reached the Shairport receiver, so a
    /// group-wide foreign anchor left it silent).
    src_ip: IpAddr,
    /// master_time ≈ local_time + offset_ns (from two-step Sync/Follow_Up;
    /// ignores path delay — sub-ms on a LAN, fine for anchor granularity).
    offset_ns: i64,
    last_seen: std::time::Instant,
    samples: u32,
    announced_at: std::time::Instant,
    binding_started: std::time::Instant,
    last_sequence: Option<u16>,
    sync_seen: u32, follow_up_seen: u32, one_step_seen: u32,
    offset_samples: [Option<std::time::Instant>;3],
    /// BMCA dataset fields from its Announce (lower tuple wins election).
    priority1: u8,
    clock_class: u8,
    clock_accuracy: u8,
    variance: u16,
    priority2: u8,
}

impl ForeignMaster {
    fn offset_fresh(&self,now:std::time::Instant)->bool{
        self.offset_samples.iter().all(|sample|sample.is_some_and(|time|now.saturating_duration_since(time)<FOREIGN_TIMEOUT))
    }
    fn observe_offset(&mut self,sample:i64,now:std::time::Instant){
        if self.offset_samples[2].is_none_or(|time|now.saturating_duration_since(time)>=FOREIGN_TIMEOUT){self.samples=0;self.offset_samples=[None;3];}
        self.offset_ns=if self.samples==0{sample}else{(i128::from(self.offset_ns)+(i128::from(sample)-i128::from(self.offset_ns))/8) as i64};
        self.samples=self.samples.saturating_add(1);
        self.offset_samples=[self.offset_samples[1],self.offset_samples[2],Some(now)];
        self.last_seen=now;
    }
    /// IEEE 1588 dataset-comparison key (simplified: no steps-removed) —
    /// lexicographically lower wins the grandmaster election. With several
    /// foreign masters in a group (two Apple TVs), receivers follow the
    /// BMCA winner, so our anchors must too.
    fn bmca_key(&self) -> (u8, u8, u8, u16, u8, u64) {
        (
            self.priority1,
            self.clock_class,
            self.clock_accuracy,
            self.variance,
            self.priority2,
            self.gm_id,
        )
    }
}

#[derive(Clone,Copy,Debug,PartialEq,Eq,Hash)]
struct ClockSource { peer:IpAddr, port_identity:[u8;10], domain:u8, transport:u8 }
impl ClockSource {
    fn packet(peer:IpAddr,packet:&[u8])->Option<Self>{
        if packet.len()<34 || packet.len()>2048 || packet[1]&15!=2 || usize::from(u16::from_be_bytes([packet[2],packet[3]]))!=packet.len(){return None;}
        let port_identity:[u8;10]=packet[20..30].try_into().ok()?;
        if port_identity[..8].iter().all(|byte|*byte==0) || port_identity[8..]==[0,0]{return None;}
        Some(Self{peer,port_identity,domain:packet[4],transport:packet[0]>>4})
    }
    #[cfg(test)]fn synthetic(peer:IpAddr,id:u64)->Self{let mut port_identity=[0;10];port_identity[..8].copy_from_slice(&id.to_be_bytes());port_identity[9]=1;Self{peer,port_identity,domain:0,transport:1}}
}
#[derive(Clone,Copy)]
struct PendingSync { received_ns:u64, observed_at:std::time::Instant, binding_started:std::time::Instant, gm_id:u64, correction:i64 }
#[derive(Default)]
struct ForeignRecords {
    records:std::collections::HashMap<ClockSource,ForeignMaster>,
    syncs:std::collections::HashMap<(ClockSource,u16),PendingSync>,
    allowed:std::collections::HashSet<IpAddr>,
    sender:sender_readiness::SenderRecords,
    packets:packet_observation::PacketRecords,
}
impl std::ops::Deref for ForeignRecords{type Target=std::collections::HashMap<ClockSource,ForeignMaster>;fn deref(&self)->&Self::Target{&self.records}}
impl std::ops::DerefMut for ForeignRecords{fn deref_mut(&mut self)->&mut Self::Target{&mut self.records}}
impl ForeignRecords {
    fn new(peers:&[IpAddr])->Self{Self{allowed:peers.iter().copied().collect(),sender:sender_readiness::SenderRecords::new(peers),packets:packet_observation::PacketRecords::new(peers),..Self::default()}}
    fn begin_tx_cycle(&mut self,peer:IpAddr,clock:u64,now:std::time::Instant)->(bool,Option<sender_readiness::TxTicket>){
        if foreign_timeline(self,peer,now).is_some(){self.sender.suspend(peer);return(false,None);}
        (true,self.sender.start_transmission(peer,clock))
    }
    fn record_tx_cycle(&mut self,ticket:Option<sender_readiness::TxTicket>,announce_sent:bool,cycle_ok:bool,now:std::time::Instant){
        let Some(ticket)=ticket else{return;};
        // Both the current role and the pre-send generation must match. This
        // rejects late completion even after foreign evidence expires (ABA).
        if foreign_timeline(self,ticket.peer,now).is_some(){self.sender.suspend(ticket.peer);}else{self.sender.transmitted(ticket,announce_sent,cycle_ok,now);}
    }
    fn ingest(&mut self,peer:IpAddr,packet:&[u8],received_ns:u64,now:std::time::Instant){
        if !self.allowed.contains(&peer){return;}
        let Some(source)=ClockSource::packet(peer,packet)else{return;};
        let sequence=u16::from_be_bytes([packet[30],packet[31]]);
        self.syncs.retain(|_,sync|now.saturating_duration_since(sync.observed_at)<Duration::from_secs(1));
        self.records.retain(|_,clock|now.saturating_duration_since(clock.announced_at)<FOREIGN_TIMEOUT);
        match packet[0]&15 {
            MSG_ANNOUNCE if packet.len()>=64=>{
                let gm_id=u64::from_be_bytes(packet[53..61].try_into().unwrap());if gm_id==0{return;}
                // An explicitly changed source/domain/GM ends this peer's old
                // binding, including Syncs already waiting for Follow_Up.
                let new_binding=!self.records.contains_key(&source);
                let changed=self.records.iter().any(|(key,clock)|key.peer==peer&&(*key!=source||clock.gm_id!=gm_id));
                if new_binding||changed{self.sender.invalidate(peer,now);}
                if changed{self.records.retain(|key,_|key.peer!=peer);self.syncs.retain(|(key,_),_|key.peer!=peer);}
                if !self.records.contains_key(&source)&&self.records.len()>=64{return;}
                let clock=self.records.entry(source).or_insert(ForeignMaster{gm_id,src_ip:peer,offset_ns:0,last_seen:now,samples:0,announced_at:now,binding_started:now,last_sequence:None,sync_seen:0,follow_up_seen:0,one_step_seen:0,offset_samples:[None;3],priority1:255,clock_class:255,clock_accuracy:255,variance:u16::MAX,priority2:255});
                clock.announced_at=now;clock.last_seen=now;clock.priority1=packet[47];clock.clock_class=packet[48];clock.clock_accuracy=packet[49];clock.variance=u16::from_be_bytes([packet[50],packet[51]]);clock.priority2=packet[52];
            },
            MSG_SYNC if packet.len()>=44=>{
                let Some(clock)=self.records.get_mut(&source)else{return;};clock.sync_seen=clock.sync_seen.saturating_add(1);
                if packet[6]&2==0{clock.one_step_seen=clock.one_step_seen.saturating_add(1);return;}
                if clock.last_sequence.is_some_and(|last|sequence.wrapping_sub(last)==0||sequence.wrapping_sub(last)>32767){return;}
                if self.syncs.len()>=128&&!self.syncs.contains_key(&(source,sequence)){return;}
                self.syncs.entry((source,sequence)).or_insert(PendingSync{received_ns,observed_at:now,binding_started:clock.binding_started,gm_id:clock.gm_id,correction:i64::from_be_bytes(packet[8..16].try_into().unwrap())});
            },
            MSG_FOLLOW_UP if packet.len()>=44=>{
                let Some(clock)=self.records.get_mut(&source)else{return;};clock.follow_up_seen=clock.follow_up_seen.saturating_add(1);
                let Some(sync)=self.syncs.remove(&(source,sequence))else{return;};
                if sync.binding_started!=clock.binding_started||sync.gm_id!=clock.gm_id||clock.last_sequence.is_some_and(|last|sequence.wrapping_sub(last)==0||sequence.wrapping_sub(last)>32767){return;}
                let Some(origin)=read_ptp_timestamp(&packet[34..44])else{return;};
                let correction=(i128::from(sync.correction)+i128::from(i64::from_be_bytes(packet[8..16].try_into().unwrap())))/65536;
                let Ok(sample)=i64::try_from(i128::from(origin)+correction-i128::from(sync.received_ns))else{return;};
                clock.observe_offset(sample,now);clock.last_sequence=Some(sequence);
            },_=>{}
        }
        if foreign_timeline(self,peer,now).is_some(){self.sender.suspend(peer);}
    }
}
/// Per-peer, source-port/domain-bound foreign clocks. Shared GM IDs do not
/// combine samples from different observed peers.
#[derive(Default)]
struct SharedForeign(std::sync::Mutex<ForeignRecords>);

const FOREIGN_TIMEOUT: Duration = Duration::from_secs(5);

/// The timeline anchors should be expressed on right now.
#[derive(Debug, Clone, Copy)]
pub struct Timeline {
    /// Grandmaster clock ID for networkTimeTimelineID.
    pub gm_id: u64,
    /// Add to `ptp_now_ns()` to get time on that timeline.
    pub offset_ns: i64,
}

/// Handle to the running PTP master.
pub type ClockObservationDetails = (bool,u8,u8,bool,bool,u8,u32,u32,u32,bool);

pub struct PtpMaster {
    pub clock_id: u64,
    foreign: Arc<SharedForeign>,
    stop: Arc<AtomicBool>,
    /// The sender thread, and the two receive threads.
    ///
    /// All three are joined on drop, and the receive threads are the reason
    /// this is a list rather than one handle. They hold `try_clone`d handles
    /// to ports 319 and 320, so those ports stay bound until *they* exit, not
    /// until the sender does. Leaving them detached meant `drop` returned
    /// while the sockets were still open, and a stream stopped and restarted
    /// inside their 250 ms read timeout failed to bind.
    threads: Vec<std::thread::JoinHandle<()>>,
}

impl PtpMaster {
    /// Start announcing + syncing to a single `peer` (receiver IP).
    pub fn start(peer: IpAddr) -> std::io::Result<Self> {
        Self::start_multi(&[peer])
    }

    /// Start the PTP node for a timing group of `peers` (all receiver IPs).
    ///
    /// Binds UDP 319/320 (fails without privileges on Linux/macOS — fine on
    /// Windows), so there can be only ONE node per process — a multi-room
    /// session must create it once with the full peer list. Announce 1 Hz,
    /// Sync/Follow_Up 4 Hz to every peer while we are master; yields to the
    /// BMCA-best foreign master when any receiver runs its own clock.
    pub fn start_multi(peers: &[IpAddr]) -> std::io::Result<Self> {
        // Bind to the interface that reaches the receivers, not 0.0.0.0.
        // Our PTP has to arrive from the same address SETPEERS advertised —
        // the receiver's clock daemon filters on it — so letting the OS pick a
        // source per packet can silently leave the receiver with no master
        // clock even when RTSP is healthy.
        //
        // Group members are assumed to share a subnet (they must see each
        // other's clocks anyway), so the first peer decides the interface.
        let bind_ip = peers
            .first()
            .and_then(|p| openair_core::net::source_addr_for(*p))
            .unwrap_or(IpAddr::from([0, 0, 0, 0]));
        let event = UdpSocket::bind(SocketAddr::new(bind_ip, 319))?;
        let general = UdpSocket::bind(SocketAddr::new(bind_ip, 320))?;
        info!(%bind_ip, "PTP sockets bound");
        let event_dests: Vec<SocketAddr> = peers.iter().map(|p| SocketAddr::new(*p, 319)).collect();
        let general_dests: Vec<SocketAddr> =
            peers.iter().map(|p| SocketAddr::new(*p, 320)).collect();

        // Stable across runs — receivers key timing state on this identity.
        let clock_id = stable_clock_id();
        let clock_bytes = clock_id.to_be_bytes();

        let stop = Arc::new(AtomicBool::new(false));
        let stop2 = stop.clone();
        info!(
            clock_id = format!("{clock_id:016x}"),
            peers = ?peers,
            "PTP node starting"
        );

        let foreign = Arc::new(SharedForeign(std::sync::Mutex::new(ForeignRecords::new(peers))));
        let mut rx_threads: Vec<std::thread::JoinHandle<()>> = Vec::with_capacity(2);

        // Event socket (319): the foreign master's Sync messages land here
        // (timestamp them for offset computation), and any Delay_Req gets an
        // immediate Delay_Resp in case a receiver does slave to us.
        {
            let rx_event = event.try_clone()?;
            let tx_general = general.try_clone()?;
            let tx_event = event.try_clone()?;
            let stop_rx = stop.clone();
            let foreign_rx = foreign.clone();
            rx_event.set_read_timeout(Some(Duration::from_millis(250)))?;
            rx_threads.push(std::thread::spawn(move || {
                let mut buf = [0u8; 2048];
                while !stop_rx.load(Ordering::Relaxed) {
                    let Ok((n, src)) = rx_event.recv_from(&mut buf) else {
                        continue; // timeout — recheck stop flag
                    };
                    let t_rx = ptp_now_ns();
                    foreign_rx.0.lock().unwrap().packets.received(src.ip(),true,&buf[..n]);
                    if n < 34 || buf[1] & 0x0F != 0x02 {
                        continue;
                    }
                    match buf[0] & 0x0F {
                        MSG_SYNC => { foreign_rx.0.lock().unwrap().ingest(src.ip(),&buf[..n],t_rx,std::time::Instant::now()); }
                        MSG_DELAY_REQ | 2 => {
                            foreign_rx.0.lock().unwrap().packets.probe_request(src.ip());
                            if src.port()!=319{foreign_rx.0.lock().unwrap().packets.probe_result(src.ip(),false,false);continue;}
                            let now=std::time::Instant::now();
                            let reply=foreign_rx.0.lock().unwrap().sender.reply(src.ip(),&buf[..n],clock_id,t_rx,ptp_now_ns(),now);
                            if let Some(reply)=reply{
                                let event_ok=reply.event.as_ref().is_none_or(|bytes|tx_event.send_to(bytes,SocketAddr::new(src.ip(),319)).is_ok_and(|sent|sent==bytes.len()));
                                let general_ok=event_ok&&tx_general.send_to(&reply.general,SocketAddr::new(src.ip(),320)).is_ok_and(|sent|sent==reply.general.len());
                                let mut records=foreign_rx.0.lock().unwrap();
                                records.packets.probe_result(src.ip(),true,general_ok);
                                if general_ok{records.sender.answered(reply.ticket,std::time::Instant::now());}
                            }else{foreign_rx.0.lock().unwrap().packets.probe_result(src.ip(),false,false);}
                        }
                        other => debug!(msg_type = other, src = %src, "PTP event rx (ignored)"),
                    }
                }
            }));
        }
        // General socket (320): the foreign master's Announce (grandmaster
        // identity) and Follow_Up (Sync origin timestamps → clock offset).
        {
            let rx_general = general.try_clone()?;
            let stop_rx = stop.clone();
            let foreign_rx = foreign.clone();
            rx_general.set_read_timeout(Some(Duration::from_millis(250)))?;
            rx_threads.push(std::thread::spawn(move || {
                let mut buf = [0u8; 2048];
                while !stop_rx.load(Ordering::Relaxed) {
                    let Ok((n, src)) = rx_general.recv_from(&mut buf) else {
                        continue;
                    };
                    foreign_rx.0.lock().unwrap().packets.received(src.ip(),false,&buf[..n]);
                    if n < 34 || buf[1] & 0x0F != 0x02 {
                        continue;
                    }
                    match buf[0] & 0x0F {
                        MSG_ANNOUNCE | MSG_FOLLOW_UP => { foreign_rx.0.lock().unwrap().ingest(src.ip(),&buf[..n],ptp_now_ns(),std::time::Instant::now()); }
                        other => debug!(msg_type = other, src = %src, "PTP general rx"),
                    }
                }
            }));
        }

        let foreign_tx = foreign.clone();
        let thread = std::thread::spawn(move || {
            let mut announce_seq: u16 = 0;
            let mut sync_seq: u16 = 0;
            let mut quiet: Vec<bool> = vec![false; event_dests.len()];
            let mut last_announce = std::time::Instant::now() - Duration::from_secs(2);
            loop {
                if stop2.load(Ordering::Relaxed) {
                    break;
                }
                // Per-peer BMCA-style yield: stay quiet toward peers that
                // run their own actively-SYNCING grandmaster (Apple TV /
                // HomePod never slave to us — their anchors use their own
                // clock), but keep mastering toward everyone else
                // (Shairport needs our clock; its nqptp announces a clock
                // identity but never serves Sync for it, so announce-only
                // masters don't count). A global yield is wrong in mixed
                // groups: going quiet toward the Shairport peer because an
                // Apple TV elsewhere has a clock starves the Shairport
                // (hardware-verified).
                {
                    let mut g = foreign_tx.0.lock().unwrap();
                    for (i, dest) in event_dests.iter().enumerate() {
                        let has_own_master = g.values().any(|f| {
                            f.src_ip == dest.ip()
                                && f.announced_at.elapsed() < FOREIGN_TIMEOUT && f.last_seen.elapsed() < FOREIGN_TIMEOUT
                                && f.samples >= 3 && f.offset_fresh(std::time::Instant::now())
                        });
                        if has_own_master {g.sender.suspend(dest.ip());}
                        if has_own_master != quiet[i] {
                            quiet[i] = has_own_master;
                            info!(peer = %dest.ip(), yielding = has_own_master,
                                  "PTP role toward peer changed");
                        }
                    }
                }
                let announce_due = last_announce.elapsed() >= Duration::from_secs(1);
                let a = build_announce(&clock_bytes, announce_seq);
                let s = build_sync(&clock_bytes, sync_seq);
                let t = ptp_now_ns();
                let f = build_follow_up(&clock_bytes, sync_seq, t);
                let mut sent_any = false;
                for (i, (ev_dest, gen_dest)) in
                    event_dests.iter().zip(general_dests.iter()).enumerate()
                {
                    if quiet[i] {
                        continue;
                    }
                    let (allowed,ticket)=foreign_tx.0.lock().unwrap().begin_tx_cycle(ev_dest.ip(),clock_id,std::time::Instant::now());
                    if !allowed {continue;}
                    let announce_sent=announce_due && general.send_to(&a,gen_dest).is_ok_and(|sent|sent==a.len());
                    let sync_sent=event.send_to(&s,ev_dest).is_ok_and(|sent|sent==s.len());
                    let follow_sent=general.send_to(&f,gen_dest).is_ok_and(|sent|sent==f.len());
                    let cycle_ok=(!announce_due||announce_sent)&&sync_sent&&follow_sent;
                    let mut records=foreign_tx.0.lock().unwrap();
                    records.packets.transmitted(ev_dest.ip(),announce_sent,cycle_ok);
                    records.record_tx_cycle(ticket,announce_sent,cycle_ok,std::time::Instant::now());
                    sent_any = true;
                }
                if announce_due {
                    announce_seq = announce_seq.wrapping_add(1);
                    last_announce = std::time::Instant::now();
                }
                if sent_any {
                    debug!(seq = sync_seq, "PTP sync+follow_up sent");
                }
                sync_seq = sync_seq.wrapping_add(1);
                // Fast cadence for the first ~3s: the receiver's clock
                // daemon (nqptp) resets its records when a session starts
                // and its offset smoothing needs several follow_ups to
                // converge — more early samples = less audible resync/mute
                // churn at stream start.
                let interval = if sync_seq < 30 { 100 } else { 250 };
                std::thread::sleep(Duration::from_millis(interval));
            }
        });

        rx_threads.push(thread);
        Ok(PtpMaster {
            clock_id,
            foreign,
            stop,
            threads: rx_threads,
        })
    }

    /// Called only after this peer ACKs a timing SETUP naming this exact GM.
    pub fn confirm_advertised_clock(&self,peer:IpAddr,clock:u64)->bool{
        if clock!=self.clock_id{return false;}let mut records=self.foreign.0.lock().unwrap();let now=std::time::Instant::now();
        if !records.sender.advertise(peer,clock,now){return false;}
        for value in records.records.values_mut().filter(|value|value.src_ip==peer){value.samples=0;value.offset_samples=[None;3];value.last_sequence=None;value.binding_started=now;}
        records.syncs.retain(|(source,_),_|source.peer!=peer);true
    }
    pub fn packet_observation(&self,peer:IpAddr)->PacketObservation{self.foreign.0.lock().unwrap().packets.observation(peer)}
    pub fn probe_observation(&self,peer:IpAddr)->ProbeObservation{self.foreign.0.lock().unwrap().sender.observation(peer,std::time::Instant::now())}
    /// No own-clock fallback: both roles require independent measured evidence.
    /// Two qualified roles are ambiguous and cannot seat an anchor.
    pub fn ready_timeline_for(&self,peer:IpAddr)->Option<(Timeline,u8)>{self.ready_timeline_at(peer,std::time::Instant::now())}
    fn ready_timeline_at(&self,peer:IpAddr,now:std::time::Instant)->Option<(Timeline,u8)>{
        let records=self.foreign.0.lock().unwrap();let foreign=foreign_timeline(&records,peer,now);let sender=records.sender.observation(peer,now);
        match(foreign,sender.qualified){(Some(value),false)=>Some((value,1)),(None,true)=>Some((Timeline{gm_id:self.clock_id,offset_ns:0},2)),_=>None}
    }
    pub fn readiness_observation(&self,peer:IpAddr)->(ClockObservationDetails,ProbeObservation,u8){
        let records=self.foreign.0.lock().unwrap();let now=std::time::Instant::now();let foreign=foreign_observation(&records,peer,now);let probes=records.sender.observation(peer,now);let role=match(foreign.4,probes.qualified){(true,false)=>1,(false,true)=>2,(true,true)=>3,_=>0};(foreign,probes,role)
    }
    /// The timeline anchors for `peer` must be expressed on right now.
    ///
    /// If the peer runs its own actively-syncing grandmaster (Apple TV /
    /// HomePod — they never follow ours), anchors for it must use that
    /// clock; everyone else follows our clock (offset 0). Multi-room sync
    /// comes from all anchors describing the same physical instant, not
    /// from receivers sharing one clock. If a peer somehow serves several
    /// masters, the BMCA dataset winner is picked.
    pub fn timeline_for(&self, peer: IpAddr) -> Timeline {
        self.qualified_timeline_for(peer).unwrap_or(Timeline{gm_id:self.clock_id,offset_ns:0})
    }
    /// A foreign clock is usable only after the existing fresh three-sample
    /// qualification. Production Apple receivers must not silently use our GM.
    /// Bounded scalar observation only; no GM identity, peer address or offset
    /// leaves this module. A different peer's GM is never inferred as shared.
    pub fn clock_observation(&self,peer:IpAddr)->(bool,u8,u8,bool,bool,u8){let(a,b,c,d,e,f,_,_,_,_)=self.clock_observation_details(peer);(a,b,c,d,e,f)}
    pub fn clock_observation_details(&self,peer:IpAddr)->ClockObservationDetails{
        let records=self.foreign.0.lock().unwrap();foreign_observation(&records,peer,std::time::Instant::now())
    }
    pub fn qualified_timeline_for(&self,peer:IpAddr)->Option<Timeline>{let records=self.foreign.0.lock().unwrap();foreign_timeline(&records,peer,std::time::Instant::now())}

}

fn foreign_timeline(records:&ForeignRecords,peer:IpAddr,now:std::time::Instant)->Option<Timeline>{records.values().filter(|clock|clock.src_ip==peer&&now.saturating_duration_since(clock.announced_at)<FOREIGN_TIMEOUT&&now.saturating_duration_since(clock.last_seen)<FOREIGN_TIMEOUT&&clock.samples>=3&&clock.offset_fresh(now)).min_by_key(|clock|clock.bmca_key()).map(|clock|Timeline{gm_id:clock.gm_id,offset_ns:clock.offset_ns})}
fn foreign_observation(records:&ForeignRecords,peer:IpAddr,now:std::time::Instant)->ClockObservationDetails{
 let tracked=records.len().min(255)as u8;let best=records.values().filter(|clock|clock.src_ip==peer).min_by_key(|clock|clock.bmca_key());
 match best{None=>(false,0,0,false,false,tracked,0,0,0,false),Some(clock)=>{let fresh=clock.offset_samples.iter().filter(|sample|sample.is_some_and(|time|now.saturating_duration_since(time)<FOREIGN_TIMEOUT)).count()as u8;let seen=now.saturating_duration_since(clock.last_seen)<FOREIGN_TIMEOUT;let binding=now.saturating_duration_since(clock.announced_at)<FOREIGN_TIMEOUT;(true,clock.samples.min(3)as u8,fresh,seen,seen&&binding&&clock.samples>=3&&fresh==3,tracked,clock.sync_seen,clock.follow_up_seen,clock.one_step_seen,binding)}}
}

impl Drop for PtpMaster {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Relaxed);
        // Every thread, not just the sender: the receive threads hold the
        // only other references to ports 319 and 320, so returning before they
        // exit means returning while the ports are still bound. Costs up to
        // their 250 ms read timeout, which is the price of `drop` meaning what
        // it says.
        for t in self.threads.drain(..) {
            let _ = t.join();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn record_cycle(records:&mut ForeignRecords,peer:IpAddr,clock:u64,announce:bool,ok:bool,now:std::time::Instant){let(allowed,ticket)=records.begin_tx_cycle(peer,clock,now);if allowed{records.record_tx_cycle(ticket,announce,ok,now);}}
    /// Unique temp path per test — these tests persist state to disk, so they
    /// must not share a file (or they race when run in parallel).
    fn temp_clock_path(tag: &str) -> std::path::PathBuf {
        let unique = format!("{}-{}-{}", tag, std::process::id(), ptp_now_ns());
        std::env::temp_dir().join("openair-test").join(unique)
    }

    fn packet(kind:u8,source:u64,gm:u64,sequence:u16,domain:u8)->Vec<u8>{
        let mut bytes=vec![0;if kind==MSG_ANNOUNCE{64}else{44}];bytes[0]=kind;bytes[1]=2;let length=(bytes.len() as u16).to_be_bytes();bytes[2..4].copy_from_slice(&length);bytes[4]=domain;bytes[6]=2;bytes[20..28].copy_from_slice(&source.to_be_bytes());bytes[29]=1;bytes[30..32].copy_from_slice(&sequence.to_be_bytes());
        if kind==MSG_ANNOUNCE{bytes[53..61].copy_from_slice(&gm.to_be_bytes());}else{bytes[39]=1;}bytes
    }


    #[test]fn roomflow_actual_tx_epoch_foreign_yield_and_link_probes_preserve_the_measured_role(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();let other:IpAddr="192.0.2.2".parse().unwrap();let now=std::time::Instant::now();let start=now-Duration::from_secs(1);let mut records=ForeignRecords::new(&[peer,other]);records.sender.advertise(peer,1,start);records.sender.advertise(other,1,start);
        let request=|sequence,kind|{let mut bytes=packet(kind,7,0,sequence,0);bytes[0]|=0x10;if kind==2{bytes.resize(54,0);bytes[2..4].copy_from_slice(&54u16.to_be_bytes());}bytes};
        // SETUP alone and an incomplete/failed send never grant local proof.
        for sequence in 1..=3{let reply=records.sender.reply(peer,&request(sequence,MSG_DELAY_REQ),1,100,101,start).unwrap();records.sender.answered(reply.ticket,start);}assert!(!records.sender.observation(peer,now).qualified);
        record_cycle(&mut records,peer,1,false,true,start);assert!(!records.sender.observation(peer,now).qualified);record_cycle(&mut records,peer,1,true,false,start);assert!(!records.sender.observation(peer,now).qualified);record_cycle(&mut records,peer,1,true,true,start);
        for sequence in 4..=6{let reply=records.sender.reply(peer,&request(sequence,MSG_DELAY_REQ),1,100,101,start).unwrap();records.sender.answered(reply.ticket,start);}
        let master=PtpMaster{clock_id:1,foreign:Arc::new(SharedForeign(std::sync::Mutex::new(records))),stop:Arc::new(AtomicBool::new(false)),threads:vec![]};assert_eq!(master.ready_timeline_for(peer).unwrap().1,2);assert!(master.ready_timeline_for(other).is_none());
        {let mut records=master.foreign.0.lock().unwrap();let late=records.sender.reply(peer,&request(7,MSG_DELAY_REQ),1,100,101,start).unwrap();records.ingest(peer,&packet(MSG_ANNOUNCE,10,99,0,0),0,now);for sequence in 1..=3{records.ingest(peer,&packet(MSG_SYNC,10,0,sequence,0),999_999_900,now);records.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,sequence,0),0,now);}records.sender.answered(late.ticket,now);
        // A TX completion racing the foreign qualification must remain yielded.
        record_cycle(&mut records,peer,1,true,true,now);for sequence in 8..=10{let reply=records.sender.reply(peer,&request(sequence,2),1,100,101,now).unwrap();assert!(reply.event.is_some());records.sender.answered(reply.ticket,now);}assert_eq!(records.sender.observation(peer,now+Duration::from_millis(300)).answered,0);}
        let(timeline,role)=master.ready_timeline_for(peer).unwrap();assert_eq!(role,1);assert_eq!(timeline.gm_id,99);assert_eq!(timeline.offset_ns,100);assert_eq!(master.readiness_observation(peer).2,1);
        {let mut records=master.foreign.0.lock().unwrap();for clock in records.records.values_mut(){clock.announced_at=start-Duration::from_secs(6);clock.offset_samples=[Some(start-Duration::from_secs(6));3];}record_cycle(&mut records,peer,1,false,true,now);assert!(!records.sender.observation(peer,now).qualified);record_cycle(&mut records,peer,1,true,true,now);for sequence in 11..=13{let reply=records.sender.reply(peer,&request(sequence,MSG_DELAY_REQ),1,100,101,now).unwrap();records.sender.answered(reply.ticket,now);}assert_eq!(records.sender.observation(peer,now+Duration::from_millis(300)).answered,3);}
        let(timeline,role)=master.ready_timeline_at(peer,now+Duration::from_millis(300)).unwrap();assert_eq!(role,2);assert_eq!(timeline.gm_id,1);

    }

    #[test]fn roomflow_tx_start_ticket_rejects_yield_stale_aba_for_armed_and_active_epochs(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();let start=std::time::Instant::now();
        for initially_active in [false,true]{let mut r=ForeignRecords::new(&[peer]);r.sender.advertise(peer,1,start);r.ingest(peer,&packet(MSG_ANNOUNCE,10,99,0,0),0,start);for seq in 1..=2{r.ingest(peer,&packet(MSG_SYNC,10,0,seq,0),999_999_900,start);r.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,seq,0),0,start);}if initially_active{record_cycle(&mut r,peer,1,true,true,start);}let(allowed,old)=r.begin_tx_cycle(peer,1,start);assert!(allowed);assert!(old.is_some());
        // The physical cycle started, then foreign qualification/yield changed
        // the generation, including an armed-but-not-yet-active sender.
        r.ingest(peer,&packet(MSG_SYNC,10,0,3,0),999_999_900,start);r.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,3,0),0,start);assert!(foreign_timeline(&r,peer,start).is_some());let later=start+Duration::from_secs(6);assert!(foreign_timeline(&r,peer,later).is_none());
        r.record_tx_cycle(old,true,true,later);for seq in 1..=3{let mut request=packet(MSG_DELAY_REQ,7,0,seq,0);request[0]|=0x10;let reply=r.sender.reply(peer,&request,1,0,0,later).unwrap();r.sender.answered(reply.ticket,later);}assert_eq!(r.sender.observation(peer,later+Duration::from_millis(300)).answered,0);assert!(!r.sender.observation(peer,later+Duration::from_millis(300)).qualified);
        // A genuinely new cycle after yield is usable; a late failure from the
        // old cycle cannot revoke this new epoch either.
        record_cycle(&mut r,peer,1,true,true,later);r.record_tx_cycle(old,true,false,later);for seq in 4..=6{let mut request=packet(MSG_DELAY_REQ,7,0,seq,0);request[0]|=0x10;let reply=r.sender.reply(peer,&request,1,0,0,later).unwrap();r.sender.answered(reply.ticket,later);}assert!(r.sender.observation(peer,later+Duration::from_millis(300)).qualified);
        }
    }
    #[test]fn roomflow_expired_announce_with_fresh_offsets_emits_actual_binding_state(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();let now=std::time::Instant::now();let mut records=ForeignRecords::new(&[peer]);
        records.ingest(peer,&packet(MSG_ANNOUNCE,10,99,0,0),0,now-Duration::from_millis(5100));
        for sequence in 1..=3{let time=now-Duration::from_millis(5100-u64::from(sequence)*1000);records.ingest(peer,&packet(MSG_SYNC,10,0,sequence,0),999_999_900,time);records.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,sequence,0),0,time);}
        let master=PtpMaster{clock_id:1,foreign:Arc::new(SharedForeign(std::sync::Mutex::new(records))),stop:Arc::new(AtomicBool::new(false)),threads:vec![]};
        let observation=master.clock_observation_details(peer);assert_eq!(observation,(true,3,3,true,false,1,3,3,0,false));assert!(master.qualified_timeline_for(peer).is_none());
        if let Ok(path)=std::env::var("ROOMFLOW_EXPIRED_CLOCK_SCALARS"){
            let(a,b,c,d,e,f,g,h,i,j)=observation;let text=format!("[{a},{b},{c},{d},{e},{f},{g},{h},{i},{j}]");let mut file=std::fs::OpenOptions::new().write(true).create_new(true).open(path).unwrap();std::io::Write::write_all(&mut file,text.as_bytes()).unwrap();
        }
    }
    #[test]fn roomflow_declared_packet_length_is_bounded_without_truncating_valid_announce_extensions(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();let now=std::time::Instant::now();let mut records=ForeignRecords::new(&[peer]);
        let mut announce=packet(MSG_ANNOUNCE,10,99,0,0);announce.resize(256,0);announce[2..4].copy_from_slice(&256u16.to_be_bytes());records.ingest(peer,&announce,0,now);assert_eq!(records.len(),1);
        let mut truncated=announce.clone();truncated.pop();assert!(ClockSource::packet(peer,&truncated).is_none());let mut oversized=announce;oversized.resize(2049,0);oversized[2..4].copy_from_slice(&2049u16.to_be_bytes());assert!(ClockSource::packet(peer,&oversized).is_none());
    }
    #[test]fn roomflow_source_to_grandmaster_association_qualifies_each_observed_peer_separately(){
        let a:IpAddr="192.0.2.1".parse().unwrap();let b:IpAddr="192.0.2.2".parse().unwrap();let now=std::time::Instant::now();let mut records=ForeignRecords::new(&[a,b]);
        for peer in [a,b]{records.ingest(peer,&packet(MSG_ANNOUNCE,10,99,0,0),0,now);}
        for seq in 1..=3{records.ingest(a,&packet(MSG_SYNC,10,0,seq,0),999_999_900,now);records.ingest(a,&packet(MSG_FOLLOW_UP,10,0,seq,0),0,now);}
        let master=PtpMaster{clock_id:1,foreign:Arc::new(SharedForeign(std::sync::Mutex::new(records))),stop:Arc::new(AtomicBool::new(false)),threads:vec![]};
        assert_eq!(master.qualified_timeline_for(a).unwrap().gm_id,99);assert_eq!(master.qualified_timeline_for(a).unwrap().offset_ns,100);assert!(master.qualified_timeline_for(b).is_none());
        {let mut records=master.foreign.0.lock().unwrap();for seq in 1..=3{records.ingest(b,&packet(MSG_SYNC,10,0,seq,0),999_999_800,now);records.ingest(b,&packet(MSG_FOLLOW_UP,10,0,seq,0),0,now);}}
        assert_eq!(master.qualified_timeline_for(b).unwrap().offset_ns,200);assert_eq!(master.qualified_timeline_for(a).unwrap().offset_ns,100);
    }
    #[test]fn roomflow_binding_change_between_sync_and_followup_invalidates_pending_pair(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();let now=std::time::Instant::now();
        for (source,gm,domain) in [(11,99,0),(10,100,0),(10,99,1)]{
            let mut records=ForeignRecords::new(&[peer]);records.ingest(peer,&packet(MSG_ANNOUNCE,10,99,0,0),0,now);records.ingest(peer,&packet(MSG_SYNC,10,0,1,0),1,now);
            records.ingest(peer,&packet(MSG_ANNOUNCE,source,gm,0,domain),0,now);records.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,1,0),0,now);assert!(records.values().all(|clock|clock.samples==0));
        }
    }
    #[test]fn roomflow_duplicate_replay_stale_wrong_peer_port_domain_sequence_never_builds_fresh_samples(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();let other:IpAddr="192.0.2.2".parse().unwrap();let now=std::time::Instant::now();let mut records=ForeignRecords::new(&[peer]);
        records.ingest(other,&packet(MSG_ANNOUNCE,10,99,0,0),0,now);assert!(records.is_empty());records.ingest(peer,&packet(MSG_ANNOUNCE,10,99,0,0),0,now);
        records.ingest(peer,&packet(MSG_SYNC,10,0,1,0),999_999_900,now);
        let mut wrong_port=packet(MSG_FOLLOW_UP,10,0,1,0);wrong_port[29]=2;records.ingest(peer,&wrong_port,0,now);records.ingest(other,&packet(MSG_FOLLOW_UP,10,0,1,0),0,now);records.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,2,0),0,now);records.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,1,1),0,now);assert_eq!(records.values().next().unwrap().samples,0);
        records.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,1,0),0,now);assert_eq!(records.values().next().unwrap().samples,1);
        for _ in 0..3{records.ingest(peer,&packet(MSG_SYNC,10,0,1,0),999_999_900,now);records.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,1,0),0,now);}assert_eq!(records.values().next().unwrap().samples,1);
        records.ingest(peer,&packet(MSG_SYNC,10,0,2,0),999_999_900,now);records.ingest(peer,&packet(MSG_FOLLOW_UP,10,0,2,0),0,now+Duration::from_secs(2));assert_eq!(records.values().next().unwrap().samples,1);
        records.ingest(peer,&packet(MSG_SYNC,10,0,3,0),0,now+Duration::from_secs(6));assert!(records.is_empty());
    }
    #[test]fn roomflow_correction_fields_and_unsupported_one_step_are_observed_without_speculative_qualification(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();let now=std::time::Instant::now();let mut records=ForeignRecords::new(&[peer]);records.ingest(peer,&packet(MSG_ANNOUNCE,10,99,0,0),0,now);
        let mut sync=packet(MSG_SYNC,10,0,1,0);sync[6]=0;records.ingest(peer,&sync,999_999_900,now);assert_eq!(records.values().next().unwrap().samples,0);assert_eq!(records.values().next().unwrap().one_step_seen,1);
        sync[6]=2;sync[8..16].copy_from_slice(&(65536i64*5).to_be_bytes());let mut follow=packet(MSG_FOLLOW_UP,10,0,1,0);follow[8..16].copy_from_slice(&(65536i64*7).to_be_bytes());records.ingest(peer,&sync,999_999_900,now);records.ingest(peer,&follow,0,now);assert_eq!(records.values().next().unwrap().offset_ns,112);
    }
    #[test]
    fn roomflow_fresh_announce_cannot_keep_stale_offset_samples_qualified(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();let now=std::time::Instant::now();
        let master=PtpMaster{clock_id:1,foreign:Arc::new(SharedForeign::default()),stop:Arc::new(AtomicBool::new(false)),threads:vec![]};
        let mut clock=ForeignMaster{gm_id:2,src_ip:peer,offset_ns:5,last_seen:now,samples:0,announced_at:now,binding_started:now,last_sequence:None,sync_seen:0,follow_up_seen:0,one_step_seen:0,offset_samples:[None;3],priority1:1,clock_class:1,clock_accuracy:1,variance:1,priority2:1};
        for _ in 0..3{clock.observe_offset(5,now-Duration::from_secs(6));}
        clock.last_seen=now; // Actual ANNOUNCE behavior, without any offset evidence.
        master.foreign.0.lock().unwrap().insert(ClockSource::synthetic(peer,2),clock);assert!(master.qualified_timeline_for(peer).is_none());
        {let mut clocks=master.foreign.0.lock().unwrap();let clock=clocks.get_mut(&ClockSource::synthetic(peer,2)).unwrap();clock.observe_offset(-10,now);}
        assert!(master.qualified_timeline_for(peer).is_none());
        master.foreign.0.lock().unwrap().get_mut(&ClockSource::synthetic(peer,2)).unwrap().observe_offset(-10,now);assert!(master.qualified_timeline_for(peer).is_none());
        master.foreign.0.lock().unwrap().get_mut(&ClockSource::synthetic(peer,2)).unwrap().observe_offset(-10,now);assert_eq!(master.qualified_timeline_for(peer).unwrap().offset_ns,-10);
    }
    #[test]
    fn roomflow_clock_observation_distinguishes_no_peer_samples_stale_and_ready_without_shared_inference(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();
        let master=PtpMaster{clock_id:1,foreign:Arc::new(SharedForeign::default()),stop:Arc::new(AtomicBool::new(false)),threads:vec![]};
        assert_eq!(master.clock_observation(peer),(false,0,0,false,false,0));
        let now=std::time::Instant::now();
        let mut clock=ForeignMaster{gm_id:2,src_ip:peer,offset_ns:0,last_seen:now,samples:0,announced_at:now,binding_started:now,last_sequence:None,sync_seen:0,follow_up_seen:0,one_step_seen:0,offset_samples:[None;3],priority1:1,clock_class:1,clock_accuracy:1,variance:1,priority2:1};
        clock.observe_offset(0,now);master.foreign.0.lock().unwrap().insert(ClockSource::synthetic(peer,2),clock);assert_eq!(master.clock_observation(peer),(true,1,1,true,false,1));
        clock.observe_offset(0,now);clock.observe_offset(0,now);master.foreign.0.lock().unwrap().insert(ClockSource::synthetic(peer,2),clock);assert_eq!(master.clock_observation(peer),(true,3,3,true,true,1));
        assert_eq!(master.clock_observation("192.0.2.2".parse().unwrap()),(false,0,0,false,false,1));
        let old=now-Duration::from_secs(6);clock.last_seen=old;clock.offset_samples=[Some(old);3];master.foreign.0.lock().unwrap().insert(ClockSource::synthetic(peer,2),clock);assert_eq!(master.clock_observation(peer),(true,3,0,false,false,1));
    }
    #[test]
    fn roomflow_clock_requires_fresh_three_sample_peer_and_preserves_offset_sign(){
        let peer:IpAddr="192.0.2.1".parse().unwrap();
        let master=PtpMaster{clock_id:1,foreign:Arc::new(SharedForeign::default()),stop:Arc::new(AtomicBool::new(false)),threads:vec![]};
        assert!(master.qualified_timeline_for(peer).is_none());
        let foreign=ForeignMaster{gm_id:2,src_ip:peer,offset_ns:-5000,last_seen:std::time::Instant::now(),samples:2,announced_at:std::time::Instant::now(),binding_started:std::time::Instant::now(),last_sequence:None,sync_seen:0,follow_up_seen:0,one_step_seen:0,offset_samples:[None;3],priority1:1,clock_class:1,clock_accuracy:1,variance:1,priority2:1};
        master.foreign.0.lock().unwrap().insert(ClockSource::synthetic(peer,2),foreign);assert!(master.qualified_timeline_for(peer).is_none());
        {let mut clocks=master.foreign.0.lock().unwrap();let clock=clocks.get_mut(&ClockSource::synthetic(peer,2)).unwrap();let now=std::time::Instant::now();clock.observe_offset(-5000,now);clock.observe_offset(-5000,now);clock.observe_offset(-5000,now);}
        let timeline=master.qualified_timeline_for(peer).unwrap();assert_eq!(timeline.gm_id,2);assert_eq!(timeline.offset_ns,-5000);
        let physical=10_000u64;assert_eq!(physical.checked_add_signed(timeline.offset_ns),Some(5000));
        assert!(master.qualified_timeline_for("192.0.2.2".parse().unwrap()).is_none());
        master.foreign.0.lock().unwrap().get_mut(&ClockSource::synthetic(peer,2)).unwrap().last_seen=std::time::Instant::now()-Duration::from_secs(6);
        assert!(master.qualified_timeline_for(peer).is_none());
    }
    #[test]
    fn the_ptp_ports_are_free_the_moment_the_node_is_dropped() {
        // Ports 319 and 320 are fixed by the standard, so there is exactly one
        // PTP node per machine and a new stream cannot start until the old
        // one's sockets are gone. `drop` used to join only the sender thread
        // while two receive threads still held clones of both sockets, so it
        // returned with the ports still bound for up to their 250 ms read
        // timeout -- long enough that stopping a stream and starting another
        // failed to bind.
        let peer = IpAddr::from([127, 0, 0, 1]);
        let Ok(first) = PtpMaster::start(peer) else {
            // Something else on this machine owns 319/320; nothing to prove.
            return;
        };
        drop(first);

        PtpMaster::start(peer).expect("the ports should be free as soon as drop returns");
    }

    #[test]
    fn clock_identity_persists_across_calls() {
        // Receivers key timing state on this identity, so a later run (a second
        // read of the same file) must return exactly what the first generated.
        let path = temp_clock_path("stable");
        let first = clock_id_from_file(&path);
        let second = clock_id_from_file(&path);
        assert_eq!(first, second, "identity must survive a restart");
        assert!(path.exists(), "identity should have been persisted");
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn clock_identity_regenerates_when_file_is_corrupt() {
        let path = temp_clock_path("corrupt");
        std::fs::create_dir_all(path.parent().unwrap()).unwrap();
        std::fs::write(&path, "not-hex").unwrap();
        let id = clock_id_from_file(&path);
        assert_ne!(id, 0);
        // The bad content must have been replaced, so the next run is stable.
        assert_eq!(id, clock_id_from_file(&path));
        let _ = std::fs::remove_file(&path);
    }

    #[test]
    fn generated_identity_is_locally_administered_unicast() {
        // A generated EUI-64 must set the local bit and clear the multicast
        // bit so it can never collide with a real MAC-derived identity.
        let first = generate_clock_id().to_be_bytes()[0];
        assert_eq!(first & 0b0000_0010, 0b0000_0010, "local bit must be set");
        assert_eq!(first & 0b0000_0001, 0, "multicast bit must be clear");
    }

    #[test]
    fn timestamp_layout() {
        let mut buf = [0u8; 10];
        // 0x1_00000002 seconds + 3ns
        let ns = ((1u64 << 32) + 2) * 1_000_000_000 + 3;
        write_ptp_timestamp(&mut buf, ns);
        assert_eq!(&buf[0..2], &1u16.to_be_bytes());
        assert_eq!(&buf[2..6], &2u32.to_be_bytes());
        assert_eq!(&buf[6..10], &3u32.to_be_bytes());
    }

    #[test]
    fn secs_frac_conversion() {
        let ns = 5 * 1_000_000_000 + 500_000_000; // 5.5s
        let (secs, frac) = ptp_ns_to_secs_frac(ns);
        assert_eq!(secs, 5);
        // 0.5 as a 2^-64 fraction ≈ 0x8000...0; shairport recovers ns via
        // ((frac >> 32) * 1e9) >> 32 — verify roundtrip within 1ns
        let recovered = ((frac >> 32) * 1_000_000_000) >> 32;
        assert!(recovered.abs_diff(500_000_000) <= 1, "{recovered}");
    }

    #[test]
    fn announce_message_fields() {
        let id = [1, 2, 3, 4, 5, 6, 7, 8];
        let a = build_announce(&id, 42);
        assert_eq!(a.len(), 76);
        assert_eq!(a[0] & 0x0F, 0x0B);
        assert_eq!(a[1], 2);
        assert_eq!(u16::from_be_bytes([a[2], a[3]]), 76);
        assert_eq!(&a[20..28], &id);
        assert_eq!(u16::from_be_bytes([a[30], a[31]]), 42);
        assert_eq!(a[47], 128); // sender priority
        assert_eq!(&a[53..61], &id); // grandmasterIdentity
    }

    #[test]
    fn delay_resp_mirrors_request() {
        let our_id = [0xAAu8; 8];
        // Fake Delay_Req: type 1, from clock 0x0102...08 port 1, seq 777
        let mut req = [0u8; 44];
        req[0] = MSG_DELAY_REQ;
        req[1] = 0x02;
        req[4] = 0; // domain
        req[8..16].copy_from_slice(&[0, 0, 0, 0, 0, 0, 0x12, 0x34]); // correction
        req[20..28].copy_from_slice(&[1, 2, 3, 4, 5, 6, 7, 8]);
        req[28..30].copy_from_slice(&1u16.to_be_bytes());
        req[30..32].copy_from_slice(&777u16.to_be_bytes());
        req[33] = 0x7F;

        let resp = build_delay_resp(&our_id, &req, 5_000_000_003).unwrap();
        assert_eq!(resp[0] & 0x0F, MSG_DELAY_RESP);
        assert_eq!(u16::from_be_bytes([resp[2], resp[3]]), 54);
        assert_eq!(u16::from_be_bytes([resp[30], resp[31]]), 777); // seq mirrored
        assert_eq!(resp[32], 3); // control = Delay_Resp
        assert_eq!(resp[33], 0x7F); // logMessageInterval mirrored
        assert_eq!(&resp[8..16], &req[8..16]); // correction mirrored
        assert_eq!(&resp[20..28], &our_id); // our identity as sender
        assert_eq!(&resp[44..54], &req[20..30]); // requestingPortIdentity
                                                 // receiveTimestamp = 5s + 3ns
        assert_eq!(
            u32::from_be_bytes([resp[36], resp[37], resp[38], resp[39]]),
            5
        );
        assert_eq!(
            u32::from_be_bytes([resp[40], resp[41], resp[42], resp[43]]),
            3
        );
        // Truncated request → None
        assert!(build_delay_resp(&our_id, &req[..30], 0).is_none());
    }

    #[test]
    fn sync_has_two_step_flag() {
        let id = [9u8; 8];
        let s = build_sync(&id, 1);
        assert_eq!(s[0] & 0x0F, 0x00);
        assert_eq!(u16::from_be_bytes([s[6], s[7]]), 0x0608);
        let f = build_follow_up(&id, 1, 1_500_000_000);
        assert_eq!(f[0] & 0x0F, 0x08);
        assert_eq!(
            u32::from_be_bytes([f[40], f[41], f[42], f[43]]),
            500_000_000
        );
    }
}
