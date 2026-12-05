//! Streaming session: SETUP (two-phase), RECORD, SET_PARAMETER, feedback,
//! TEARDOWN â€” everything after pairing, over the encrypted RTSP channel.
//!
//! Bodies are binary plists (`application/x-apple-binary-plist`).
//! Flow and field values verified against pyatv's AirPlayV2 (NTP realtime).
use std::net::SocketAddr;

use rand::RngCore;
use tracing::{debug, info};

use crate::connection::{self, RtspConnection};
use crate::session::{pair, SessionError};

pub const ROOMFLOW_AUDIO_FEATURES:u64=(1u64<<40)|(1u64<<41);
/// Closed schema categories, mapped to managed ReceiverAudioRoute values6..13.
#[derive(Clone,Copy,Debug,PartialEq,Eq)]#[repr(u8)]
pub enum CapabilitySchemaIssue{InvalidPlist=1,RootType=2,FeaturesType=3,LegacyContainer=4,LegacyValue=5,ExtendedContainer=6,ExtendedValue=7,ExtendedLimit=8}
#[derive(Clone,Copy,Debug)]pub struct RoomFlowAudioInfo{pub features:Option<u64>,pub aac_buffered:Option<bool>,pub conflicting_formats:bool}
impl RoomFlowAudioInfo{pub fn permits(&self,advertised:u64)->bool{advertised&ROOMFLOW_AUDIO_FEATURES==ROOMFLOW_AUDIO_FEATURES&&self.features.is_none_or(|bits|bits&ROOMFLOW_AUDIO_FEATURES==ROOMFLOW_AUDIO_FEATURES)&&self.aac_buffered!=Some(false)}}
fn integer_bits(value:&plist::Value)->Option<u64>{value.as_unsigned_integer().or_else(||value.as_signed_integer().map(|bits|bits as u64))}
fn capability_error(issue:CapabilitySchemaIssue)->SessionError{SessionError::CapabilitySchema{issue,facts:Default::default()}}
pub fn parse_roomflow_audio_info(body:&[u8])->Result<RoomFlowAudioInfo,SessionError>{
 use CapabilitySchemaIssue::*;
 let value:plist::Value=plist::from_bytes(body).map_err(|_|capability_error(InvalidPlist))?;
 let dict=value.as_dictionary().ok_or_else(||capability_error(RootType))?;
 let features=dict.get("features").map(|value|integer_bits(value).ok_or_else(||capability_error(FeaturesType))).transpose()?;
 let formats=dict.get("supportedFormats").map(|value|value.as_dictionary().ok_or_else(||capability_error(LegacyContainer))).transpose()?.and_then(|dict|dict.get("bufferStream")).map(|value|integer_bits(value).map(|mask|mask&0x400000!=0).ok_or_else(||capability_error(LegacyValue))).transpose()?;
 let extended=dict.get("supportedAudioFormatsExtended").map(|value|value.as_dictionary().ok_or_else(||capability_error(ExtendedContainer))).transpose()?.and_then(|dict|dict.get("bufferStream")).map(|value|{
  let entries=value.as_array().ok_or_else(||capability_error(ExtendedValue))?;
  if entries.len()>64{return Err(capability_error(ExtendedLimit));}
  // Extended values are ordinals, not positions in a u64 storage mask. Real
  // Apple /info tables contain72..77. Accept unknown nonnegative ordinals;
  // never shift/truncate them or reinterpret a negative signed value.
  let values=entries.iter().map(|entry|entry.as_unsigned_integer().ok_or_else(||capability_error(ExtendedValue))).collect::<Result<Vec<_>,_>>()?;
  Ok(values.contains(&22))
 }).transpose()?;
 let conflicting_formats=matches!((formats,extended),(Some(a),Some(b))if a!=b);
 // Any explicit denial wins; an extended table must not erase a legacy denial.
 let aac_buffered=if formats==Some(false)||extended==Some(false){Some(false)}else{extended.or(formats)};
 Ok(RoomFlowAudioInfo{features,aac_buffered,conflicting_formats})
}
fn parse_roomflow_info_response(response:&[u8])->Result<RoomFlowAudioInfo,SessionError>{
 check_ok(response)?;
 let facts=crate::message::header_block_end(response).and_then(|end|crate::http_auth::parse_control_header(&response[..end]).ok()).map(|header|header.facts).unwrap_or_default();
 parse_roomflow_audio_info(connection::extract_body(response)).map_err(|error|match error{SessionError::CapabilitySchema{issue,..}=>SessionError::CapabilitySchema{issue,facts},other=>other})
}
pub fn roomflow_timing_body(controller:&str,group:&str,session:&str,address:std::net::IpAddr,clock:u64)->Result<plist::Value,SessionError>{
 if controller.is_empty()||controller.len()>256||group.len()!=36||!group.bytes().all(|byte|byte.is_ascii_hexdigit()||byte==b'-')||clock==0||address.is_unspecified()||address.is_multicast(){return Err(SessionError::MissingPlistField("valid timing identity"));}
 let mut peer=plist::Dictionary::new();peer.insert("ID".into(),session.into());peer.insert("ClockID".into(),(clock as i64).into());peer.insert("DeviceType".into(),0i64.into());peer.insert("SupportsClockPortMatchingOverride".into(),false.into());peer.insert("Addresses".into(),plist::Value::Array(vec![address.to_string().into()]));
 let mut body=plist::Dictionary::new();body.insert("timingProtocol".into(),"PTP".into());body.insert("deviceID".into(),controller.into());body.insert("macAddress".into(),controller.into());body.insert("sessionUUID".into(),session.into());body.insert("groupUUID".into(),group.into());body.insert("groupContainsGroupLeader".into(),false.into());body.insert("timingPeerInfo".into(),plist::Value::Dictionary(peer.clone()));body.insert("timingPeerList".into(),plist::Value::Array(vec![plist::Value::Dictionary(peer)]));Ok(plist::Value::Dictionary(body))
}
pub fn roomflow_anchor_body(clock:u64,rtp:u32,seconds:u64,fraction:u64,rate:u64)->Result<plist::Value,SessionError>{
 if clock==0||rate>1||seconds>i64::MAX as u64{return Err(SessionError::MissingPlistField("valid anchor"));}let mut body=plist::Dictionary::new();for(key,bits)in[("networkTimeTimelineID",clock),("networkTimeSecs",seconds),("networkTimeFrac",fraction),("networkTimeFlags",0),("rtpTime",u64::from(rtp)),("rate",rate)]{body.insert(key.into(),(bits as i64).into());}Ok(plist::Value::Dictionary(body))
}
/// Ports negotiated with the receiver via SETUP.
#[derive(Debug, Clone, Copy, Default)]
pub struct NegotiatedPorts {
    pub event_port: u16,
    pub timing_port: u16,
    pub data_port: u16,
    pub control_port: u16,
    /// Informational: receiver-advertised buffer size (buffered streams
    /// only, from SETUP phase 2 `audioBufferSize`).
    pub audio_buffer_size: Option<u64>,
}

