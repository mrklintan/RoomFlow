/// Full pair-then-GET-/info session.
///
/// This is the first real end-to-end test of the protocol stack:
///   1. TCP connect
///   2. POST /pair-setup M1 (send A)
///   3. POST /pair-setup M3 (send M1 proof, receive M2 proof)
///   4. Enable encrypted channel
///   5. GET /info (encrypted) — if this succeeds, the full crypto stack works
use std::net::SocketAddr;

use openair_pairing::{Identity, NormalPairing, PairVerify, PeerCredentials, TransientPairing};
use thiserror::Error;
use tracing::{debug, info, warn};

use crate::connection::{self, RtspConnection};

#[derive(Debug, Error)]
pub enum SessionError {
    #[error("TCP error: {0}")]
    Io(#[from] std::io::Error),
    #[error("pairing failed: {0}")]
    Pairing(#[from] openair_pairing::PairingError),
    /// HTTP 470 — device requires explicit user authorization (Apple TV access control).
    /// User must approve the connection on the device screen, or check Home app
    /// "Speakers & TV Access" setting.
    #[error("device requires user authorization (HTTP 470) — approve on the device screen")]
    AuthorizationRequired,
    /// The accessory has no record of us: it was reset, or the pairing was
    /// removed on its side. Distinct from [`SessionError::Pairing`] because
    /// the remedy is different -- pairing again fixes this and nothing else
    /// does, so the caller can offer exactly that instead of a dead end.
    #[error("the receiver rejected our stored pairing — it needs pairing again")]
    CredentialsRejected,
    #[error("unexpected HTTP status {0}")]
    Http(u16),
    #[error("empty response")]
    EmptyResponse,
    #[error("missing plist field: {0}")]
    MissingPlistField(&'static str),
    #[error("failed to encode plist body")]
    PlistEncode,
    #[error("failed to decode plist response")]
    PlistDecode,
    #[error("invalid receiver capability schema")]
    CapabilitySchema{issue:crate::stream::CapabilitySchemaIssue,facts:crate::http_auth::Facts},
}

/// Local scalar observation only. Never serialize response bodies, PINs,
/// addresses, keys or error strings from the protocol implementation.
#[derive(Clone,Copy,Debug)]
pub struct PairSetupDiagnostic {pub stage:u8,pub outcome:u8,pub http_status:Option<u16>,pub tlv_error:Option<u8>,pub transport_issue:u8,pub pin_requested:bool,pub framing_issue:u8,pub response_protocol:u8,pub response_framing:u8,pub cseq_present:bool}
impl PairSetupDiagnostic {
    fn initial()->Self{Self{stage:1,outcome:0,http_status:None,tlv_error:None,transport_issue:0,pin_requested:false,framing_issue:0,response_protocol:0,response_framing:0,cseq_present:false}}
    pub fn failed(mut self,error:&SessionError)->Self{
        if let SessionError::Io(io)=error{if let Some(detail)=crate::http_auth::failure(io){self.http_status=detail.facts.status;self.framing_issue=detail.reason;self.response_protocol=detail.facts.protocol;self.response_framing=detail.facts.framing;self.cseq_present=detail.facts.cseq_present;}}
        self.outcome=match error{SessionError::Io(io)=>{self.transport_issue=match io.kind(){std::io::ErrorKind::TimedOut|std::io::ErrorKind::WouldBlock=>1,std::io::ErrorKind::InvalidData=>2,std::io::ErrorKind::UnexpectedEof|std::io::ErrorKind::ConnectionReset|std::io::ErrorKind::BrokenPipe=>3,std::io::ErrorKind::Interrupted=>{return Self{outcome:7,..self};},_=>4};2},SessionError::Http(_)|SessionError::AuthorizationRequired=>3,SessionError::Pairing(openair_pairing::PairingError::ServerError(code))=>{self.tlv_error=Some(*code);4},SessionError::Pairing(openair_pairing::PairingError::MissingField(_)|openair_pairing::PairingError::UnexpectedState{..})=>5,SessionError::Pairing(_)=>6,_=>5};self
    }
}

/// Connect and Transient-pair, returning the encrypted connection.
pub fn pair(addr: SocketAddr, device_id: &str) -> Result<RtspConnection, SessionError> {
    info!(addr = %addr, "connecting");
    let conn = RtspConnection::connect(addr, device_id)?;

    transient_connection(conn,false)
}

/// Capability-selected session authorization. Strict bounded framing, SRP M4
/// proof verification and encrypted control/events; never a fallback after denial.
pub fn pair_transient_roomflow(addr:SocketAddr, controller_id:&str)->Result<RtspConnection,SessionError>{
    transient_connection(RtspConnection::connect_roomflow(addr,controller_id)?,true)
}
fn transient_connection(mut conn:RtspConnection,start_session:bool)->Result<RtspConnection,SessionError>{
    let keys=transient_exchange(&mut |path,body|conn.request_authentication("POST",path,&[("X-Apple-HKP","4")],body,Some("application/octet-stream")).map_err(SessionError::Io),start_session)?;
    conn.enable_encryption(&keys.write,&keys.read);conn.set_event_keys(keys.events_write,keys.events_read);Ok(conn)
}
fn transient_exchange(request:&mut dyn FnMut(&str,&[u8])->Result<Vec<u8>,SessionError>,start_session:bool)->Result<openair_pairing::PairingKeys,SessionError>{
    if start_session {
        let response=request("/pair-pin-start",&[])?;
        if !matches!(connection::status_code(&response),Some(200..=299|404)){check_status(&response,200)?;}
    }
    let pairing=TransientPairing::new();
    let m2_raw=request("/pair-setup",&pairing.build_m1())?;check_status(&m2_raw,200)?;
    let(m3,proof,key)=pairing.process_m2_build_m3(connection::extract_body(&m2_raw))?;
    let m4_raw=request("/pair-setup",&m3)?;check_status(&m4_raw,200)?;
    // Encryption is impossible until the receiver's SRP proof validates.
    Ok(pairing.process_m4(connection::extract_body(&m4_raw),&proof,&key)?)
}

/// One-time Normal pair-setup (X-Apple-HKP: 3) for Apple TV / HomePod.
///
/// POST /pair-pin-start makes the device display a PIN on screen;
/// `pin_provider` is called after M2 so the user can type it in.
/// On success the accessory's long-term identity is returned — persist it
/// and use [`pair_verify`] for all future connections.
pub fn pair_setup_normal(
    addr: SocketAddr,
    device_id: &str,
    identity: &Identity,
    pin_provider: &mut dyn FnMut() -> String,
) -> Result<PeerCredentials, SessionError> {
    info!(addr = %addr, "connecting for Normal pair-setup");
    pair_setup_connection(RtspConnection::connect(addr, device_id)?, identity, &mut || Ok(pin_provider()), false, &mut |_|Ok(()))
}

/// Explicit user-initiated RoomFlow controller authorization. Same pinned SRP/
/// Ed25519 flow, bounded strict connection, no transient fallback or file store.
pub fn pair_setup_roomflow(addr: SocketAddr, controller_id: &str, identity: &Identity,
    pin_provider: &mut dyn FnMut() -> Result<String, SessionError>, observer:&mut dyn FnMut(PairSetupDiagnostic)->Result<(),SessionError>) -> Result<PeerCredentials, SessionError> {
    let connection=match RtspConnection::connect_roomflow(addr,controller_id){Ok(value)=>value,Err(error)=>{let error=SessionError::Io(error);observer(PairSetupDiagnostic::initial().failed(&error))?;return Err(error);}};
    pair_setup_connection(connection,identity,pin_provider,true,observer)
}
fn pair_setup_connection(mut connection:RtspConnection,identity:&Identity,pin_provider:&mut dyn FnMut()->Result<String,SessionError>,strict:bool,observer:&mut dyn FnMut(PairSetupDiagnostic)->Result<(),SessionError>)->Result<PeerCredentials,SessionError>{
    normal_pair_exchange(&mut|path,body|connection.request_authentication("POST",path,&[("X-Apple-HKP","3")],body,Some("application/octet-stream")).map_err(SessionError::Io),identity,pin_provider,strict,observer)
}
fn normal_pair_exchange(request:&mut dyn FnMut(&str,&[u8])->Result<Vec<u8>,SessionError>,identity:&Identity,pin_provider:&mut dyn FnMut()->Result<String,SessionError>,strict:bool,observer:&mut dyn FnMut(PairSetupDiagnostic)->Result<(),SessionError>)->Result<PeerCredentials,SessionError>{
    let mut diagnostic=PairSetupDiagnostic::initial();observer(diagnostic)?;
    let result=(||{
        diagnostic.stage=2;diagnostic.http_status=None;let pin_start=request("/pair-pin-start",&[])?;diagnostic.http_status=connection::status_code(&pin_start);
        if strict&&!matches!(diagnostic.http_status,Some(200..=299|404)){check_status(&pin_start,200)?;}observer(diagnostic)?;
        let pairing=NormalPairing::new();diagnostic.stage=3;diagnostic.http_status=None;
        let m2=request("/pair-setup",&pairing.build_m1())?;diagnostic.http_status=connection::status_code(&m2);check_status(&m2,200)?;
        let body=connection::extract_body(&m2);NormalPairing::validate_m2(body)?;observer(diagnostic)?;
        diagnostic.stage=4;diagnostic.pin_requested=true;observer(diagnostic)?;let pin=pin_provider()?;
        diagnostic.stage=5;diagnostic.http_status=None;let(m3,proof,key)=pairing.process_m2_build_m3(body,pin.trim())?;
        let m4=request("/pair-setup",&m3)?;diagnostic.http_status=connection::status_code(&m4);check_status(&m4,200)?;observer(diagnostic)?;
        let(m5,encrypt_key)=pairing.process_m4_build_m5(connection::extract_body(&m4),&proof,&key,identity)?;
        diagnostic.stage=6;diagnostic.http_status=None;let m6=request("/pair-setup",&m5)?;diagnostic.http_status=connection::status_code(&m6);check_status(&m6,200)?;
        let peer=pairing.process_m6(connection::extract_body(&m6),&key,&encrypt_key)?;diagnostic.stage=7;diagnostic.outcome=1;observer(diagnostic)?;Ok(peer)
    })();
    if let Err(error)=&result{let final_diagnostic=diagnostic.failed(error);let _=observer(final_diagnostic);}
    result
}

/// Per-connection pair-verify (X-Apple-HKP: 3) using stored credentials.
/// Returns the encrypted connection, like [`pair`] does for Transient.
pub fn pair_verify(
    addr: SocketAddr,
    device_id: &str,
    identity: Identity,
    peer: PeerCredentials,
) -> Result<RtspConnection, SessionError> {
    info!(addr = %addr, "connecting (pair-verify)");
    pair_verify_connection(RtspConnection::connect(addr, device_id)?, identity, peer)
}

/// Existing credentials only, strict bounded RTSP framing, no transient fallback
/// and no access to any plaintext on-disk pairing store.
pub fn pair_verify_roomflow(addr: SocketAddr, controller_id: &str, identity: Identity, peer: PeerCredentials) -> Result<RtspConnection, SessionError> {
    pair_verify_connection(RtspConnection::connect_roomflow(addr, controller_id)?, identity, peer)
}

fn pair_verify_connection(mut conn: RtspConnection, identity: Identity, peer: PeerCredentials) -> Result<RtspConnection, SessionError> {
    let hkp = [("X-Apple-HKP", "3")];
    let mut pv = PairVerify::new(identity, peer);

    info!("pair-verify M1");
    let m2_raw = conn.request_authentication(
        "POST",
        "/pair-verify",
        &hkp,
        &pv.build_m1(),
        Some("application/octet-stream"),
    )?;
    check_status(&m2_raw, 200)?;

    info!("pair-verify M3");
    let m3_body = pv
        .process_m2_build_m3(connection::extract_body(&m2_raw))
        .map_err(rejected_credentials)?;
    let m4_raw = conn.request_authentication(
        "POST",
        "/pair-verify",
        &hkp,
        &m3_body,
        Some("application/octet-stream"),
    )?;
    check_status(&m4_raw, 200)?;

    let keys = pv
        .process_m4(connection::extract_body(&m4_raw))
        .map_err(rejected_credentials)?;
    conn.enable_encryption(&keys.write, &keys.read);
    conn.set_event_keys(keys.events_write, keys.events_read);
    info!("encrypted channel established (pair-verify)");
    Ok(conn)
}

/// Pair with a device using Transient pairing and send an encrypted GET /info.
/// Returns the raw (decrypted) GET /info response on success.
pub fn pair_and_get_info(addr: SocketAddr, device_id: &str) -> Result<Vec<u8>, SessionError> {
    let mut conn = pair(addr, device_id)?;
    info!("GET /info (encrypted)");
    let info_raw = conn.request("GET", "/info", &[], &[], None)?;
    debug!(bytes = info_raw.len(), "GET /info response received");
    Ok(info_raw)
}

/// Reshape an authentication failure seen *during pair-verify* into the one
/// error whose remedy the caller can act on.
///
/// Only meaningful here. The same TLV code in pair-setup means a mistyped PIN,
/// where "pair again" is what the user is already doing.
fn rejected_credentials(e: openair_pairing::PairingError) -> SessionError {
    if e.is_authentication() {
        warn!("the receiver rejected our stored pairing ({e})");
        return SessionError::CredentialsRejected;
    }
    SessionError::Pairing(e)
}

fn check_status(response: &[u8], expected: u16) -> Result<(), SessionError> {
    match connection::status_code(response) {
        Some(code) if code == expected => Ok(()),
        Some(470) => Err(SessionError::AuthorizationRequired),
        Some(code) => Err(SessionError::Http(code)),
        None => Err(SessionError::EmptyResponse),
    }
}

#[cfg(test)]mod roomflow_auth_tests{
 use super::*;
 fn response(status:u16,body:&[u8])->Vec<u8>{let mut bytes=format!("RTSP/1.0 {status} result\r\nContent-Length: {}\r\n\r\n",body.len()).into_bytes();bytes.extend_from_slice(body);bytes}
 fn normal_fixture(status:u16,body:&[u8])->Vec<u8>{let mut bytes=format!("HTTP/1.1 {status} result\r\nContent-Length: {}\r\n\r\n",body.len()).into_bytes();bytes.extend_from_slice(body);bytes}
 fn challenge()->Vec<u8>{let mut public=vec![0;384];public[383]=3;openair_pairing::tlv8::encode(&[(openair_pairing::tlv8::Tag::State,&[2]),(openair_pairing::tlv8::Tag::Salt,&[1;16]),(openair_pairing::tlv8::Tag::PublicKey,&public)])}
 #[test]fn roomflow_normal_pre_pin_http_and_tlv_failures_are_observed_without_prompt_or_fallback(){
  let mut zero_public=challenge();*zero_public.last_mut().unwrap()=0;
  for (status,body,outcome,tlv) in [(403,vec![],3,None),(200,vec![6,1,2,7,1,2],4,Some(2)),(200,vec![6,10,2],5,None),(200,zero_public,5,None)]{
   let identity=Identity::generate();let mut calls=0;let mut pins=0;let mut observations=Vec::new();
   let result=normal_pair_exchange(&mut|_,_|{calls+=1;Ok(normal_fixture(if calls==1{200}else{status},if calls==1{&[]}else{&body}))},&identity,&mut||{pins+=1;Ok("1234".into())},true,&mut|state|{observations.push(state);Ok(())});
   assert!(result.is_err());assert_eq!(calls,2);assert_eq!(pins,0);let last=observations.last().unwrap();assert_eq!(last.stage,3);assert_eq!(last.http_status,Some(status));assert_eq!(last.outcome,outcome);assert_eq!(last.tlv_error,tlv);
  }
 }
 #[test]fn roomflow_normal_rejected_or_invalid_m4_after_visible_pin_never_produces_peer_or_m5(){
  for invalid_proof in [false,true]{let identity=Identity::generate();let mut calls=0;let mut pins=0;let mut last=None;
   let result=normal_pair_exchange(&mut|_,_|{calls+=1;assert!(calls<=3,"rejection must never reach M5");let body=match calls{1=>vec![],2=>challenge(),_=>if invalid_proof{let mut b=vec![6,1,4,4,64];b.extend_from_slice(&[0;64]);b}else{vec![6,1,4,7,1,2]}};Ok(normal_fixture(200,&body))},&identity,&mut||{pins+=1;Ok("9999".into())},true,&mut|state|{last=Some(state);Ok(())});
   assert!(result.is_err());assert_eq!(calls,3);assert_eq!(pins,1);let diagnostic=last.unwrap();assert_eq!(diagnostic.stage,5);assert_eq!(diagnostic.outcome,if invalid_proof{6}else{4});assert_eq!(diagnostic.tlv_error,if invalid_proof{None}else{Some(2)});
  }
 }
 #[test]fn roomflow_http_no_content_pin_start_ack_does_not_grant_authorization(){
  let identity=Identity::generate();let mut calls=0;let result=normal_pair_exchange(&mut|_,_|{calls+=1;Ok(normal_fixture(if calls==1{204}else{403},&[]))},&identity,&mut||panic!("no valid M2, no PIN"),true,&mut |_|Ok(()));assert!(result.is_err());assert_eq!(calls,2);
 }
 #[test]fn roomflow_normal_valid_m2_reaches_pin_once_and_cancel_never_sends_m3(){
  let identity=Identity::generate();let mut calls=0;let mut pins=0;let mut last=None;
  let result=normal_pair_exchange(&mut|_,_|{calls+=1;Ok(normal_fixture(200,&if calls==1{vec![]}else{challenge()}))},&identity,&mut||{pins+=1;Err(SessionError::Io(std::io::ErrorKind::Interrupted.into()))},true,&mut|state|{last=Some(state);Ok(())});
  assert!(result.is_err());assert_eq!(calls,2);assert_eq!(pins,1);let last=last.unwrap();assert_eq!(last.stage,4);assert_eq!(last.outcome,7);
 }
 #[test]fn roomflow_normal_denial_and_transport_framing_stop_at_exact_pre_pin_stage(){
  let identity=Identity::generate();for transport in [false,true]{let mut calls=0;let mut last=None;let result=normal_pair_exchange(&mut|_,_|{calls+=1;if transport&&calls==2{return Err(SessionError::Io(std::io::ErrorKind::InvalidData.into()));}Ok(normal_fixture(if transport{200}else{470},&[]))},&identity,&mut||panic!("PIN not allowed"),true,&mut|state|{last=Some(state);Ok(())});assert!(result.is_err());let last=last.unwrap();assert_eq!(last.stage,if transport{3}else{2});assert_eq!(last.outcome,if transport{2}else{3});assert_eq!(last.transport_issue,if transport{2}else{0});assert_eq!(calls,if transport{2}else{1});}
 }
 #[test]fn explicit_receiver_denial_never_changes_auth_method_or_sends_m3(){let mut calls=0;let result=transient_exchange(&mut|path,_|{calls+=1;Ok(if path=="/pair-pin-start"{response(200,&[])}else{response(470,&[])})},true);assert!(matches!(result,Err(SessionError::AuthorizationRequired)));assert_eq!(calls,2);}
 #[test]fn session_preflight_access_denial_is_not_ignored(){let mut calls=0;let result=transient_exchange(&mut|_,_|{calls+=1;Ok(response(403,&[]))},true);assert!(matches!(result,Err(SessionError::Http(403))));assert_eq!(calls,1);}
 #[test]fn invalid_m4_cannot_enable_an_encrypted_session(){let mut calls=0;let result=transient_exchange(&mut|path,body|{calls+=1;if path=="/pair-pin-start"{return Ok(response(404,&[]));}if calls==2{assert_eq!(body,[0,1,0,6,1,1,19,1,16]);let mut b=vec![0u8;384];b[383]=3;let mut tlv=vec![6,1,2,2,16];tlv.extend_from_slice(&[1;16]);tlv.extend_from_slice(&[3,255]);tlv.extend_from_slice(&b[..255]);tlv.extend_from_slice(&[3,129]);tlv.extend_from_slice(&b[255..]);return Ok(response(200,&tlv));}let mut invalid=vec![6,1,4,4,64];invalid.extend_from_slice(&[0;64]);Ok(response(200,&invalid))},true);assert!(matches!(result,Err(SessionError::Pairing(_))));assert_eq!(calls,3);}
}
