// SPDX-License-Identifier: GPL-3.0-only
use std::io::{self, Read, Write};
pub const PACKET: usize = 192;
pub const MAX_PAYLOAD: usize = 15 * 4096;
pub const MAX_INPUT: usize = 8 * MAX_PAYLOAD;
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Packet(pub [u8; PACKET]);
pub fn invalid() -> io::Error { io::Error::new(io::ErrorKind::InvalidData, "Offline MF protocol rejected") }
pub fn u32_at(b: &[u8], p: usize) -> u32 { u32::from_le_bytes(b[p..p+4].try_into().unwrap()) }
pub fn i64_at(b: &[u8], p: usize) -> i64 { i64::from_le_bytes(b[p..p+8].try_into().unwrap()) }
pub fn u64_at(b: &[u8], p: usize) -> u64 { u64::from_le_bytes(b[p..p+8].try_into().unwrap()) }
impl Packet {
    pub fn parse(bytes: &[u8], bootstrap: bool) -> io::Result<Self> {
        if bytes.len()!=PACKET { return Err(invalid()); }
        let p=Self(bytes.try_into().unwrap()); let b=&p.0;
        if &b[..8]!=b"RFMF0001" || u32_at(b,12)!=1 ||
            (bootstrap && (p.kind()!=0 || u32_at(b,16)!=0 || i64_at(b,20)!=0)) ||
            (!bootstrap && (!(1..=6).contains(&p.kind()) || u32_at(b,16)==0 || i64_at(b,20)<=0)) ||
            u32_at(b,28)==0 || i64_at(b,32)<=0 || b[40..56].iter().all(|x|*x==0) || b[56..88].iter().all(|x|*x==0) ||
            i64_at(b,172)<=0 || i64_at(b,180)<=0 || u32_at(b,188)==0 || u32_at(b,188) as usize>MAX_INPUT || u32_at(b,188)%4096!=0 { return Err(invalid()); }
        Ok(p)
    }
    pub fn kind(&self)->u32 {u32_at(&self.0,8)}
    pub fn message(&self,kind:u32)->Self {let mut p=self.clone();p.0[8..12].copy_from_slice(&kind.to_le_bytes());p}
    pub fn child(mut self,pid:u32,created:i64)->io::Result<Self>{self.0[16..20].copy_from_slice(&pid.to_le_bytes());self.0[20..28].copy_from_slice(&created.to_le_bytes());Self::parse(&self.message(1).0,false)}
    pub fn matches(&self,other:&Self)->bool {self.0[..8]==other.0[..8] && self.0[12..]==other.0[12..]}
    pub fn current(&self,now:i64)->bool {now>0 && now<i64_at(&self.0,172)}
    pub fn read(r:&mut impl Read)->io::Result<Self>{let mut b=[0;PACKET];r.read_exact(&mut b)?;Self::parse(&b,false)}
    pub fn write(&self,w:&mut impl Write)->io::Result<()>{w.write_all(&self.0)?;w.flush()}
}
pub struct Admission { expected:Packet, state:u8 }
impl Admission {
    pub fn new(expected:Packet)->Self{Self{expected,state:0}}
    pub fn permit(&mut self,p:&Packet,now:i64)->io::Result<()>{
        if self.state!=0 || p.kind()!=2 || !self.expected.matches(p) || !p.current(now){self.state=2;return Err(invalid());}
        self.state=1;Ok(())
    }
    pub fn poisoned(&self)->bool{self.state==2}
}
pub struct PcmState { pub bytes:Vec<u8>, next:u64, ended:bool, expected:usize }
impl PcmState {
    pub fn new(expected:usize)->io::Result<Self>{if expected==0 || expected>MAX_INPUT || expected%4096!=0{return Err(invalid());}Ok(Self{bytes:Vec::with_capacity(expected),next:0,ended:false,expected})}
    pub fn accept(&mut self,header:&[u8;24],payload:&[u8])->io::Result<bool>{
        if self.ended || u64_at(header,0)!=self.next || u64_at(header,8)!=self.bytes.len() as u64/4 ||
            u32_at(header,20)!=0xAC440210 || u32_at(header,16) as usize!=payload.len(){self.ended=true;return Err(invalid());}
        if payload.is_empty(){self.ended=true;return if self.bytes.len()==self.expected{Ok(true)}else{Err(invalid())};}
        if self.next>=8 || payload.len()>MAX_PAYLOAD || payload.len()%4096!=0 || self.bytes.len()+payload.len()>self.expected {self.ended=true;return Err(invalid());}
        self.bytes.extend_from_slice(payload);self.next+=1;Ok(false)
    }
}
pub fn from_hex(s:&str)->io::Result<Vec<u8>>{if s.len()%2!=0 || s.len()>PACKET*2{return Err(invalid());}s.as_bytes().chunks(2).map(|c|{let h=|b:u8|match b{b'0'..=b'9'=>Some(b-b'0'),b'A'..=b'F'=>Some(b-b'A'+10),b'a'..=b'f'=>Some(b-b'a'+10),_=>None};Ok(h(c[0]).ok_or_else(invalid)?*16+h(c[1]).ok_or_else(invalid)?)}).collect()}

