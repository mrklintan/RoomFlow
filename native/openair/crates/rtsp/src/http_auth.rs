//! Bounded authentication/control syntax; protocol-specific body rules stay explicit.
use std::io::{self,Read};
const BODY:usize=1_048_576;const HEADER:usize=16_384;const WIRE:usize=BODY+81_920;
#[derive(Clone,Copy,Debug,Default)]
pub struct Facts{pub status:Option<u16>,pub protocol:u8,pub framing:u8,pub cseq_present:bool}
#[derive(Debug)]pub struct Failure{pub reason:u8,pub facts:Facts}
impl std::fmt::Display for Failure{fn fmt(&self,f:&mut std::fmt::Formatter<'_>)->std::fmt::Result{f.write_str("bounded HTTP authentication framing rejected")}}
impl std::error::Error for Failure{}
pub(crate) fn framing_error(kind:io::ErrorKind,reason:u8,facts:Facts)->io::Error{io::Error::new(kind,Failure{reason,facts})}
fn fail(reason:u8,facts:Facts)->io::Error{framing_error(io::ErrorKind::InvalidData,reason,facts)}
pub fn failure(error:&io::Error)->Option<&Failure>{error.get_ref()?.downcast_ref::<Failure>()}
pub fn status_line(line:&[u8])->Option<(u8,u16)>{
 if line.iter().any(|byte|*byte<32&&*byte!=b'\t'||*byte==127){return None;}
 let mut parts=line.split(|byte|*byte==b' '||*byte==b'\t').filter(|part|!part.is_empty());let protocol=match parts.next()?{b"HTTP/1.0"=>1,b"HTTP/1.1"=>2,b"RTSP/1.0"=>3,_=>return None};let code=parts.next()?;
 if code.len()!=3||!code.iter().all(u8::is_ascii_digit){return None;}let value=u16::from(code[0]-b'0')*100+u16::from(code[1]-b'0')*10+u16::from(code[2]-b'0');(100..600).contains(&value).then_some((protocol,value))
}
fn token(byte:u8)->bool{byte.is_ascii_alphanumeric()||b"!#$%&'*+-.^_`|~".contains(&byte)}
fn field(line:&[u8],facts:Facts)->io::Result<(&[u8],&[u8])>{
 let index=line.iter().position(|byte|*byte==b':').ok_or_else(||fail(2,facts))?;let key=&line[..index];let value=&line[index+1..];
 if key.is_empty()||!key.iter().copied().all(token)||value.iter().any(|byte|*byte<32&&*byte!=b'\t'||*byte==127){return Err(fail(2,facts));}Ok((key,value.trim_ascii()))
}
#[derive(Clone,Copy,Debug)]pub struct Header{pub facts:Facts,pub cseq:Option<u32>,pub length:Option<usize>}
pub fn parse_header(bytes:&[u8])->io::Result<Header>{parse_header_mode(bytes,false)}
/// RTSP1.0 §§4.4/12.14: absent CL denotes zero body, never an EOF drain.
/// HTTP-shaped control replies retain explicit length and mandatory CSeq.
pub fn parse_control_header(bytes:&[u8])->io::Result<Header>{parse_header_mode(bytes,true)}
fn parse_header_mode(bytes:&[u8],control:bool)->io::Result<Header>{
 let prefix=&bytes[..bytes.len().min(HEADER)];let mut facts=status_line(prefix.split(|byte|*byte==b'\r'||*byte==b'\n').next().unwrap_or_default()).map(|(protocol,status)|Facts{protocol,status:Some(status),..Default::default()}).unwrap_or_default();if bytes.len()>HEADER{return Err(fail(3,facts));}if !bytes.ends_with(b"\r\n\r\n")||bytes.iter().enumerate().any(|(i,byte)|*byte==b'\n'&&(i==0||bytes[i-1]!=b'\r')||*byte==b'\r'&&(i+1>=bytes.len()||bytes[i+1]!=b'\n')){return Err(fail(2,facts));}
 let lines:Vec<_>=bytes[..bytes.len()-4].split(|byte|*byte==b'\n').map(|line|line.strip_suffix(b"\r").unwrap_or(line)).collect();
 let(protocol,status)=status_line(lines.first().ok_or_else(||fail(1,facts))?).ok_or_else(||fail(1,facts))?;facts.protocol=protocol;facts.status=Some(status);
 let mut length=None;let mut transfer=false;let mut cseq=None;
 for line in lines.iter().skip(1){let(key,value)=field(line,facts)?;
  if key.eq_ignore_ascii_case(b"content-length"){
   if length.is_some()||value.is_empty()||!value.iter().all(u8::is_ascii_digit){return Err(fail(4,facts));}let text=std::str::from_utf8(value).map_err(|_|fail(4,facts))?;let parsed=text.parse::<usize>().map_err(|_|fail(4,facts))?;if parsed>BODY{return Err(fail(8,facts));}length=Some(parsed);
  }else if key.eq_ignore_ascii_case(b"transfer-encoding"){
   if transfer||!value.eq_ignore_ascii_case(b"chunked"){return Err(fail(6,facts));}transfer=true;
  }else if key.eq_ignore_ascii_case(b"cseq"){
   facts.cseq_present=true;if cseq.is_some()||value.is_empty()||!value.iter().all(u8::is_ascii_digit){return Err(fail(10,facts));}cseq=Some(std::str::from_utf8(value).map_err(|_|fail(10,facts))?.parse::<u32>().map_err(|_|fail(10,facts))?);
  }
 }
 if length.is_some()&&transfer{return Err(fail(5,facts));}
 if control{if protocol==1{return Err(fail(13,facts));}if cseq.is_none(){return Err(fail(10,facts));}if transfer{return Err(fail(6,facts));}if protocol!=3&&length.is_none(){return Err(fail(4,facts));}}
 if protocol==3{if cseq.is_none(){return Err(fail(10,facts));}if transfer||length.is_none()&&!control{return Err(fail(4,facts));}}
 facts.framing=if control&&protocol==3&&length.is_none(){3}else if status<200||matches!(status,204|304){if transfer||length.is_some_and(|value|value!=0){return Err(fail(5,facts));}3}else if transfer{2}else if length.is_some(){1}else{4};
 Ok(Header{facts,cseq,length})
}
pub fn validate_sequence(header:Header,expected:u32)->io::Result<()>{if header.cseq.is_some_and(|value|value!=expected){Err(fail(11,header.facts))}else{Ok(())}}
struct Input<'a,R>{reader:&'a mut R,read:usize,facts:Facts}
impl<R:Read> Input<'_,R>{
 fn error(&self,error:io::Error)->io::Error{io::Error::new(error.kind(),Failure{reason:9,facts:self.facts})}
 fn byte(&mut self)->io::Result<u8>{if self.read>=WIRE{return Err(fail(8,self.facts));}let mut byte=[0];self.reader.read_exact(&mut byte).map_err(|error|self.error(error))?;self.read+=1;Ok(byte[0])}
 fn line(&mut self,limit:usize)->io::Result<Vec<u8>>{let mut line=Vec::new();loop{let byte=self.byte()?;line.push(byte);if line.len()>limit{return Err(fail(3,self.facts));}if byte==b'\n'{if line.len()<2||line[line.len()-2]!=b'\r'{return Err(fail(2,self.facts));}line.truncate(line.len()-2);return Ok(line);}}}
 fn exact(&mut self,length:usize)->io::Result<Vec<u8>>{if length>BODY||self.read.checked_add(length).is_none_or(|total|total>WIRE){return Err(fail(8,self.facts));}let mut bytes=vec![0;length];self.reader.read_exact(&mut bytes).map_err(|error|self.error(error))?;self.read+=length;Ok(bytes)}
 fn header(&mut self)->io::Result<(Vec<u8>,Header)>{
  let first=self.line(HEADER)?;if let Some((protocol,status))=status_line(&first){self.facts.protocol=protocol;self.facts.status=Some(status);}
  let mut bytes=first;bytes.extend_from_slice(b"\r\n");loop{let line=self.line(HEADER)?;if bytes.len()+line.len()+2>HEADER{return Err(fail(3,self.facts));}bytes.extend_from_slice(&line);bytes.extend_from_slice(b"\r\n");if line.is_empty(){break;}}
  let header=parse_header(&bytes)?;self.facts=header.facts;Ok((bytes,header))
 }
 fn chunks(&mut self)->io::Result<Vec<u8>>{
  let mut body=Vec::new();for _ in 0..4096{
   let line=self.line(1024)?;let size=line.split(|byte|*byte==b';').next().unwrap_or_default();if size.is_empty()||size.len()>16||!size.iter().all(u8::is_ascii_hexdigit)||line.iter().any(|byte|*byte<32&&*byte!=b'\t'||*byte==127){return Err(fail(7,self.facts));}
   let length=usize::from_str_radix(std::str::from_utf8(size).map_err(|_|fail(7,self.facts))?,16).map_err(|_|fail(7,self.facts))?;
   if length==0{let mut trailer_bytes=0;for _ in 0..64{let line=self.line(HEADER)?;trailer_bytes+=line.len()+2;if trailer_bytes>HEADER{return Err(fail(3,self.facts));}if line.is_empty(){return Ok(body);}let(key,_)=field(&line,self.facts)?;if [b"content-length".as_slice(),b"transfer-encoding",b"cseq",b"host"].iter().any(|name|key.eq_ignore_ascii_case(name)){return Err(fail(14,self.facts));}}return Err(fail(14,self.facts));}
   if body.len().checked_add(length).is_none_or(|total|total>BODY){return Err(fail(8,self.facts));}body.extend_from_slice(&self.exact(length)?);if self.exact(2)?!=b"\r\n"{return Err(fail(7,self.facts));}
  }Err(fail(8,self.facts))
 }
 fn closed_body(&mut self)->io::Result<Vec<u8>>{let mut body=Vec::new();let mut buffer=[0;4096];loop{let count=self.reader.read(&mut buffer).map_err(|error|self.error(error))?;if count==0{return Ok(body);}self.read+=count;if body.len()+count>BODY||self.read>WIRE{return Err(fail(8,self.facts));}body.extend_from_slice(&buffer[..count]);}}
}
pub fn read_response(reader:&mut impl Read)->io::Result<Vec<u8>>{read_response_mode(reader,false)}
/// AirPlay /pair-pin-start is a header-only acknowledgement in deployed senders.
/// Only this endpoint may finish an HTTP 200 without CL/TE at the header boundary;
/// authentication challenges and proofs still require their complete framed bodies.
pub fn read_pin_start_response(reader:&mut impl Read)->io::Result<Vec<u8>>{read_response_mode(reader,true)}
fn read_response_mode(reader:&mut impl Read,pin_start:bool)->io::Result<Vec<u8>>{
 let mut input=Input{reader,read:0,facts:Facts::default()};for _ in 0..5{
  let(mut bytes,header)=input.header()?;let status=header.facts.status.unwrap_or(0);
  if status<200{if status==101{return Err(fail(13,header.facts));}continue;}
  if pin_start && matches!(header.facts.protocol,1|2) && status==200 && header.facts.framing==4{return Ok(bytes);}
  let body=match header.facts.framing{1=>input.exact(header.length.unwrap_or(0))?,2=>input.chunks()?,3=>Vec::new(),4=>input.closed_body()?,_=>return Err(fail(6,header.facts))};bytes.extend_from_slice(&body);return Ok(bytes);
 }Err(fail(12,input.facts))
}

