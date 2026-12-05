//! Bounded local negotiation evidence. Never copies arbitrary response dictionaries.
use std::{path::PathBuf,sync::{Arc,Mutex},io::Write};
use plist::{Value,Dictionary};
#[derive(Clone)]
pub struct SetupInvestigation { inner:Arc<Mutex<(PathBuf,usize,usize)>> }
impl SetupInvestigation {
 pub fn new(directory:PathBuf)->Self{Self{inner:Arc::new(Mutex::new((directory,0,0)))}}
 pub fn capture(&self,logical:u32,member:u32,stage:&str,request:Option<&Value>,raw:Option<&[u8]>) {
  // Evidence failure cannot fail negotiation or retain a protocol resource.
  let Ok(mut state)=self.inner.lock() else{return};
  if state.1>=128{return;}
  let mut record=Dictionary::new();
  record.insert("logicalOrdinal".into(),logical.into());record.insert("memberOrdinal".into(),member.into());
  record.insert("captureLimits".into(),"128 events; 32768 bytes/event; 16 array entries; 256 characters/string; depth5; 48 observed keys".into());
  record.insert("stage".into(),stage.into());record.insert("responseReceived".into(),raw.is_some().into());
  if let Some(request)=request{record.insert("advertisedRequest".into(),subset(request,0));}
  if let Some(raw)=raw {
   if let Some(status)=crate::connection::status_code(raw){record.insert("httpStatus".into(),(status as u64).into());}
   if let Some(end)=raw.windows(4).position(|bytes|bytes==b"\r\n\r\n") {if let Ok(header)=crate::http_auth::parse_control_header(&raw[..end+4]){record.insert("responseProtocol".into(),(header.facts.protocol as u64).into());record.insert("responseFraming".into(),(header.facts.framing as u64).into());record.insert("responseCSeqPresent".into(),header.facts.cseq_present.into());}}
   let body=crate::connection::extract_body(raw);
   record.insert("responseBodyBytes".into(),(body.len() as u64).into());
   match plist::from_bytes::<Value>(body){Ok(value)=>{record.insert("responseSubset".into(),subset(&value,0));},Err(_)=>{record.insert("responsePlistDecoded".into(),false.into());}}
  }
  let mut bytes=Vec::new();if plist::to_writer_xml(&mut bytes,&Value::Dictionary(record.clone())).is_err(){return;}
  if bytes.len()>32768{record.remove("advertisedRequest");record.remove("responseSubset");record.insert("subsetsOmittedForSizeLimit".into(),true.into());bytes.clear();if plist::to_writer_xml(&mut bytes,&Value::Dictionary(record)).is_err(){return;}}
  state.1+=1;let path=state.0.join(format!("{:03}-{}-{}-{}.plist",state.1,logical,member,stage));
  if let Ok(mut file)=std::fs::OpenOptions::new().write(true).create_new(true).open(path){if file.write_all(&bytes).is_ok(){state.2+=bytes.len();}}
 }
}
fn subset(value:&Value,depth:usize)->Value {
 if depth>5{return "depth-limit".into();}
 match value {
  Value::Dictionary(values)=>{let mut result=Dictionary::new();let keys:Vec<Value>=values.keys().take(48).map(|key|Value::String(key.chars().take(80).collect())).collect();result.insert("observedKeys".into(),Value::Array(keys));result.insert("keysTruncated".into(),(values.len()>48).into());
   for key in ["timingProtocol","timingPort","eventPort","timingPeerInfo","timingPeerList","ID","Addresses","ClockID","clockID","clockId","DeviceType","SupportsClockPortMatchingOverride","groupContainsGroupLeader","streams","type","dataPort","controlPort","audioBufferSize","audioFormat","ct","sr","spf","isMedia","usingScreen","supportsDynamicStreamID","status","latencyMin","latencyMax"]{if let Some(value)=values.get(key){result.insert(key.into(),subset(value,depth+1));}}Value::Dictionary(result)},
  Value::Array(values)=>{let mut result:Vec<Value>=values.iter().take(16).map(|value|subset(value,depth+1)).collect();if values.len()>16{result.push("array-truncated".into());}Value::Array(result)},
  Value::String(value) if value.chars().count()>256=>{let mut result=Dictionary::new();result.insert("truncatedStringPrefix".into(),Value::String(value.chars().take(256).collect()));result.insert("stringTruncated".into(),true.into());Value::Dictionary(result)},
  Value::String(_)=>value.clone(),
  Value::Integer(_)|Value::Boolean(_)|Value::Real(_)=>value.clone(),
  _=>"unsupported-value-type".into()
 }
}
#[cfg(test)] mod tests{
 use super::*;
 #[test]fn roomflow_setup_subset_keeps_peer_contract_excludes_keys_and_bounds(){let value:Value=plist::from_bytes(br#"<?xml version="1.0"?><plist version="1.0"><dict><key>timingProtocol</key><string>PTP</string><key>timingPeerInfo</key><dict><key>ID</key><string>peer-clock</string><key>Addresses</key><array><string>192.0.2.1</string></array><key>ClockID</key><integer>42</integer><key>shk</key><data>AQID</data></dict><key>sessionKey</key><string>SECRET</string></dict></plist>"#).unwrap();let mut bytes=Vec::new();plist::to_writer_xml(&mut bytes,&subset(&value,0)).unwrap();let xml=String::from_utf8(bytes).unwrap();assert!(xml.contains("192.0.2.1")&&xml.contains("peer-clock")&&xml.contains("42"));assert!(!xml.contains("SECRET")&&!xml.contains("AQID"));let long=Value::Array(vec![Value::String("x".repeat(1000));50]);let Value::Array(items)=subset(&long,0)else{panic!()};assert_eq!(items.len(),17);assert_eq!(items[0].as_dictionary().unwrap()["truncatedStringPrefix"].as_string().unwrap().len(),256);}
 #[test]fn roomflow_setup_actual_writer_retains_status_early_failure_and_bounds(){let directory=std::env::temp_dir().join(format!("roomflow-setup-{}-{}",std::process::id(),std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_nanos()));std::fs::create_dir(&directory).unwrap();let writer=SetupInvestigation::new(directory.clone());writer.capture(1,2,"timing-setup",None,Some(b"RTSP/1.0 403 Denied\r\nCSeq: 7\r\n\r\n"));writer.capture(1,2,"record",None,None);let path=directory.join("001-1-2-timing-setup.plist");let first=std::fs::read(&path).unwrap();let record:Value=plist::from_bytes(&first).unwrap();assert_eq!(record.as_dictionary().unwrap()["httpStatus"].as_unsigned_integer(),Some(403));assert!(!record.as_dictionary().unwrap().contains_key("responseSubset"));let second:Value=plist::from_file(directory.join("002-1-2-record.plist")).unwrap();assert_eq!(second.as_dictionary().unwrap()["responseReceived"].as_boolean(),Some(false));for _ in 0..150{writer.capture(1,2,"record",None,None);}assert_eq!(std::fs::read_dir(&directory).unwrap().count(),128);assert_eq!(std::fs::read(&path).unwrap(),first);std::fs::remove_dir_all(&directory).unwrap();SetupInvestigation::new(directory).capture(1,1,"record",None,None);}

}