/// Timing protocol for SETUP phase 1.
#[derive(Debug, Clone, Copy)]
pub enum TimingConfig {
    /// PTP master run by the sender (Shairport Sync, Apple TV, HomePod).
    Ptp,
    /// NTP-style timing on the given sender UDP port (AirPort Express era).
    Ntp { port: u16 },
}

/// Audio stream parameters for SETUP phase 2.
#[derive(Debug, Clone, Copy)]
pub enum StreamFormat {
    /// ALAC/44100/16/2 realtime (ct=2, audioFormat 0x40000)
    AlacRealtime,
    /// Raw PCM realtime (ct=1, audioFormat 0x800) â€” pyatv-style fallback
    PcmRealtime,
    /// AAC-LC/44100/2 buffered (type 103, ct=4, audioFormat 0x400000).
    /// Transport is TCP (dataPort in the SETUP response is a TCP port).
    AacBuffered,
}

/// A paired, encrypted RTSP session ready for stream negotiation.
pub struct StreamSession {
    conn: RtspConnection,
    uri: String,
    /// Random u32 also used as SSRC and streamConnectionID.
    pub session_id: u32,
    dacp_id: String,
    active_remote: u32,
    /// AEAD key for RTP audio (we generate it, receiver gets it in SETUP 2).
    pub shk: [u8; 32],
    /// Whether the audio payload is encrypted with [`Self::shk`].
    ///
    /// AirPlay 2's native scheme, and right for every Apple receiver. But a
    /// receiver's `_raop._tcp` TXT `et` field lists the encryption types it
    /// actually implements, and licensed third-party receivers are seen
    /// offering only `0,4`: unencrypted, or an MFi-derived key. Sending such a
    /// receiver ChaCha-encrypted audio produces a session that looks perfect
    /// and plays silence.
    pub encrypt_audio: bool,
    pub ports: NegotiatedPorts,
    investigation: Option<(crate::setup_observation::SetupInvestigation,u32,u32)>,
}

impl StreamSession {
    pub fn investigate_setup(&mut self,writer:crate::setup_observation::SetupInvestigation,logical:u32,member:u32){self.investigation=Some((writer,logical,member));}
    fn observe_setup(&self,stage:&str,request:Option<&plist::Value>,raw:Option<&[u8]>){if let Some((writer,logical,member))=&self.investigation{writer.capture(*logical,*member,stage,request,raw);}}

    /// Connect + Transient-pair + encrypt. `device_id` from discovery TXT.
    pub fn connect(addr: SocketAddr, device_id: &str) -> Result<Self, SessionError> {
        Self::from_connection(pair(addr, device_id)?)
    }

    /// Wrap an already-paired, already-encrypted connection (e.g. one produced
    /// by `session::pair_verify` for Apple TV / HomePod Normal pairing).
    pub fn from_connection(conn: RtspConnection) -> Result<Self, SessionError> {
        let local_ip = conn.local_ip();
        let mut rng = rand::thread_rng();
        let session_id = rng.next_u32();
        let mut shk = [0u8; 32];
        rng.fill_bytes(&mut shk);
        Ok(StreamSession {
            uri: format!("rtsp://{}/{}", local_ip, session_id),
            session_id,
            dacp_id: format!("{:016X}", rng.next_u64()),
            active_remote: rng.next_u32(),
            shk,
            encrypt_audio: true,
            ports: NegotiatedPorts::default(),
            investigation:None,
            conn,
        })
    }

