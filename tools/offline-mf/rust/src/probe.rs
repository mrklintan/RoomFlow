// SPDX-License-Identifier: GPL-3.0-only
use std::sync::atomic::{AtomicBool,Ordering};
use crate::{mf_native::{Native,MfSession},encoded::AacEncoderError};
pub struct ProbeFailure { pub stage: &'static str, pub hresult: Option<i32>, pub shutdown_hresult: Option<i32> }
impl ProbeFailure { fn at(stage:&'static str,e:AacEncoderError)->Self{Self{stage,hresult:e.1,shutdown_hresult:None}} fn local(stage:&'static str)->Self{Self{stage,hresult:None,shutdown_hresult:None}} }

pub fn run(input:&[u8],cancel:&AtomicBool)->Result<Vec<u8>,ProbeFailure>{
 if input.is_empty() || input.len()>crate::protocol::MAX_INPUT || input.len()%4096!=0 || cancel.load(Ordering::Acquire){return Err(ProbeFailure::local("Input"));}
 let mut session=MfSession::new().map_err(|e|ProbeFailure::at("EncoderInit",e))?;
 // run_codec's stack releases decoder, all media objects and encoder before shutdown.
 let result=run_codec(input,cancel,&session);
 complete_after_shutdown(result,||session.shutdown())
}

// Pure seam used by the actual path, including encoder/decoder initialization failures.
fn complete_after_shutdown<T>(primary:Result<T,ProbeFailure>,shutdown:impl FnOnce()->Result<(),i32>)->Result<T,ProbeFailure>{
 let secondary=shutdown().err();
 match (primary,secondary){
  (Ok(value),None)=>Ok(value),
  (Err(mut error),code)=>{error.shutdown_hresult=code;Err(error)},
  (Ok(_),Some(code))=>Err(ProbeFailure{stage:"PlatformShutdown",hresult:None,shutdown_hresult:Some(code)}),
 }
}
fn run_codec(input:&[u8],cancel:&AtomicBool,session:&MfSession)->Result<Vec<u8>,ProbeFailure>{
 let mut encoder=Native::new(session).map_err(|e|ProbeFailure::at("EncoderInit",e))?;let mut units=Vec::new();let mut total=0usize;
 for (i,block) in input.chunks(4096).enumerate(){
  let pcm:Vec<i16>=block.chunks_exact(2).map(|b|i16::from_le_bytes([b[0],b[1]])).collect();
  let next=encoder.encode(&pcm,i as u64*1024,cancel).map_err(|e|ProbeFailure::at("Encode",e))?;
  total+=next.iter().map(|u|u.payload.len()).sum::<usize>();if units.len()+next.len()>128 || total>8*1024*1024{return Err(ProbeFailure::local("EncodedCapacity"));}units.extend(next);
 }
 let tail=encoder.drain_units(cancel).map_err(|e|ProbeFailure::at("EncoderDrain",e))?;total+=tail.iter().map(|u|u.payload.len()).sum::<usize>();units.extend(tail);
 if units.is_empty() || units.len()>128 || total>8*1024*1024{return Err(ProbeFailure::local("EncodedCapacity"));}
 let mut decoded=Vec::new();let mut decoder=encoder.decoder().map_err(|e|ProbeFailure::at("DecoderInit",e))?;
 for unit in &units{decoder.submit(unit,&mut decoded,cancel).map_err(|e|ProbeFailure::at("Decode",e))?;}
 decoder.finish(&mut decoded,cancel).map_err(|e|ProbeFailure::at("DecoderDrain",e))?;
 let (ll,lag_l)=alignment(input,&decoded,0,0);let (rr,lag_r)=alignment(input,&decoded,1,1);
 let (lr,_)=alignment(input,&decoded,0,1);let (rl,_)=alignment(input,&decoded,1,0);
 let input_frames=input.len()/4;let decoded_frames=decoded.len()/4;
 let candidate=ll>=0.80 && rr>=0.80 && ll-lr.abs()>=0.20 && rr-rl.abs()>=0.20 && (lag_l-lag_r).abs()<=1 &&
  decoded_frames+8192>=input_frames && decoded_frames<=input_frames+16384;
 let report=format!("{{\"version\":1,\"mode\":\"OfflineMf\",\"source\":\"{}\",\"codecSucceeded\":true,\"rate\":44100,\"channels\":2,\"bits\":16,\"asc\":\"1210\",\"inputFrames\":{},\"accessUnits\":{},\"encodedBytes\":{},\"decodedFrames\":{},\"leftCorrelation\":{:.8},\"rightCorrelation\":{:.8},\"crossLeft\":{:.8},\"crossRight\":{:.8},\"leftLag\":{},\"rightLag\":{},\"candidateCriteriaPassed\":{},\"audioQualified\":false}}",env!("ROOMFLOW_SOURCE_SHA"),input_frames,units.len(),total,decoded_frames,ll,rr,lr,rl,lag_l,lag_r,candidate);
 Ok(report.into_bytes())
}
fn correlation(input:&[u8],output:&[u8],a:usize,b:usize,lag:i32,step:usize)->f64{
 let input_frames=input.len()/4;let output_frames=output.len()/4;let signed_lag=i64::from(lag);
 // Intersect 0 <= i < input_frames with 0 <= i + lag < output_frames.
 // Keep the subtraction signed: negative lag extends the valid upper INPUT index.
 let start=0_i64.max(-signed_lag);let end=(input_frames as i64).min(output_frames as i64-signed_lag);
 if end-start<1024.max(input_frames.min(output_frames)/2) as i64{return 0.0;}
 let (mut xy,mut xx,mut yy)=(0.0,0.0,0.0);
 for i in (start as usize..end as usize).step_by(step){let j=(i as i64+signed_lag) as usize;let read=|v:&[u8],p:usize|i16::from_le_bytes([v[p],v[p+1]]) as f64;
  let x=read(input,i*4+a*2);let y=read(output,j*4+b*2);xy+=x*y;xx+=x*x;yy+=y*y;}
 if xx<=0.0 || yy<=0.0{0.0}else{xy/(xx*yy).sqrt()}
}
pub fn alignment(input:&[u8],output:&[u8],a:usize,b:usize)->(f64,i32){
 let (mut best,mut lag)=(-1.0,0);
 for d in -8192..=8192{let c=correlation(input,output,a,b,d,64);if c>best{best=c;lag=d;}}
 // Recompute scores over ALL samples; coarse scores are search hints only.
 let center=lag;best=-1.0;for d in center-15..=center+15{if !(-8192..=8192).contains(&d){continue;}let c=correlation(input,output,a,b,d,1);if c>best{best=c;lag=d;}}
 (correlation(input,output,a,b,lag,1),lag)
}
#[cfg(test)]mod tests{use super::*;
 #[test]fn typed_hresult_survives_without_becoming_cleanup_error(){let e=ProbeFailure::at("Decode",AacEncoderError("not exported".into(),Some(-1072875852)));assert_eq!(e.stage,"Decode");assert_eq!(e.hresult,Some(-1072875852));assert_eq!(ProbeFailure::local("Input").hresult,None);}
 #[test]fn pure_alignment_measures_offset_and_channel_order(){let mut p=vec![0u8;8192*4];let mut x=12345u32;for b in p.chunks_mut(2){x^=x<<13;x^=x>>17;x^=x<<5;b.copy_from_slice(&(x as i16).to_le_bytes());}let mut shifted=vec![0;37*4];shifted.extend_from_slice(&p);let(c,lag)=alignment(&p,&shifted,0,0);assert!(c>0.99);assert_eq!(lag,37);let(cross,_)=alignment(&p,&shifted,0,1);assert!(cross<0.20);}
}

