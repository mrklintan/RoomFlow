// SPDX-License-Identifier: GPL-3.0-only
use std::sync::atomic::{AtomicBool,Ordering};
use crate::{mf_native::Native,encoded::AacEncoderError};
pub struct ProbeFailure { pub stage: &'static str, pub hresult: Option<i32> }
impl ProbeFailure { fn at(stage:&'static str,e:AacEncoderError)->Self{Self{stage,hresult:e.1}} fn local(stage:&'static str)->Self{Self{stage,hresult:None}} }

pub fn run(input:&[u8],cancel:&AtomicBool)->Result<Vec<u8>,ProbeFailure>{
 if input.is_empty() || input.len()>crate::protocol::MAX_INPUT || input.len()%4096!=0 || cancel.load(Ordering::Acquire){return Err(ProbeFailure::local("Input"));}
 let mut encoder=Native::new().map_err(|e|ProbeFailure::at("EncoderInit",e))?;let mut units=Vec::new();let mut total=0usize;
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
 let start=if lag<0{(-lag) as usize}else{0};let end=(input.len()/4).min((output.len()/4).saturating_sub(lag.max(0) as usize));
 if end.saturating_sub(start)<1024.max((input.len()/4).min(output.len()/4)/2){return 0.0;}
 let (mut xy,mut xx,mut yy)=(0.0,0.0,0.0);
 for i in (start..end).step_by(step){let j=(i as i64+lag as i64) as usize;if j>=output.len()/4{continue;}let read=|v:&[u8],p:usize|i16::from_le_bytes([v[p],v[p+1]]) as f64;
  let x=read(input,i*4+a*2);let y=read(output,j*4+b*2);xy+=x*y;xx+=x*x;yy+=y*y;}
 if xx<=0.0 || yy<=0.0{0.0}else{xy/(xx*yy).sqrt()}
}
pub fn alignment(input:&[u8],output:&[u8],a:usize,b:usize)->(f64,i32){
 let (mut best,mut lag)=(-1.0,0);
 for d in -8192..=8192{let c=correlation(input,output,a,b,d,64);if c>best{best=c;lag=d;}}
 // Recompute scores at the denser resolution; never retain an optimistic coarse score.
 let center=lag;best=-1.0;for d in center-15..=center+15{if !(-8192..=8192).contains(&d){continue;}let c=correlation(input,output,a,b,d,4);if c>best{best=c;lag=d;}}
 (best.max(0.0),lag)
}
#[cfg(test)]mod tests{use super::*;
 #[test]fn typed_hresult_survives_without_becoming_cleanup_error(){let e=ProbeFailure::at("Decode",AacEncoderError("not exported".into(),Some(-1072875852)));assert_eq!(e.stage,"Decode");assert_eq!(e.hresult,Some(-1072875852));assert_eq!(ProbeFailure::local("Input").hresult,None);}
 #[test]fn pure_alignment_measures_offset_and_channel_order(){let mut p=vec![0u8;8192*4];let mut x=12345u32;for b in p.chunks_mut(2){x^=x<<13;x^=x>>17;x^=x<<5;b.copy_from_slice(&(x as i16).to_le_bytes());}let mut shifted=vec![0;37*4];shifted.extend_from_slice(&p);let(c,lag)=alignment(&p,&shifted,0,0);assert!(c>0.99);assert_eq!(lag,37);let(cross,_)=alignment(&p,&shifted,0,1);assert!(cross<0.20);}
}