    /// SETUP phase 1: timing + session metadata â†’ eventPort/timingPort.
    ///
    /// `TimingConfig::Ptp` â€” required by Shairport Sync and HomePod/Apple TV;
    /// the sender must run a PTP master (see `openair-timing::PtpMaster`).
    /// `TimingConfig::Ntp { port }` â€” AirPort Express-era receivers only;
    /// Shairport Sync answers "can not handle NTP streams".
    pub fn setup_timing(&mut self, timing: TimingConfig) -> Result<(), SessionError> {
        let session_uuid = uuid_v4_ish();
        self.setup_timing_identified(timing, crate::identity::sender_id(), &session_uuid, &session_uuid)
    }

    /// RoomFlow supplies one persistent controller identity and one group UUID
    /// per logical output. Physical sessions still have distinct session UUIDs.
    pub fn setup_roomflow_timing(&mut self,controller:&str,group:&str,clock:u64)->Result<(),SessionError>{
        let body=roomflow_timing_body(controller,group,&uuid_v4_ish(),self.conn.local_ip(),clock)?;
        let response=self.request_plist("SETUP",None,body)?;self.ports.event_port=get_port(&response,"eventPort")?;self.ports.timing_port=get_port(&response,"timingPort").unwrap_or(0);Ok(())
    }
    pub fn roomflow_audio_info(&mut self)->Result<RoomFlowAudioInfo,SessionError>{let response=self.conn.request("GET","/info",&[],&[],None)?;parse_roomflow_info_response(&response)}
    fn setup_timing_identified(&mut self, timing: TimingConfig, sender_id: &str, session_uuid: &str, group_uuid: &str) -> Result<(), SessionError> {
        let mut dict = plist::Dictionary::new();
        // One identity for the whole run, shared by every receiver in a group.
        dict.insert("deviceID".into(), sender_id.into());
        dict.insert("macAddress".into(), sender_id.into());
        dict.insert("sessionUUID".into(), session_uuid.into());
        match timing {
            TimingConfig::Ptp => {
                dict.insert("timingProtocol".into(), "PTP".into());
                dict.insert("groupUUID".into(), group_uuid.into());
                let local_ip = self.conn.local_ip().to_string();
                let mut peer_info = plist::Dictionary::new();
                peer_info.insert(
                    "Addresses".into(),
                    plist::Value::Array(vec![local_ip.clone().into()]),
                );
                peer_info.insert("ID".into(), local_ip.into());
                dict.insert("timingPeerInfo".into(), plist::Value::Dictionary(peer_info));
            }
            TimingConfig::Ntp { port } => {
                dict.insert("timingProtocol".into(), "NTP".into());
                dict.insert("timingPort".into(), (port as u64).into());
            }
        }
        dict.insert("isMultiSelectAirPlay".into(), true.into());
        dict.insert("groupContainsGroupLeader".into(), false.into());
        // Receivers make presentation decisions from these, so they are not
        // cosmetic â€” see crate::identity.
        let profile = crate::identity::profile();
        dict.insert("model".into(), profile.model.into());
        dict.insert("name".into(), profile.name.into());
        dict.insert("osName".into(), profile.os_name.into());
        dict.insert("osVersion".into(), profile.os_version.into());
        if let Some(build) = profile.os_build_version {
            dict.insert("osBuildVersion".into(), build.into());
        }
        dict.insert("senderSupportsRelay".into(), false.into());
        dict.insert("sourceVersion".into(), "690.7.1".into());
        dict.insert("statsCollectionEnabled".into(), false.into());

        info!(
            ?timing,
            sender_id,
            model = profile.model,
            os = profile.os_name,
            "SETUP phase 1 (timing)"
        );
        let resp = self.request_plist("SETUP", None, plist::Value::Dictionary(dict))?;
        self.ports.event_port = get_port(&resp, "eventPort")?;
        self.ports.timing_port = get_port(&resp, "timingPort").unwrap_or(0);
        info!(
            event_port = self.ports.event_port,
            timing_port = self.ports.timing_port,
            "SETUP 1 ok"
        );
        Ok(())
    }

    /// SETRATEANCHORTIME with only a `rate` (1 = play, 0 = pause).
    ///
    /// For realtime PTP streams the anchor itself travels on the control
    /// channel (type-215 packets); sending anchor fields here as well creates
    /// two competing anchor sources and constant receiver resyncs.
    pub fn set_rate(&mut self, rate: u64) -> Result<(), SessionError> {
        let mut dict = plist::Dictionary::new();
        dict.insert("rate".into(), rate.into());

        info!(rate, "SETRATEANCHORTIME (rate only)");
        let mut buf = Vec::new();
        plist::to_writer_binary(&mut buf, &plist::Value::Dictionary(dict))
            .map_err(|_| SessionError::PlistEncode)?;
        let raw = self.conn.request(
            "SETRATEANCHORTIME",
            &self.uri.clone(),
            &[
                ("DACP-ID", &self.dacp_id.clone()),
                ("Active-Remote", &self.active_remote.to_string()),
            ],
            &buf,
            Some("application/x-apple-binary-plist"),
        )?;
        check_ok(&raw)
    }