#[cfg(test)]mod review_correction_tests {
 use super::*;
 fn input(frames:usize)->Vec<u8>{
  let(mut l,mut r)=(0x13579BDFu32,0x2468ACE1u32);let(mut x,mut y)=(0i32,0i32);let mut p=Vec::with_capacity(frames*4);
  for _ in 0..frames {l^=l<<13;l^=l>>17;l^=l<<5;r^=r<<13;r^=r>>17;r^=r<<5;x=(7*x+if l&1==0{-6000}else{6000})/8;y=(7*y+if r&1==0{-6000}else{6000})/8;p.extend_from_slice(&(x as i16).to_le_bytes());p.extend_from_slice(&(y as i16).to_le_bytes());}p
 }
 fn reference(a:&[u8],b:&[u8],channel:usize,lag:i32)->f64{
  let(mut xy,mut xx,mut yy)=(0.0,0.0,0.0);
  for (i,frame) in a.chunks_exact(4).enumerate(){let j=i as i64+lag as i64;if j<0||j>=b.len() as i64/4{continue;}let k=channel*2;let x=i16::from_le_bytes([frame[k],frame[k+1]]) as f64;let at=j as usize*4+k;let y=i16::from_le_bytes([b[at],b[at+1]]) as f64;xy+=x*y;xx+=x*x;yy+=y*y;}xy/(xx*yy).sqrt()
 }
 #[test]fn reviewer_92160_inverted_frames_cannot_pass_final_scores(){
  let p=input(122880);let mut d=p.clone();let mut changed=0;
  for(i,frame)in d.chunks_exact_mut(4).enumerate(){if i%4!=0{changed+=1;for c in 0..2{let k=c*2;let v=-i16::from_le_bytes([frame[k],frame[k+1]]);frame[k..k+2].copy_from_slice(&v.to_le_bytes());}}}
  assert_eq!(changed,92160);assert!(reference(&p,&d,0,0)< -0.45);assert!(reference(&p,&d,1,0)< -0.45);
  let(ll,l)=alignment(&p,&d,0,0);let(rr,r)=alignment(&p,&d,1,1);let(lr,_)=alignment(&p,&d,0,1);let(rl,_)=alignment(&p,&d,1,0);
  assert!((ll-reference(&p,&d,0,l)).abs()<1e-12);assert!((rr-reference(&p,&d,1,r)).abs()<1e-12);
  // Cross-channel final results also agree with all-sample signed correlation.
  for(a,b)in [(0,1),(1,0)]{let(score,lag)=alignment(&p,&d,a,b);let mut routed=p.clone();for f in routed.chunks_exact_mut(4){f.swap(0,2);f.swap(1,3);}assert!((score-reference(&routed,&d,b,lag)).abs()<1e-12);}
  assert!(!(ll>=0.8&&rr>=0.8&&ll-lr.abs()>=0.2&&rr-rl.abs()>=0.2&&(l-r).abs()<=1));
  println!("reviewer counterexample: corrupted=92160/122880 left={ll} right={rr} cross_left={lr} cross_right={rl} lags={l}/{r}; rejected");
 }
 #[test]fn all_periodic_corruption_phases_are_rejected(){
  let p=input(16384);
  for phase in 0..4{let mut d=p.clone();for(i,f)in d.chunks_exact_mut(4).enumerate(){if i%4!=phase{for c in 0..2{let k=2*c;let v=-i16::from_le_bytes([f[k],f[k+1]]);f[k..k+2].copy_from_slice(&v.to_le_bytes());}}}for c in 0..2{let(score,lag)=alignment(&p,&d,c,c);assert!(score<0.8);assert!((score-reference(&p,&d,c,lag)).abs()<1e-12);}}
 }
 #[test]fn identity_and_positive_negative_offset_controls_keep_thresholds(){
  let p=input(16384);for offset in [-37,0,37]{let d=if offset<0{p[(-offset)as usize*4..].to_vec()}else{let mut d=vec![0;offset as usize*4];d.extend_from_slice(&p);d};for c in 0..2{let(score,lag)=alignment(&p,&d,c,c);assert!(score>0.999999);assert_eq!(lag,offset);}}
 }
 #[test]fn shutdown_seam_rejects_success_and_preserves_both_failures(){
  for primary in [None,Some("EncoderInit"),Some("Decode")]{for secondary in [None,Some(-2147467259)]{
   let mut calls=0;let result=complete_after_shutdown(primary.map_or(Ok(7),|stage|Err(ProbeFailure{stage,hresult:Some(-1072875852),shutdown_hresult:None})),||{calls+=1;secondary.map_or(Ok(()),Err)});
   assert_eq!(calls,1);match(primary,secondary,result){(None,None,Ok(7))=>{},(p,s,Err(e))=>{assert_eq!(e.stage,p.unwrap_or("PlatformShutdown"));assert_eq!(e.hresult,p.map(|_|-1072875852));assert_eq!(e.shutdown_hresult,s);},_=>panic!("shutdown outcome lost")}
  }}
 }
}

#[cfg(test)]
#[path = "overlap_tests.rs"]
mod overlap_tests;
