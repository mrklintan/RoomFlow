// Pure boundary substitution. Includes the ACTUAL probe, pump and accounting code.
// No Windows/MF/COM/Job/pipe/process APIs are linked by this harness.
#![allow(dead_code)]
use std::{cell::RefCell,sync::atomic::{AtomicBool,Ordering}};
#[derive(Default)]struct State { sessions:usize,shutdowns:usize,alive:usize,failed:Option<usize>,shutdown_failed:bool }
thread_local! {static STATE:RefCell<State>=RefCell::new(State::default());}
mod encoded {
 #[derive(Debug)]pub struct AacEncoderError(pub String,pub Option<i32>);
 pub fn fail(s:impl Into<String>)->AacEncoderError{AacEncoderError(s.into(),None)}
 pub fn sample_time_100ns(n:u64)->Result<i64,AacEncoderError>{Ok((n as u128*10_000_000/44100)as i64)}
 pub struct Unit{pub payload:Vec<u8>}
}
mod protocol {pub const MAX_INPUT:usize=491520;}
#[path="../src/accounting.rs"]mod accounting;
#[path="../src/pump.rs"]mod pump;
mod mf_native {
 use super::*;use encoded::{AacEncoderError,Unit};
 pub struct MfSession{index:usize}
 impl MfSession {
  pub fn new()->Result<Self,AacEncoderError>{Ok(Self{index:STATE.with(|s|{let mut s=s.borrow_mut();let n=s.sessions;s.sessions+=1;n})})}
  pub fn shutdown(&mut self)->Result<(),i32>{STATE.with(|s|{let mut s=s.borrow_mut();assert_eq!(s.alive,0,"native objects must drop before shutdown");s.shutdowns+=1;if s.shutdown_failed&&s.failed==Some(self.index){Err(-2147467259)}else{Ok(())}})}
 }
 pub struct Native{pub timeline:accounting::Timeline,index:usize}
 impl Native {
  pub fn new(s:&MfSession)->Result<Self,AacEncoderError>{STATE.with(|s|s.borrow_mut().alive+=1);Ok(Self{timeline:Default::default(),index:s.index})}
  pub fn encode(&mut self,pcm:&[i16],_:u64,_:&AtomicBool)->Result<Vec<Unit>,AacEncoderError>{self.timeline.frames+=1024;self.timeline.first=Some(0);self.timeline.end=encoded::sample_time_100ns(self.timeline.frames)?;Ok(vec![Unit{payload:pcm.iter().flat_map(|v|v.to_le_bytes()).collect()}])}
  pub fn drain_units(&mut self,_:&AtomicBool)->Result<Vec<Unit>,AacEncoderError>{Ok(vec![])}
  pub fn decoder(&self)->Result<Decoder,AacEncoderError>{STATE.with(|s|s.borrow_mut().alive+=1);Ok(Decoder{timeline:Default::default(),index:self.index})}
 }
 impl Drop for Native{fn drop(&mut self){STATE.with(|s|s.borrow_mut().alive-=1);}}
 pub struct Decoder{pub timeline:accounting::Timeline,index:usize}
 impl Decoder {
  pub fn submit(&mut self,u:&Unit,out:&mut Vec<u8>,_:&AtomicBool)->Result<(),AacEncoderError>{
   if STATE.with(|s|s.borrow().failed==Some(self.index)){out.resize(out.len()+u.payload.len(),0);}else{out.extend_from_slice(&u.payload);}
   self.timeline.frames+=1024;self.timeline.first=Some(0);self.timeline.end=encoded::sample_time_100ns(self.timeline.frames)?;Ok(())
  }
  pub fn finish(&mut self,_:&mut Vec<u8>,_:&AtomicBool)->Result<(),AacEncoderError>{Ok(())}
 }
 impl Drop for Decoder{fn drop(&mut self){STATE.with(|s|s.borrow_mut().alive-=1);}}
}
#[path="../src/probe.rs"]mod probe;
fn input()->Vec<u8>{let mut x=12345u32;let mut p=Vec::new();for _ in 0..4096*4{ x^=x<<13;x^=x>>17;x^=x<<5;p.extend_from_slice(&((x%12001)as i16-6000).to_le_bytes());}p}
#[test]fn actual_probe_numerical_failure_at_each_cycle_stops_before_another_session_and_retains_metrics(){
 for cycle in 0..3 {for shutdown_failed in [false,true]{
  STATE.with(|s|*s.borrow_mut()=State{failed:Some(cycle),shutdown_failed,..Default::default()});
  let error=match probe::run(&input(),&AtomicBool::new(false)){Err(e)=>e,Ok(_)=>panic!("numerical failure accepted")};
  STATE.with(|s|{let s=s.borrow();assert_eq!(s.sessions,cycle+1);assert_eq!(s.shutdowns,cycle+1);assert_eq!(s.alive,0);});
  assert_eq!(error.stage,"Metrics");assert_eq!(error.cycle,cycle);assert_eq!(error.hresult,None);
  assert_eq!(error.shutdown_hresult,if shutdown_failed{Some(-2147467259)}else{None});
  let raw=error.failed_metrics.as_ref().unwrap();assert!(raw.contains(&format!("\"cycle\":{cycle}")));assert!(raw.contains("\"leftCorrelation\":0.00000000000000000"));assert!(raw.contains("\"candidateCriteriaPassed\":false"));
  let report=String::from_utf8(error.report()).unwrap();assert!(report.len()<4096);assert!(report.contains("\"failedCycleMetrics\":{"));assert!(report.contains("\"codecSucceeded\":false"));
 }}
}
#[test]fn actual_probe_success_creates_and_checks_exactly_three_sessions(){
 STATE.with(|s|*s.borrow_mut()=State::default());
 let result=probe::run(&input(),&AtomicBool::new(false)).unwrap_or_else(|_|panic!("pure identity codec failed"));
 let raw=String::from_utf8(result).unwrap();assert_eq!(raw.matches("\"candidateCriteriaPassed\":true").count(),3);
 STATE.with(|s|{let s=s.borrow();assert_eq!(s.sessions,3);assert_eq!(s.shutdowns,3);assert_eq!(s.alive,0);});
 assert!(!AtomicBool::new(false).load(Ordering::Relaxed));
}