    /// SETRATEANCHORTIME with the full anchor plist (buffered streams).
    ///
    /// Unlike realtime PTP streams â€” where the anchor travels on the control
    /// channel as type-215 packets and this call only ever carries `rate` â€”
    /// buffered streams (type 103) are anchored entirely through this RTSP
    /// call. `network_secs`/`network_frac` come from `ptp_ns_to_secs_frac`
    /// applied to the PTP time at which `rtptime` should play.
    pub fn set_rate_anchor(
        &mut self,
        clock_id: u64,
        rtptime: u32,
        network_secs: u64,
        network_frac: u64,
        rate: u64,
    ) -> Result<(), SessionError> {
        let body=roomflow_anchor_body(clock_id,rtptime,network_secs,network_frac,rate)?;
        info!(rtptime, rate, "SETRATEANCHORTIME (full anchor)");
        let mut buf = Vec::new();
        plist::to_writer_binary(&mut buf, &body)
            .map_err(|_| SessionError::PlistEncode)?;
        let raw = self.conn.request(
            "SETRATEANCHORTIME",
            &self.uri.clone(),
            &[
                ("DACP-ID", &self.dacp_id.clone()),
                ("Active-Remote", &self.active_remote.to_string()),
            ],
            &buf,
            Some("application/x-apple-binary-plist"),
        )?;
        check_ok(&raw)
    }

    /// SETUP phase 2: audio stream definition â†’ dataPort/controlPort.
    ///
    /// For `StreamFormat::AacBuffered` the returned `dataPort` is a **TCP**
    /// port (all other formats use UDP); `audioBufferSize` (informational)
    /// is stashed in `self.ports.audio_buffer_size` when present.
    pub fn setup_stream(
        &mut self,
        format: StreamFormat,
        control_port: u16,
    ) -> Result<(), SessionError> {
        let mut stream = plist::Dictionary::new();
        match format {
            StreamFormat::AlacRealtime | StreamFormat::PcmRealtime => {
                let (ct, audio_format): (u64, u64) = match format {
                    StreamFormat::AlacRealtime => (2, 0x40000),
                    StreamFormat::PcmRealtime => (1, 0x800),
                    StreamFormat::AacBuffered => unreachable!(),
                };
                stream.insert("type".into(), 96u64.into());
                stream.insert("ct".into(), ct.into());
                stream.insert("audioFormat".into(), audio_format.into());
                stream.insert("audioMode".into(), "default".into());
                stream.insert("spf".into(), 352u64.into());
                stream.insert("sr".into(), 44100u64.into());
                stream.insert("latencyMin".into(), 11025u64.into());
                stream.insert("latencyMax".into(), 88200u64.into());
                // Omitted, not zeroed, when the receiver cannot decrypt: the
                // absence of a key is how "send it in the clear" is expressed.
                if self.encrypt_audio {
                    stream.insert("shk".into(), plist::Value::Data(self.shk.to_vec()));
                }
                stream.insert("controlPort".into(), (control_port as u64).into());
                stream.insert("isMedia".into(), true.into());
                stream.insert("supportsDynamicStreamID".into(), false.into());
                stream.insert("streamConnectionID".into(), (self.session_id as u64).into());
            }
            StreamFormat::AacBuffered => {
                stream.insert("type".into(), 103u64.into());
                stream.insert("ct".into(), 4u64.into());
                stream.insert("audioFormat".into(), 0x400000u64.into());
                stream.insert("spf".into(), 1024u64.into());
                stream.insert("sr".into(), 44100u64.into());
                // Omitted, not zeroed, when the receiver cannot decrypt: the
                // absence of a key is how "send it in the clear" is expressed.
                if self.encrypt_audio {
                    stream.insert("shk".into(), plist::Value::Data(self.shk.to_vec()));
                }
                stream.insert("controlPort".into(), (control_port as u64).into());
                stream.insert("isMedia".into(), true.into());
                stream.insert("audioMode".into(), "default".into());
                stream.insert("supportsDynamicStreamID".into(), false.into());
                stream.insert("streamConnectionID".into(), (self.session_id as u64).into());
            }
        }

        let mut dict = plist::Dictionary::new();
        dict.insert(
            "streams".into(),
            plist::Value::Array(vec![plist::Value::Dictionary(stream)]),
        );

        info!(?format, "SETUP phase 2 (audio stream)");
        let resp = self.request_plist("SETUP", None, plist::Value::Dictionary(dict))?;
        let streams = resp
            .as_dictionary()
            .and_then(|d| d.get("streams"))
            .and_then(|v| v.as_array())
            .and_then(|a| a.first())
            .and_then(|v| v.as_dictionary())
            .ok_or(SessionError::MissingPlistField("streams[0]"))?;
        self.ports.data_port = dict_port(streams, "dataPort")?;
        self.ports.control_port = dict_port(streams, "controlPort")?;
        self.ports.audio_buffer_size = streams
            .get("audioBufferSize")
            .and_then(|v| v.as_unsigned_integer());
        info!(data_port = self.ports.data_port, control_port = self.ports.control_port,
              audio_buffer_size = ?self.ports.audio_buffer_size, "SETUP 2 ok");
        Ok(())
    }

