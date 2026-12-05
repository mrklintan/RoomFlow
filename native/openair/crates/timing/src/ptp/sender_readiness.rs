// Session-bound proof that a selected peer is measuring the advertised local GM.
// A sent response is not an acoustic synchronization or receiver-lock guarantee.
use super::{ClockSource,header,write_ptp_timestamp,MSG_DELAY_RESP};
use std::{collections::{HashMap,HashSet},net::IpAddr,time::{Duration,Instant}};
const FRESH:Duration=Duration::from_secs(5);
const SETTLE:Duration=Duration::from_millis(250);
#[derive(Clone,Copy)]struct Advertisement{clock:u64,epoch:u64,at:Instant,active:bool,announced:bool}
#[derive(Clone,Copy)]pub(super) struct TxTicket{pub peer:IpAddr,pub clock:u64,epoch:u64}
#[derive(Clone,Copy)]pub(super) struct Ticket{source:ClockSource,sequence:u16,kind:u8,epoch:u64,clock:u64}
pub(super) struct Reply{pub event:Option<Vec<u8>>,pub general:Vec<u8>,pub ticket:Ticket}
struct Peer{source:ClockSource,last:[Option<u16>;2],samples:[Option<Instant>;3],quorum:Option<Instant>,seen:u32,answered:u32}
#[derive(Clone,Copy,Debug,Default)]pub struct ProbeObservation{pub advertised:bool,pub seen:u32,pub answered:u32,pub fresh:u8,pub settled:bool,pub qualified:bool}
#[derive(Default)]pub(super) struct SenderRecords{allowed:HashSet<IpAddr>,advertised:HashMap<IpAddr,Advertisement>,peers:HashMap<IpAddr,Peer>,epoch:u64}
impl SenderRecords{
 pub fn new(peers:&[IpAddr])->Self{Self{allowed:peers.iter().copied().collect(),..Self::default()}}
 pub fn advertise(&mut self,peer:IpAddr,clock:u64,now:Instant)->bool{if !self.allowed.contains(&peer)||clock==0{return false;}self.epoch=self.epoch.wrapping_add(1);self.advertised.insert(peer,Advertisement{clock,epoch:self.epoch,at:now,active:false,announced:false});self.peers.remove(&peer);true}
 // Only a fully successful actual own-GM TX cycle can activate proof. SETUP
 // alone arms the identity; link probes remain answerable in every role.
 pub fn start_transmission(&self,peer:IpAddr,clock:u64)->Option<TxTicket>{self.advertised.get(&peer).filter(|ad|ad.clock==clock).map(|ad|TxTicket{peer,clock,epoch:ad.epoch})}
 pub fn transmitted(&mut self,ticket:TxTicket,announce_sent:bool,cycle_ok:bool,now:Instant){
  let peer=ticket.peer;let clock=ticket.clock;let Some(ad)=self.advertised.get_mut(&peer)else{return;};if ad.epoch!=ticket.epoch||ad.clock!=clock||now<ad.at{return;}if !cycle_ok{self.suspend(peer);return;}ad.announced|=announce_sent;if !ad.announced{return;}if !ad.active{self.epoch=self.epoch.wrapping_add(1);ad.epoch=self.epoch;ad.active=true;ad.at=now;self.peers.remove(&peer);}
 }
 pub fn suspend(&mut self,peer:IpAddr){if let Some(ad)=self.advertised.get_mut(&peer){self.epoch=self.epoch.wrapping_add(1);ad.epoch=self.epoch;ad.active=false;ad.announced=false;}self.peers.remove(&peer);}
 pub fn invalidate(&mut self,peer:IpAddr,now:Instant){if let Some(ad)=self.advertised.get(&peer).copied(){self.advertise(peer,ad.clock,now);}else{self.peers.remove(&peer);}}
 pub fn reply(&mut self,peer:IpAddr,packet:&[u8],clock:u64,received:u64,sent:u64,now:Instant)->Option<Reply>{
  if !self.allowed.contains(&peer)||clock==0{return None;}let source=ClockSource::packet(peer,packet)?;let kind=packet[0]&15;
  if source.transport!=1||source.domain!=0||packet[1]!=2||source.port_identity[..8]==clock.to_be_bytes()||!matches!((kind,packet.len()),(1,44)|(2,54)){return None;}
  let sequence=u16::from_be_bytes([packet[30],packet[31]]);let advertisement=self.advertised.get(&peer).copied();let epoch=advertisement.filter(|ad|ad.clock==clock&&ad.active&&now>=ad.at).map(|ad|ad.epoch).unwrap_or(0);
  if epoch!=0{let entry=self.peers.entry(peer).or_insert(Peer{source,last:[None;2],samples:[None;3],quorum:None,seen:0,answered:0});if entry.source!=source{*entry=Peer{source,last:[None;2],samples:[None;3],quorum:None,seen:0,answered:0};}entry.seen=entry.seen.saturating_add(1);}
  let mut general=vec![0;54];let mut event=None;
  if kind==1{general[..34].copy_from_slice(&header(MSG_DELAY_RESP,54,0, &clock.to_be_bytes(),sequence,3));write_ptp_timestamp(&mut general[34..44],received);general[44..54].copy_from_slice(&packet[20..30]);}
  else{let mut response=vec![0;54];response[..34].copy_from_slice(&header(3,54,0x0200,&clock.to_be_bytes(),sequence,5));write_ptp_timestamp(&mut response[34..44],received);response[44..54].copy_from_slice(&packet[20..30]);event=Some(response);general[..34].copy_from_slice(&header(10,54,0,&clock.to_be_bytes(),sequence,5));write_ptp_timestamp(&mut general[34..44],sent);general[44..54].copy_from_slice(&packet[20..30]);}
  Some(Reply{event,general,ticket:Ticket{source,sequence,kind,epoch,clock}})
 }
 pub fn answered(&mut self,ticket:Ticket,now:Instant){
  let Some(ad)=self.advertised.get(&ticket.source.peer)else{return;};if ticket.epoch==0||!ad.active||ad.epoch!=ticket.epoch||ad.clock!=ticket.clock||now<ad.at{return;}
  let Some(peer)=self.peers.get_mut(&ticket.source.peer)else{return;};if peer.source!=ticket.source{return;}
  let slot=usize::from(ticket.kind==2);if peer.last[slot].is_some_and(|last|ticket.sequence.wrapping_sub(last)==0||ticket.sequence.wrapping_sub(last)>32767){return;}
  if peer.samples[2].is_none_or(|last|now.saturating_duration_since(last)>=FRESH){peer.samples=[None;3];peer.quorum=None;}
  peer.last[slot]=Some(ticket.sequence);peer.samples=[peer.samples[1],peer.samples[2],Some(now)];peer.answered=peer.answered.saturating_add(1);if peer.quorum.is_none()&&peer.samples[0].is_some(){peer.quorum=Some(now);}
 }
 pub fn observation(&self,peer:IpAddr,now:Instant)->ProbeObservation{
  let advertised=self.advertised.contains_key(&peer);let Some(record)=self.peers.get(&peer)else{return ProbeObservation{advertised,..Default::default()};};let fresh=record.samples.iter().filter(|sample|sample.is_some_and(|at|now.saturating_duration_since(at)<FRESH)).count()as u8;let settled=record.quorum.is_some_and(|at|now.saturating_duration_since(at)>=SETTLE);
  ProbeObservation{advertised,seen:record.seen,answered:record.answered,fresh,settled,qualified:self.advertised.get(&peer).is_some_and(|ad|ad.active)&&fresh==3&&settled}
 }
}
#[cfg(test)]mod tests{
 use super::*;
 fn transmit(records:&mut SenderRecords,peer:IpAddr,clock:u64,announce:bool,ok:bool,now:Instant){let ticket=records.start_transmission(peer,clock).unwrap();records.transmitted(ticket,announce,ok,now);}
 fn request(sequence:u16,kind:u8)->Vec<u8>{let length=if kind==1{44}else{54};let mut packet=vec![0;length];packet[..34].copy_from_slice(&header(kind,length as u16,0,&[7;8],sequence,5));packet}
 #[test]fn roomflow_sender_probes_require_post_advertisement_unique_successful_responses_and_settle(){let peer="192.0.2.1".parse().unwrap();let now=Instant::now();let mut records=SenderRecords::new(&[peer]);let early=records.reply(peer,&request(1,1),2,10,11,now).unwrap();records.advertise(peer,2,now);transmit(&mut records,peer,2,true,true,now);records.answered(early.ticket,now);assert!(!records.observation(peer,now).qualified);for n in 1..=3{let at=now+Duration::from_millis(n*100);let reply=records.reply(peer,&request(n as u16,1),2,10,11,at).unwrap();assert_eq!(&reply.general[44..54],&request(n as u16,1)[20..30]);records.answered(reply.ticket,at);records.answered(reply.ticket,at);}assert_eq!(records.observation(peer,now+Duration::from_millis(350)).fresh,3);assert!(!records.observation(peer,now+Duration::from_millis(350)).qualified);assert!(records.observation(peer,now+Duration::from_millis(600)).qualified);assert!(!records.observation(peer,now+Duration::from_secs(6)).qualified);records.advertise(peer,2,now+Duration::from_secs(7));assert_eq!(records.observation(peer,now+Duration::from_secs(7)).answered,0);}
 #[test]fn roomflow_sender_probes_reject_wrong_peer_domain_profile_length_source_and_preserve_pdelay_fields(){let peer="192.0.2.1".parse().unwrap();let now=Instant::now();let mut records=SenderRecords::new(&[peer]);records.advertise(peer,2,now);transmit(&mut records,peer,2,true,true,now);for which in 0..5{let mut packet=request(1,1);let mut ip=peer;match which{0=>ip="192.0.2.2".parse().unwrap(),1=>packet[4]=1,2=>packet[0]&=15,3=>packet[2..4].copy_from_slice(&43u16.to_be_bytes()),_=>packet[20..28].copy_from_slice(&2u64.to_be_bytes())};assert!(records.reply(ip,&packet,2,10,11,now).is_none());}let reply=records.reply(peer,&request(1,2),2,10,11,now).unwrap();assert_eq!(reply.event.as_ref().unwrap()[0],0x13);assert_eq!(reply.general[0],0x1A);assert_eq!(&reply.general[44..54],&request(1,2)[20..30]);assert_eq!(records.observation(peer,now).answered,0);}
 #[test]fn roomflow_sender_binding_changes_invalidate_inflight_tickets_and_never_infer_other_peer(){let a="192.0.2.1".parse().unwrap();let b="192.0.2.2".parse().unwrap();let now=Instant::now();let mut r=SenderRecords::new(&[a,b]);r.advertise(a,2,now);transmit(&mut r,a,2,true,true,now);r.advertise(b,2,now);transmit(&mut r,b,2,true,true,now);let pending=r.reply(a,&request(1,1),2,0,0,now).unwrap();r.invalidate(a,now);r.answered(pending.ticket,now);assert_eq!(r.observation(a,now).answered,0);transmit(&mut r,a,2,true,true,now);for n in 1..=3{let reply=r.reply(a,&request(n,1),2,0,0,now).unwrap();r.answered(reply.ticket,now);}assert!(r.observation(a,now+SETTLE).qualified);assert!(!r.observation(b,now+SETTLE).qualified);let mut changed=request(4,1);changed[20]=8;let reply=r.reply(a,&changed,2,0,0,now+SETTLE).unwrap();r.answered(reply.ticket,now+SETTLE);assert_eq!(r.observation(a,now+SETTLE).fresh,1);assert!(!r.observation(a,now+SETTLE).qualified);}

 #[test]fn roomflow_failed_tx_revokes_qualified_epoch_and_late_answers_require_new_announcement(){let peer="192.0.2.1".parse().unwrap();let now=Instant::now();let mut r=SenderRecords::new(&[peer]);r.advertise(peer,2,now);transmit(&mut r,peer,2,true,true,now);for seq in 1..=3{let reply=r.reply(peer,&request(seq,1),2,0,0,now).unwrap();r.answered(reply.ticket,now);}assert!(r.observation(peer,now+SETTLE).qualified);let old=r.reply(peer,&request(4,1),2,0,0,now).unwrap();transmit(&mut r,peer,2,false,false,now);r.answered(old.ticket,now);assert!(!r.observation(peer,now+SETTLE).qualified);transmit(&mut r,peer,2,false,true,now);for seq in 5..=7{let reply=r.reply(peer,&request(seq,1),2,0,0,now).unwrap();r.answered(reply.ticket,now);}assert_eq!(r.observation(peer,now+SETTLE).answered,0);transmit(&mut r,peer,2,true,true,now);r.answered(old.ticket,now);assert_eq!(r.observation(peer,now+SETTLE).answered,0);}

}