#[cfg(test)]mod tests{
 use super::*;use std::io::Cursor;
 #[test]fn roomflow_http_auth_decodes_chunks_extensions_trailers_and_preserves_next_message_boundary(){
  let bytes=b"HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 200 Fine\r\nTransfer-Encoding: Chunked\r\n\r\n2;x=one\r\nM2\r\n1\r\n!\r\n0\r\nX-Check: allowed\r\n\r\nHTTP/1.1 204 Done\r\n\r\n";let mut input=Cursor::new(bytes);
  let response=read_response(&mut input).unwrap();assert_eq!(crate::connection::extract_body(&response),b"M2!");assert_eq!(parse_header(&response[..crate::message::header_block_end(&response).unwrap()]).unwrap().facts.framing,2);let next=read_response(&mut input).unwrap();assert_eq!(crate::connection::status_code(&next),Some(204));
 }
 #[test]fn roomflow_http_auth_rejects_ambiguous_malformed_unbounded_or_truncated_framing_with_safe_categories(){
  for bytes in [b"HTTP/1.1 200 OK\r\nContent-Length: 0\r\nTransfer-Encoding: chunked\r\n\r\n".as_slice(),b"HTTP/1.1 200 OK\r\nContent-Length: 0\r\nContent-Length: 0\r\n\r\n",b"HTTP/1.1 200 OK\r\nTransfer-Encoding: gzip\r\n\r\n",b"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nz\r\n",b"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n100001\r\n",b"HTTP/1.1 200 OK\r\nContent-Length: 4\r\n\r\nab",b"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n0\r\nContent-Length: 0\r\n\r\n",b"HTTP/1.1 200 OK\n\n"]{
   let error=read_response(&mut Cursor::new(bytes)).unwrap_err();assert!(failure(&error).is_some());assert!(!error.to_string().contains("HTTP/1.1"));
  }
  let header=vec![b'a';17_000];let mut bytes=b"HTTP/1.1 200 OK\r\nX-Long: ".to_vec();bytes.extend(header);bytes.extend_from_slice(b"\r\n\r\n");let error=read_response(&mut Cursor::new(bytes)).unwrap_err();assert_eq!(failure(&error).unwrap().reason,3);
 }
 #[test]fn roomflow_http_auth_close_delimited_and_opaque_reason_keep_status_without_assuming_empty_body(){
  let response=read_response(&mut Cursor::new(b"HTTP/1.0 200 \xF6\r\nServer: \xF6\r\n\r\nbody")).unwrap();assert_eq!(crate::connection::status_code(&response),Some(200));assert_eq!(crate::connection::extract_body(&response),b"body");
  struct Timeout(Cursor<Vec<u8>>);impl Read for Timeout{fn read(&mut self,out:&mut[u8])->io::Result<usize>{let count=self.0.read(out)?;if count==0{Err(io::ErrorKind::TimedOut.into())}else{Ok(count)}}}
  let error=read_response(&mut Timeout(Cursor::new(b"HTTP/1.1 200 OK\r\n\r\n".to_vec()))).unwrap_err();assert_eq!(error.kind(),io::ErrorKind::TimedOut);let facts=failure(&error).unwrap();assert_eq!(facts.facts.status,Some(200));assert_eq!(facts.facts.framing,4);
 }
 #[test]fn roomflow_http_auth_keeps_sequence_and_rtsp_requirements_and_bounds_interim_responses(){
  assert!(parse_header(b"RTSP/1.0 200 OK\r\nContent-Length: 0\r\n\r\n").is_err());let header=parse_header(b"HTTP/1.1 200 OK\r\nCSeq: 2\r\nContent-Length: 0\r\n\r\n").unwrap();assert_eq!(failure(&validate_sequence(header,1).unwrap_err()).unwrap().reason,11);
  let bytes=b"HTTP/1.1 100 Continue\r\n\r\n".repeat(5);assert_eq!(failure(&read_response(&mut Cursor::new(bytes)).unwrap_err()).unwrap().reason,12);
 }
}
