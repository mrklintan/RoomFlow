//! Per-selected-peer socket facts. These cumulative counters never qualify a
//! timeline, survive readiness epoch invalidation, and contain no wire identity.
use std::{collections::HashMap,net::IpAddr};
#[derive(Clone,Copy,Debug,Default)]
pub struct PacketObservation {
 pub tx_cycles:u32,pub tx_failed_cycles:u32,pub tx_announces:u32,
 pub rx_event:u32,pub rx_general:u32,pub rx_envelope_rejected:u32,pub rx_ignored:u32,
 pub probe_requests:u32,pub probe_rejected:u32,pub probe_responses:u32,
}
#[derive(Default)]pub(super) struct PacketRecords(HashMap<IpAddr,PacketObservation>);
impl PacketRecords {
 pub fn new(peers:&[IpAddr])->Self{Self(peers.iter().map(|peer|(*peer,PacketObservation::default())).collect())}
 pub fn observation(&self,peer:IpAddr)->PacketObservation{self.0.get(&peer).copied().unwrap_or_default()}
 pub fn received(&mut self,peer:IpAddr,event:bool,packet:&[u8]){
  let Some(p)=self.0.get_mut(&peer)else{return;};
  if event{p.rx_event=p.rx_event.saturating_add(1);}else{p.rx_general=p.rx_general.saturating_add(1);}
  // An envelope rejection does not describe later source/domain/sequence or
  // readiness policy rejection. Raw receive counts include every datagram.
  if super::ClockSource::packet(peer,packet).is_none(){p.rx_envelope_rejected=p.rx_envelope_rejected.saturating_add(1);return;}
  let kind=packet[0]&15;
  if !(if event{matches!(kind,0|1|2)}else{matches!(kind,8|11)}){p.rx_ignored=p.rx_ignored.saturating_add(1);}
 }
 pub fn probe_request(&mut self,peer:IpAddr){if let Some(p)=self.0.get_mut(&peer){p.probe_requests=p.probe_requests.saturating_add(1);}}
 pub fn probe_result(&mut self,peer:IpAddr,accepted:bool,sent:bool){if let Some(p)=self.0.get_mut(&peer){if !accepted{p.probe_rejected=p.probe_rejected.saturating_add(1);}if sent{p.probe_responses=p.probe_responses.saturating_add(1);}}}
 // A successful send_to means OS submission only, never arrival or lock.
 pub fn transmitted(&mut self,peer:IpAddr,announce:bool,ok:bool){if let Some(p)=self.0.get_mut(&peer){p.tx_cycles=p.tx_cycles.saturating_add(1);if !ok{p.tx_failed_cycles=p.tx_failed_cycles.saturating_add(1);}if announce{p.tx_announces=p.tx_announces.saturating_add(1);}}}
}
#[cfg(test)]mod tests {
 use super::*;
 #[test]fn roomflow_packet_observation_is_selected_peer_only_cumulative_and_never_readiness(){
  let a:IpAddr="192.0.2.1".parse().unwrap();let b:IpAddr="192.0.2.2".parse().unwrap();let other:IpAddr="192.0.2.3".parse().unwrap();
  let mut r=PacketRecords::new(&[a,b]);r.received(a,true,&[0]);r.received(other,true,&[0]);r.transmitted(a,true,true);r.transmitted(a,false,false);
  let request=super::super::header(2,54,0,&[7;8],1,5);let mut packet=vec![0;54];packet[..34].copy_from_slice(&request);r.received(a,true,&packet);r.probe_request(a);r.probe_result(a,true,true);r.probe_request(a);r.probe_result(a,false,false);
  packet[0]=0x19;r.received(a,false,&packet);let p=r.observation(a);assert_eq!((p.rx_event,p.rx_general,p.rx_envelope_rejected,p.rx_ignored),(2,1,1,1));assert_eq!((p.tx_cycles,p.tx_failed_cycles,p.tx_announces),(2,1,1));assert_eq!((p.probe_requests,p.probe_rejected,p.probe_responses),(2,1,1));assert_eq!(r.observation(b).rx_event,0);assert_eq!(r.observation(other).rx_event,0);
  let mut proof=super::super::sender_readiness::SenderRecords::new(&[a]);let now=std::time::Instant::now();proof.advertise(a,1,now);proof.suspend(a);assert!(!proof.observation(a,now).qualified);assert_eq!(r.observation(a).probe_responses,1);
 }
 #[test]fn roomflow_packet_observation_saturates(){let a:IpAddr="192.0.2.1".parse().unwrap();let mut r=PacketRecords::new(&[a]);r.0.get_mut(&a).unwrap().tx_cycles=u32::MAX;r.transmitted(a,true,true);assert_eq!(r.observation(a).tx_cycles,u32::MAX);}
}