    /// RECORD â€” start the session. `seq`/`rtptime` describe the first packet.
    /// SETPEERS â€” tell the receiver which IPs are its PTP timing peers
    /// (i.e. where our master clock lives).
    ///
    /// Required by real Apple receivers (Apple TV / HomePod): without it
    /// their PTP daemon never locks to our clock and RECORD stalls until
    /// the read timeout (hardware-verified on AppleTV5,3 / AirTunes 670.5.1).
    /// Shairport Sync currently ignores it, so it's a harmless no-op there.
    ///
    /// Body: binary plist ARRAY of IP strings â€” this receiver's address
    /// first, then our local address (owntone's order). Deliberately NOT
    /// the whole multi-room group: each receiver's timing world is just
    /// {itself, us}. Cross-listing receivers invites their BMCA to elect a
    /// clock we can't control or that never serves time (hardware-verified:
    /// a Shairport receiver anchored on an Apple TV's clock stays silent â€”
    /// the ATV's clock never reaches it). Multi-room sync instead comes
    /// from per-receiver anchors describing the same physical instant.
    /// Content-Type is the odd-but-genuine `/peer-list-changed` seen in
    /// Apple sender captures.
    pub fn set_peers(&mut self) -> Result<(), SessionError> {
        info!("SETPEERS");
        self.set_peer_addresses(&[self.conn.peer_ip(), self.conn.local_ip()])
    }

    pub fn set_roomflow_peers(&mut self, members: &[std::net::IpAddr]) -> Result<(), SessionError> {
        if members.is_empty() || members.len() > 2 || !members.contains(&self.conn.peer_ip()) ||
            members.iter().any(|ip| ip.is_unspecified() || ip.is_multicast()) ||
            members.iter().collect::<std::collections::HashSet<_>>().len() != members.len() {
            return Err(SessionError::MissingPlistField("complete RoomFlow member map"));
        }
        let mut peers = members.to_vec();
        if !peers.contains(&self.conn.local_ip()) { peers.push(self.conn.local_ip()); }
        self.set_peer_addresses(&peers)
    }

    fn set_peer_addresses(&mut self, addresses: &[std::net::IpAddr]) -> Result<(), SessionError> {
        let peers = plist::Value::Array(addresses.iter().map(|a| a.to_string().into()).collect());
        let mut buf = Vec::new();
        plist::to_writer_binary(&mut buf, &peers).map_err(|_| SessionError::PlistEncode)?;
        let raw = self.conn.request(
            "SETPEERS",
            &self.uri.clone(),
            &[
                ("DACP-ID", &self.dacp_id.clone()),
                ("Active-Remote", &self.active_remote.to_string()),
            ],
            &buf,
            Some("/peer-list-changed"),
        );
        self.observe_setup("setpeers",Some(&peers),raw.as_ref().ok().map(Vec::as_slice));
        check_ok(&raw?)
    }

    pub fn record(&mut self, seq: u16, rtptime: u32) -> Result<(), SessionError> {
        info!("RECORD");
        let rtp_info = format!("seq={};rtptime={}", seq, rtptime);
        let raw = self.conn.request(
            "RECORD",
            &self.uri.clone(),
            &[
                ("Range", "npt=0-"),
                ("Session", "1"),
                ("RTP-Info", &rtp_info),
                ("DACP-ID", &self.dacp_id.clone()),
                ("Active-Remote", &self.active_remote.to_string()),
                ("X-Apple-ProtocolVersion", "1"),
            ],
            &[],
            None,
        );
        self.observe_setup("record",None,raw.as_ref().ok().map(Vec::as_slice));
        check_ok(&raw?)
    }

    /// SET_PARAMETER volume (dBFS: 0 = full, -30 = quiet, -144 = mute).
    pub fn set_volume(&mut self, db: f32) -> Result<(), SessionError> {
        let body = format!("volume: {:.6}\r\n", db);
        let raw = self.conn.request(
            "SET_PARAMETER",
            &self.uri.clone(),
            &[
                ("Session", "1"),
                ("DACP-ID", &self.dacp_id.clone()),
                ("Active-Remote", &self.active_remote.to_string()),
            ],
            body.as_bytes(),
            Some("text/parameters"),
        )?;
        check_ok(&raw)
    }

    /// SET_PARAMETER now-playing metadata (DMAP/DAAP-tagged).
    ///
    /// `rtptime` is the current stream position, which the receiver uses to
    /// associate the metadata with the audio it is about to play.
    pub fn set_metadata(&mut self, dmap: &[u8], rtptime: u32) -> Result<(), SessionError> {
        let rtp_info = format!("rtptime={}", rtptime);
        let raw = self.conn.request(
            "SET_PARAMETER",
            &self.uri.clone(),
            &[
                ("Session", "1"),
                ("RTP-Info", &rtp_info),
                ("DACP-ID", &self.dacp_id.clone()),
                ("Active-Remote", &self.active_remote.to_string()),
            ],
            dmap,
            Some("application/x-dmap-tagged"),
        )?;
        check_ok(&raw)
    }

    /// SET_PARAMETER cover art. `mime` is "image/jpeg" or "image/png".
    pub fn set_artwork(
        &mut self,
        image: &[u8],
        mime: &str,
        rtptime: u32,
    ) -> Result<(), SessionError> {
        let rtp_info = format!("rtptime={}", rtptime);
        let raw = self.conn.request(
            "SET_PARAMETER",
            &self.uri.clone(),
            &[
                ("Session", "1"),
                ("RTP-Info", &rtp_info),
                ("DACP-ID", &self.dacp_id.clone()),
                ("Active-Remote", &self.active_remote.to_string()),
            ],
            image,
            Some(mime),
        )?;
        check_ok(&raw)
    }