#[cfg(test)]
mod tests {
 use super::*;
 #[test]fn shared_dotnet_rust_wire_fixture(){let bytes=from_hex(include_str!("../../fixtures/permit.hex").trim()).unwrap();let p=Packet::parse(&bytes,false).unwrap();assert_eq!(p.kind(),2);assert_eq!(u32_at(&p.0,16),10);assert_eq!(i64_at(&p.0,20),100);assert_eq!(&p.0[88..108],&[0xBB;20]);assert!(Admission::new(p.message(1)).permit(&p,100).is_ok());}
 fn good()->Packet{let mut b=[1;PACKET];b[..8].copy_from_slice(b"RFMF0001");for(p,v)in[(8,1u32),(12,1),(16,7),(28,8),(188,4096)]{b[p..p+4].copy_from_slice(&v.to_le_bytes());}for(p,v)in[(20,100i64),(32,90),(172,20000),(180,1000)]{b[p..p+8].copy_from_slice(&v.to_le_bytes());}Packet::parse(&b,false).unwrap()}
 #[test]fn permit_is_single_use_and_bound(){let p=good();let mut a=Admission::new(p.clone());assert!(a.permit(&p.message(2),1).is_ok());assert!(a.permit(&p.message(2),2).is_err());assert!(a.poisoned());for pos in [16,20,28,32,40,56,88,108,140,172,180,188]{let mut foreign=p.message(2);foreign.0[pos]^=1;let mut a=Admission::new(p.clone());assert!(a.permit(&foreign,1).is_err());assert!(a.permit(&p.message(2),1).is_err());}}
 #[test]fn inspect_stale_unknown_and_bootstrap_cannot_permit(){let p=good();for kind in [0,1,3,4,5,6,99]{assert!(Admission::new(p.clone()).permit(&p.message(kind),1).is_err());}assert!(Admission::new(p.clone()).permit(&p.message(2),20000).is_err());assert!(Packet::parse(b"{\"kind\":\"Inspect\"}",false).is_err());let mut bootstrap=p.message(0);bootstrap.0[16..28].fill(0);assert!(Packet::parse(&bootstrap.0,true).is_ok());assert!(Packet::parse(&bootstrap.0,false).is_err());}
 #[test]fn bounded_pcm_sequence_origin_format_and_end(){let mut s=PcmState::new(4096).unwrap();let mut h=[0;24];h[16..20].copy_from_slice(&4096u32.to_le_bytes());h[20..].copy_from_slice(&0xAC440210u32.to_le_bytes());assert!(!s.accept(&h,&[0;4096]).unwrap());assert!(s.accept(&h,&[0;4096]).is_err());let mut end=[0;24];end[20..].copy_from_slice(&0xAC440210u32.to_le_bytes());assert!(PcmState::new(4096).unwrap().accept(&end,&[]).is_err());for p in [0,8,16,20]{let mut bad=h;bad[p]^=1;assert!(PcmState::new(4096).unwrap().accept(&bad,&[0;4096]).is_err());}assert!(PcmState::new(MAX_INPUT+4096).is_err());}
}

// Public channel-specific discriminators are written before Hello/permit/PCM on BOTH pipes.
pub fn send_client_first(control:&mut impl std::io::Write,data:&mut impl std::io::Write)->std::io::Result<()> {
 control.write_all(b"RFMF-C01")?;control.flush()?;
 data.write_all(b"RFMF-D01")?;data.flush()
}
#[cfg(test)]mod client_first_tests {
 #[test]fn both_channels_write_before_any_server_read(){let(mut c,mut d)=(Vec::new(),Vec::new());super::send_client_first(&mut c,&mut d).unwrap();assert_eq!(c,b"RFMF-C01");assert_eq!(d,b"RFMF-D01");}
}