    /// Feature bitmask from an encrypted `GET /info`.
    ///
    /// Asked of the receiver rather than taken from the mDNS record we
    /// discovered it with: the record can be stale, and a receiver naming its
    /// own capabilities on the connection we are about to stream over is the
    /// authority.
    pub fn features(&mut self) -> Result<u64, SessionError> {
        let raw = self.conn.request("GET", "/info", &[], &[], None)?;
        check_ok(&raw)?;
        let body = connection::extract_body(&raw);
        let value: plist::Value = plist::from_bytes(body).map_err(|_| SessionError::PlistDecode)?;
        let dict = value.as_dictionary().ok_or(SessionError::PlistDecode)?;
        // Senders in the wild have seen this both signed and unsigned.
        let bits = dict.get("features").and_then(|f| {
            f.as_unsigned_integer()
                .or_else(|| f.as_signed_integer().map(|s| s as u64))
        });
        Ok(bits.unwrap_or(0))
    }

    /// POST /auth-setup, for receivers advertising feature bit 26.
    ///
    /// Such a receiver will complete pairing, agree to a SETUP and then render
    /// nothing until this exchange has happened -- which is a silence with no
    /// error anywhere to explain it. Observed on a Denon AVR-X2700H
    /// (AirTunes/366.0); the documented Sonos behaviour is to reject SETUP
    /// outright, so the same missing step shows up two different ways.
    ///
    /// Only the *receiver* proves anything here: it answers with its MFi
    /// certificate and a signature over our key. The sender needs no MFi
    /// credential of its own, which is why this is implementable in the open
    /// and `/fp-setup` is not. We do not verify the certificate -- there is
    /// nothing we could do with the answer, and the receiver is satisfied by
    /// having been asked.
    pub fn auth_setup(&mut self) -> Result<(), SessionError> {
        let secret = x25519_dalek::EphemeralSecret::random_from_rng(rand::thread_rng());
        let public = x25519_dalek::PublicKey::from(&secret);
        // 0x01 selects the unencrypted variant. 0x02 asks the receiver to
        // encrypt its reply, which would need a key we have no use for.
        let mut body = Vec::with_capacity(33);
        body.push(0x01);
        body.extend_from_slice(public.as_bytes());

        info!("auth-setup (receiver advertises MFi bit 26)");
        let raw = self.conn.request(
            "POST",
            "/auth-setup",
            &[],
            &body,
            Some("application/octet-stream"),
        )?;
        check_ok(&raw)?;
        debug!(
            bytes = connection::extract_body(&raw).len(),
            "auth-setup accepted"
        );
        Ok(())
    }

    /// POST /feedback keepalive (send every ~2s while streaming).
    pub fn feedback(&mut self) -> Result<(), SessionError> {
        let raw = self.conn.request("POST", "/feedback", &[], &[], None)?;
        check_ok(&raw)
    }

    /// TEARDOWN â€” end the session.
    ///
    /// Must carry a binary-plist body: an empty dict closes the whole
    /// connection (a dict with a "streams" array would close just that
    /// stream). Shairport Sync replies 451 "missing plist!" to a bodyless
    /// TEARDOWN.
    pub fn teardown(&mut self) -> Result<(), SessionError> {
        info!("TEARDOWN");
        let mut buf = Vec::new();
        plist::to_writer_binary(
            &mut buf,
            &plist::Value::Dictionary(plist::Dictionary::new()),
        )
        .map_err(|_| SessionError::PlistEncode)?;
        let raw = self.conn.request(
            "TEARDOWN",
            &self.uri.clone(),
            &[("Session", "1")],
            &buf,
            Some("application/x-apple-binary-plist"),
        )?;
        check_ok(&raw)
    }

    /// Terminal RoomFlow cleanup, with an absolute deadline across the whole
    /// encrypted request/response, not a fresh timeout for every partial read.
    /// Always close the original control socket and join its deadline clone.
    pub fn teardown_roomflow(&mut self)->Result<(),SessionError>{
        let deadline=match self.conn.terminal_deadline(std::time::Duration::from_secs(2)){Ok(value)=>value,Err(error)=>{self.conn.close_terminal();return Err(error.into());}};
        let result=self.teardown();self.conn.close_terminal();drop(deadline);result
    }
    pub fn close_roomflow(&self){self.conn.close_terminal();}

    /// Remote (receiver) IP for the UDP sockets.
    pub fn peer_ip(&self) -> std::net::IpAddr {
        self.conn.peer_ip()
    }

    /// `(events_write, events_read)` for the reverse event channel.
    pub fn event_keys(&self) -> Option<([u8; 32], [u8; 32])> {
        self.conn.event_keys()
    }

    fn request_plist(
        &mut self,
        method: &str,
        path: Option<&str>,
        body: plist::Value,
    ) -> Result<plist::Value, SessionError> {
        let mut buf = Vec::new();
        plist::to_writer_binary(&mut buf, &body).map_err(|_| SessionError::PlistEncode)?;
        // Both sides of every plist exchange, because what a receiver *grants*
        // is the only record of what it agreed to. Diagnosing the Denon
        // AVR-X2700H (AirTunes/366.0), which accepts a realtime session and
        // renders nothing, came down to not knowing the negotiated audio
        // format -- the size of the body was logged, never its contents.
        //
        // Safe to dump wholesale: artwork and metadata do not come through
        // here, they go straight to `conn.request` with a raw body, so these
        // plists are always small control dictionaries.
        debug!(%method, plist = ?body, "plist request");
        let uri = path.map(str::to_string).unwrap_or_else(|| self.uri.clone());
        let raw = self.conn.request(
            method,
            &uri,
            &[
                ("DACP-ID", &self.dacp_id.clone()),
                ("Active-Remote", &self.active_remote.to_string()),
                ("Client-Instance", &self.dacp_id.clone()),
                ("X-Apple-ProtocolVersion", "1"),
            ],
            &buf,
            Some("application/x-apple-binary-plist"),
        );
        if method=="SETUP"{let stage=if body.as_dictionary().is_some_and(|d|d.contains_key("streams")){"stream-setup"}else{"timing-setup"};self.observe_setup(stage,Some(&body),raw.as_ref().ok().map(Vec::as_slice));}
        let raw=raw?;
        check_ok(&raw)?;
        let body = connection::extract_body(&raw);
        debug!(bytes = body.len(), "plist response body");
        let decoded: plist::Value =
            plist::from_bytes(body).map_err(|_| SessionError::PlistDecode)?;
        debug!(%method, plist = ?decoded, "plist response");
        Ok(decoded)
    }
}

fn check_ok(raw: &[u8]) -> Result<(), SessionError> {
    match connection::status_code(raw) {
        Some(200) => Ok(()),
        Some(code) => Err(SessionError::Http(code)),
        None => Err(SessionError::EmptyResponse),
    }
}

fn get_port(resp: &plist::Value, key: &'static str) -> Result<u16, SessionError> {
    resp.as_dictionary()
        .and_then(|d| dict_port(d, key).ok())
        .ok_or(SessionError::MissingPlistField(key))
}

fn dict_port(d: &plist::Dictionary, key: &'static str) -> Result<u16, SessionError> {
    d.get(key)
        .and_then(|v| v.as_unsigned_integer())
        .map(|v| v as u16)
        .ok_or(SessionError::MissingPlistField(key))
}

/// RFC-4122-shaped random UUID string (uppercase, like Apple senders send).
fn uuid_v4_ish() -> String {
    let mut b = [0u8; 16];
    rand::thread_rng().fill_bytes(&mut b);
    b[6] = (b[6] & 0x0F) | 0x40;
    b[8] = (b[8] & 0x3F) | 0x80;
    format!(
        "{:02X}{:02X}{:02X}{:02X}-{:02X}{:02X}-{:02X}{:02X}-{:02X}{:02X}-{:02X}{:02X}{:02X}{:02X}{:02X}{:02X}",
        b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7], b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15]
    )
}

#[cfg(test)]mod roomflow_plan_tests{
 use super::*;
 fn bytes(value:&plist::Value)->Vec<u8>{let mut out=vec![];plist::to_writer_binary(&mut out,value).unwrap();out}
 fn info(features:Option<u64>,format:Option<bool>,extended:bool)->Vec<u8>{let mut root=plist::Dictionary::new();if let Some(bits)=features{root.insert("features".into(),(bits as i64).into());}if let Some(aac)=format{let mut formats=plist::Dictionary::new();formats.insert("bufferStream".into(),if extended{plist::Value::Array(vec![(if aac{22i64}else{1}).into()])}else{(if aac{0x400000i64}else{1}).into()});root.insert(if extended{"supportedAudioFormatsExtended"}else{"supportedFormats"}.into(),plist::Value::Dictionary(formats));}bytes(&plist::Value::Dictionary(root))}
 #[test]fn roomflow_capability_plan_never_uses_kind_or_missing_advertisements_as_timing_bypass(){for extended in [false,true]{assert!(parse_roomflow_audio_info(&info(Some(ROOMFLOW_AUDIO_FEATURES),Some(true),extended)).unwrap().permits(ROOMFLOW_AUDIO_FEATURES));assert!(!parse_roomflow_audio_info(&info(Some(1<<40),Some(true),extended)).unwrap().permits(ROOMFLOW_AUDIO_FEATURES));assert!(!parse_roomflow_audio_info(&info(None,Some(false),extended)).unwrap().permits(ROOMFLOW_AUDIO_FEATURES));}let absent=parse_roomflow_audio_info(&info(None,None,false)).unwrap();assert!(absent.permits(ROOMFLOW_AUDIO_FEATURES));assert!(!absent.permits(1<<40));assert!(parse_roomflow_audio_info(b"not a plist").is_err());let mut malformed_dict=plist::Dictionary::new();malformed_dict.insert("features".into(),"not an integer".into());let malformed=plist::Value::Dictionary(malformed_dict);assert!(parse_roomflow_audio_info(&bytes(&malformed)).is_err());}
 #[test]fn roomflow_extended_ordinals_above_63_are_valid_unknowns_not_mask_positions(){
  for ordinals in [vec![22u64,72,77],vec![72,22,u64::MAX]]{let mut table=plist::Dictionary::new();table.insert("bufferStream".into(),plist::Value::Array(ordinals.into_iter().map(plist::Value::from).collect()));let mut root=plist::Dictionary::new();root.insert("supportedAudioFormatsExtended".into(),table.into());assert!(parse_roomflow_audio_info(&bytes(&root.into())).unwrap().permits(ROOMFLOW_AUDIO_FEATURES));}
  let mut table=plist::Dictionary::new();table.insert("bufferStream".into(),plist::Value::Array(vec![22i64.into(),(-1i64).into()]));let mut root=plist::Dictionary::new();root.insert("supportedAudioFormatsExtended".into(),table.into());assert!(matches!(parse_roomflow_audio_info(&bytes(&root.into())),Err(SessionError::CapabilitySchema{issue:CapabilitySchemaIssue::ExtendedValue,..})));
 }
 #[test]fn roomflow_present_format_tables_cannot_hide_each_others_explicit_denials(){
  for(legacy,extended,allowed,conflict)in[(true,true,true,false),(false,true,false,true),(true,false,false,true),(false,false,false,false)]{let mut root:plist::Value=plist::from_bytes(&info(Some(ROOMFLOW_AUDIO_FEATURES),Some(legacy),false)).unwrap();let extra:plist::Value=plist::from_bytes(&info(None,Some(extended),true)).unwrap();root.as_dictionary_mut().unwrap().insert("supportedAudioFormatsExtended".into(),extra.as_dictionary().unwrap()["supportedAudioFormatsExtended"].clone());let parsed=parse_roomflow_audio_info(&bytes(&root)).unwrap();assert_eq!(parsed.permits(ROOMFLOW_AUDIO_FEATURES),allowed);assert_eq!(parsed.conflicting_formats,conflict);}
 }
 #[test]fn roomflow_capability_schema_errors_are_closed_bounded_and_preserve_response_facts(){
  use CapabilitySchemaIssue::*;
  for(key,value,issue)in[("features",plist::Value::String("invalid".into()),FeaturesType),("supportedFormats",plist::Value::Array(vec![]),LegacyContainer),("supportedAudioFormatsExtended",plist::Value::Array(vec![]),ExtendedContainer)]{let mut root=plist::Dictionary::new();root.insert(key.into(),value);assert!(matches!(parse_roomflow_audio_info(&bytes(&root.into())),Err(SessionError::CapabilitySchema{issue:actual,..})if actual==issue));}
  let mut table=plist::Dictionary::new();table.insert("bufferStream".into(),plist::Value::Array(vec![22i64.into();65]));let mut root=plist::Dictionary::new();root.insert("supportedAudioFormatsExtended".into(),table.into());assert!(matches!(parse_roomflow_audio_info(&bytes(&root.into())),Err(SessionError::CapabilitySchema{issue:ExtendedLimit,..})));
  let body=b"not a plist";let mut response=format!("RTSP/1.0 200 OK\r\nCSeq: 1\r\nContent-Length: {}\r\n\r\n",body.len()).into_bytes();response.extend_from_slice(body);
  assert!(matches!(parse_roomflow_info_response(&response),Err(SessionError::CapabilitySchema{issue:InvalidPlist,facts})if facts.status==Some(200)&&facts.protocol==3&&facts.framing==1&&facts.cseq_present));
 }
 // Inspect actual binary-plist object markers, not an independently written plist.
 fn assert_no_128_bit_integer(raw:&[u8]){let trailer=&raw[raw.len()-32..];let width=usize::from(trailer[6]);let count=u64::from_be_bytes(trailer[8..16].try_into().unwrap())as usize;let table=u64::from_be_bytes(trailer[24..32].try_into().unwrap())as usize;for index in 0..count{let offset=raw[table+index*width..table+(index+1)*width].iter().fold(0usize,|n,b|(n<<8)|usize::from(*b));assert_ne!(raw[offset],0x14,"128-bit integer on actual wire");}}
 #[test]fn roomflow_actual_timing_and_anchor_preserve_all_clock_and_fraction_bits_in_64_bit_wire_integers(){for bits in [1u64,i64::MAX as u64,1<<63,u64::MAX]{let timing=roomflow_timing_body("02:00:00:00:00:01","00000000-0000-0000-0000-000000000000","synthetic-session","192.0.2.1".parse().unwrap(),bits).unwrap();let raw=bytes(&timing);assert_no_128_bit_integer(&raw);let decoded:plist::Value=plist::from_bytes(&raw).unwrap();let dict=decoded.as_dictionary().unwrap();let peer=dict["timingPeerInfo"].as_dictionary().unwrap();assert_eq!(integer_bits(&peer["ClockID"]),Some(bits));assert_eq!(&dict["timingPeerInfo"],&dict["timingPeerList"].as_array().unwrap()[0]);assert_eq!(peer["DeviceType"].as_signed_integer(),Some(0));for frac in [0u64,i64::MAX as u64,1<<63,u64::MAX]{let raw=bytes(&roomflow_anchor_body(bits,u32::MAX,42,frac,1).unwrap());assert_no_128_bit_integer(&raw);let decoded:plist::Value=plist::from_bytes(&raw).unwrap();let d=decoded.as_dictionary().unwrap();assert_eq!(integer_bits(&d["networkTimeTimelineID"]),Some(bits));assert_eq!(integer_bits(&d["networkTimeFrac"]),Some(frac));assert_eq!(integer_bits(&d["rtpTime"]),Some(u32::MAX as u64));}}assert!(roomflow_anchor_body(0,0,0,0,1).is_err());assert!(roomflow_anchor_body(1,0,u64::MAX,0,1).is_err());}
}
