/// Synchronous RTSP TCP connection with optional ChaCha20-Poly1305 encryption.
///
/// Plaintext mode: reads/writes raw bytes.
/// Encrypted mode: wraps each write in the ChaCha20 frame and unwraps reads.
use std::io::{self, BufRead, BufReader, Read, Write};
use std::net::{SocketAddr, TcpStream, ToSocketAddrs};
use std::time::Duration;

use openair_crypto::ChaChaChannel;

use crate::message;
pub use crate::shutdown_deadline::ShutdownDeadline;
use tracing::debug;

const READ_TIMEOUT: Duration = Duration::from_secs(10);
const WRITE_TIMEOUT: Duration = Duration::from_secs(5);

// Request-bound interpretation, not a generic missing-length HTTP fallback.
fn read_authentication_plain(reader:&mut impl Read,method:&str,path:&str,body:&[u8])->io::Result<Vec<u8>>{
    if method=="POST" && path=="/pair-pin-start" && body.is_empty(){crate::http_auth::read_pin_start_response(reader)}else{crate::http_auth::read_response(reader)}
}

pub struct RtspConnection {
    stream: TcpStream,
    /// Peer address — used to build the RTSP request-URI.
    peer: SocketAddr,
    cseq: u32,
    /// MAC-like device identifier for X-Apple-Device-ID header.
    device_id: String,
    session_id: String,
    pub encrypt: Option<(ChaChaChannel, ChaChaChannel)>, // (write, read)
    /// (events_write, events_read) for the reverse event channel.
    event_keys: Option<([u8; 32], [u8; 32])>,
    roomflow_strict: bool,
}

impl RtspConnection {
    pub fn terminal_deadline(&self,timeout:Duration)->io::Result<ShutdownDeadline>{
        let socket=self.stream.try_clone()?;
        ShutdownDeadline::start(timeout,move||{let _=socket.shutdown(std::net::Shutdown::Both);})
    }
    pub fn close_terminal(&self){let _=self.stream.shutdown(std::net::Shutdown::Both);}
    pub fn connect(addr: impl ToSocketAddrs + Copy, device_id: &str) -> io::Result<Self> {
        // Bind to the interface that actually reaches the receiver — the OS
        // may otherwise source this from a virtual adapter, and the address we
        // end up with is also what SETPEERS advertises for PTP.
        let dest = addr.to_socket_addrs()?.next().ok_or_else(|| {
            io::Error::new(io::ErrorKind::InvalidInput, "no address to connect to")
        })?;
        let stream = openair_core::net::connect_from_best_source(dest)?;
        let peer = stream.peer_addr()?;
        stream.set_read_timeout(Some(READ_TIMEOUT))?;
        stream.set_write_timeout(Some(WRITE_TIMEOUT))?;
        Ok(RtspConnection {
            stream,
            peer,
            cseq: 1,
            device_id: device_id.to_string(),
            session_id: new_session_id(),
            encrypt: None,
            event_keys: None,
            roomflow_strict: false,
        })
    }

    /// RoomFlow never accepts unbounded or uncorrelated control responses.
    /// No fallback to the CLI's permissive reader is allowed on this connection.
    pub fn connect_roomflow(addr: SocketAddr, device_id: &str) -> io::Result<Self> {
        if device_id.is_empty() || device_id.len() > 256 || device_id.bytes().any(|b| b < 0x20 || b >= 0x7f) {
            return Err(io::Error::new(io::ErrorKind::InvalidInput, "invalid controller identity"));
        }
        let stream = openair_core::net::connect_roomflow(addr)?;
        Ok(Self { stream, peer: addr, cseq: 1, device_id: device_id.to_owned(), session_id: new_session_id(), encrypt: None, event_keys: None, roomflow_strict: true })
    }

    /// Local IP of this connection (for rtsp:// request URIs).
    pub fn local_ip(&self) -> std::net::IpAddr {
        self.stream
            .local_addr()
            .map(|a| a.ip())
            .unwrap_or_else(|_| std::net::IpAddr::V4(std::net::Ipv4Addr::UNSPECIFIED))
    }

    /// Remote (receiver) IP.
    pub fn peer_ip(&self) -> std::net::IpAddr {
        self.peer.ip()
    }

    /// Enable encrypted mode after successful pairing.
    pub fn enable_encryption(&mut self, write_key: &[u8; 32], read_key: &[u8; 32]) {
        self.encrypt = Some((ChaChaChannel::new(write_key), ChaChaChannel::new(read_key)));
    }

    /// Remember the reverse event channel's keys so the caller can decrypt what
    /// the receiver pushes there. Stored rather than used here because the
    /// event channel is a separate socket owned by the client layer.
    pub fn set_event_keys(&mut self, write_key: [u8; 32], read_key: [u8; 32]) {
        self.event_keys = Some((write_key, read_key));
    }

    /// `(events_write, events_read)` if pairing completed, else `None`.
    pub fn event_keys(&self) -> Option<([u8; 32], [u8; 32])> {
        self.event_keys
    }

    /// Send an RTSP request and return the raw response bytes.
    pub fn request(
        &mut self,
        method: &str,
        path: &str,
        extra_headers: &[(&str, &str)],
        body: &[u8],
        content_type: Option<&str>,
    ) -> io::Result<Vec<u8>> {
        self.request_inner(method,path,extra_headers,body,content_type,false)
    }
    /// HAP authentication is HTTP, separately framed from RTSP audio control.
    /// The CLI's historical path is unchanged; RoomFlow never falls back after
    /// a status/crypto failure and never relaxes RTSP CSeq requirements.
    pub fn request_authentication(&mut self,method:&str,path:&str,headers:&[(&str,&str)],body:&[u8],content_type:Option<&str>)->io::Result<Vec<u8>>{
        if !matches!(path,"/pair-pin-start"|"/pair-setup"|"/pair-verify"){return Err(io::ErrorKind::InvalidInput.into());}
        self.request_inner(method,path,headers,body,content_type,self.roomflow_strict)
    }
    fn request_inner(&mut self,method:&str,path:&str,extra_headers:&[(&str,&str)],body:&[u8],content_type:Option<&str>,http_auth:bool)->io::Result<Vec<u8>>{
        let cseq = self.cseq;
        self.cseq = self.cseq.checked_add(1).ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "CSeq exhausted"))?;

        let req_bytes = authentication_request_bytes(self.peer,&self.device_id,&self.session_id,cseq,method,path,extra_headers,body,content_type,http_auth);

        self.write_bytes(&req_bytes)?;
        let response = if http_auth && self.encrypt.is_none(){read_authentication_plain(&mut self.stream,method,path,body)?}else{self.read_response(http_auth)?};
        if self.roomflow_strict {
            let header = message::header_block_end(&response).ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "missing response header"))?;
            if http_auth {crate::http_auth::validate_sequence(crate::http_auth::parse_header(&response[..header])?,cseq)?;}
            else {crate::http_auth::validate_sequence(crate::http_auth::parse_control_header(&response[..header])?,cseq)?;}
        }
        Ok(response)
    }

    fn write_bytes(&mut self, data: &[u8]) -> io::Result<()> {
        if let Some((write_ch, _)) = &mut self.encrypt {
            let framed = write_ch
                .encrypt(data)
                .map_err(|e| io::Error::other(e.to_string()))?;
            self.stream.write_all(&framed)
        } else {
            self.stream.write_all(data)
        }
    }

    fn read_response(&mut self,http_auth:bool) -> io::Result<Vec<u8>> {
        if self.roomflow_strict { return self.read_roomflow_response(http_auth); }
        if self.encrypt.is_some() {
            self.read_encrypted_response()
        } else {
            self.read_plain_response()
        }
    }

    fn read_roomflow_response(&mut self,http_auth:bool) -> io::Result<Vec<u8>> {
        if let Some((_,channel))=&mut self.encrypt{return read_bounded_encrypted(&mut self.stream,channel,http_auth);}
        read_bounded_plain(&mut self.stream,http_auth)
    }

    fn read_plain_response(&mut self) -> io::Result<Vec<u8>> {
        let mut reader = BufReader::new(&self.stream);
        let mut header_lines: Vec<String> = Vec::new();
        let mut content_length: Option<usize> = None;
        let mut chunked = false;

        // Read headers until blank line.
        loop {
            let mut line = String::new();
            reader.read_line(&mut line)?;
            let trimmed = line.trim_end_matches(['\r', '\n']);
            if trimmed.is_empty() {
                break;
            }
            let lower = trimmed.to_lowercase();
            if let Some(rest) = lower.strip_prefix("content-length:") {
                content_length = rest.trim().parse::<usize>().ok();
            }
            if lower.contains("transfer-encoding") && lower.contains("chunked") {
                chunked = true;
            }
            header_lines.push(line);
        }

        for h in &header_lines {
            debug!(header = h.trim_end_matches(['\r', '\n']), "rx header");
        }

        // Reconstruct header block for callers that use extract_body / status_code.
        let mut out = header_lines.join("").into_bytes();
        out.extend_from_slice(b"\r\n");

        let body = if chunked {
            read_chunked_body(&mut reader)?
        } else if let Some(len) = content_length {
            let mut body = vec![0u8; len];
            if len > 0 {
                reader.read_exact(&mut body)?;
            }
            body
        } else {
            // No Content-Length and not chunked: receiver sends body then holds
            // the connection open (Shairport Sync / AirTunes/366.0 style).
            // Set a short drain timeout — body arrives immediately after headers;
            // we stop as soon as the server goes quiet.
            self.stream
                .set_read_timeout(Some(Duration::from_millis(500)))?;
            let mut body = Vec::new();
            let mut chunk = vec![0u8; 4096];
            loop {
                match reader.read(&mut chunk) {
                    Ok(0) => break,
                    Ok(n) => body.extend_from_slice(&chunk[..n]),
                    Err(e)
                        if e.kind() == io::ErrorKind::TimedOut
                            || e.kind() == io::ErrorKind::WouldBlock =>
                    {
                        break
                    }
                    Err(e) => return Err(e),
                }
            }
            self.stream.set_read_timeout(Some(READ_TIMEOUT))?;
            body
        };

        out.extend_from_slice(&body);
        Ok(out)
    }

    /// Read one encrypted RTSP response, across as many frames as it takes.
    ///
    /// **A response is not a frame.** The channel carries at most 1024 bytes of
    /// plaintext per frame, and receivers chunk their side at exactly that:
    /// DEVLOG session 19 records an Apple TV sending ~2518 bytes on the event
    /// channel as three frames, each opening `00 04`.
    ///
    /// This used to read a single frame and return it. Anything longer than
    /// 1024 bytes was silently cut to its first frame, and — worse — the rest
    /// stayed in the socket, so the *next* response read the tail of the
    /// previous one and every reply after that was shifted by one. It never
    /// bit because everything operational fits: the largest recorded response
    /// is a 701-byte `GET /info` from Shairport. An Apple TV's is bigger.
    fn read_encrypted_response(&mut self) -> io::Result<Vec<u8>> {
        let mut msg = Vec::new();
        loop {
            msg.extend_from_slice(&self.read_encrypted_frame()?);
            let Some(head) = message::header_block_end(&msg) else {
                continue; // headers still arriving
            };
            match message::declared_body_len(&msg[..head]) {
                Some(len) if msg.len() < head + len => continue,
                // Complete. Trim anything past the declared end rather than
                // hand it back as body: responses are answers to requests we
                // send one at a time, so there should be nothing there, and
                // passing it on would put one message's tail inside another.
                Some(len) => {
                    msg.truncate(head + len);
                    return Ok(msg);
                }
                // No Content-Length. Nothing says how much more is coming, and
                // this stream cannot be un-read, so one frame is all we can
                // honestly claim -- which is what the plaintext reader does
                // with the same situation.
                None => return Ok(msg),
            }
        }
    }

    /// Read and decrypt one frame: `u16 LE length || ciphertext || 16-byte tag`.
    fn read_encrypted_frame(&mut self) -> io::Result<Vec<u8>> {
        let mut len_buf = [0u8; 2];
        self.stream.read_exact(&mut len_buf)?;
        let payload_len = u16::from_le_bytes(len_buf) as usize;
        if self.roomflow_strict && (payload_len == 0 || payload_len > 1024) {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "encrypted control frame capacity"));
        }
        let mut frame = vec![0u8; 2 + payload_len + 16];
        frame[0] = len_buf[0];
        frame[1] = len_buf[1];
        self.stream.read_exact(&mut frame[2..])?;

        if let Some((_, read_ch)) = &mut self.encrypt {
            read_ch
                .decrypt(&frame)
                .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e.to_string()))
        } else {
            unreachable!()
        }
    }
}

#[cfg(test)]
fn validate_cseq(actual:Option<u32>,expected:u32)->io::Result<()>{if actual.is_some_and(|value|value!=expected){Err(io::Error::new(io::ErrorKind::InvalidData,"response CSeq mismatch"))}else{Ok(())}}
fn authentication_request_bytes(peer:SocketAddr,device_id:&str,session_id:&str,cseq:u32,method:&str,path:&str,extra_headers:&[(&str,&str)],body:&[u8],content_type:Option<&str>,http_auth:bool)->Vec<u8>{
    let mut req = String::new();
        // Use just the path in the request-line. Shairport Sync (and many receivers)
        // match handlers on the bare path; a full rtsp:// URI fails the strcmp.
        req.push_str(&format!("{} {} {}\r\n", method, path, if http_auth {"HTTP/1.1"} else {"RTSP/1.0"}));
        req.push_str(&format!("CSeq: {}\r\n", cseq));
        if http_auth {req.push_str(&format!("Host: {peer}\r\nConnection: keep-alive\r\n"));}
        req.push_str("User-Agent: AirPlay/770.8.1\r\n");
        req.push_str("X-Apple-ProtocolVersion: 1\r\n");
        req.push_str(&format!("X-Apple-Device-ID: {}\r\n", device_id));
        req.push_str(&format!("X-Apple-Session-ID: {}\r\n", session_id));
        for (k, v) in extra_headers {
            req.push_str(&format!("{}: {}\r\n", k, v));
        }
        if !body.is_empty() {
            let ct = content_type.unwrap_or("application/pairing+tlv8");
            req.push_str(&format!("Content-Type: {}\r\n", ct));
            req.push_str(&format!("Content-Length: {}\r\n", body.len()));
        } else {
            if http_auth {req.push_str("Content-Type: application/octet-stream\r\n");}
            req.push_str("Content-Length: 0\r\n");
        }
        req.push_str("\r\n");

        req
            .into_bytes()
            .into_iter()
            .chain(body.iter().copied())
            .collect()


}
fn read_bounded_plain(reader:&mut impl Read,http_auth:bool)->io::Result<Vec<u8>>{
    if http_auth{return crate::http_auth::read_response(reader);}
    read_bounded_control_plain(reader)
}
fn partial_facts(bytes:&[u8])->crate::http_auth::Facts{
    let first=bytes.split(|byte|*byte==b'\r'||*byte==b'\n').next().unwrap_or_default();
    crate::http_auth::status_line(first).map(|(protocol,status)|crate::http_auth::Facts{protocol,status:Some(status),..Default::default()}).unwrap_or_default()
}
fn context_error(error:io::Error,facts:crate::http_auth::Facts)->io::Error{
    let reason=crate::http_auth::failure(&error).map(|detail|detail.reason).unwrap_or(9);
    crate::http_auth::framing_error(error.kind(),reason,facts)
}
/// Actual strict plaintext control reader, also exercised with pure memory fixtures.
pub fn read_bounded_control_plain(reader:&mut impl Read)->io::Result<Vec<u8>>{
    let mut bytes=Vec::new();
    loop {
        let mut byte=[0];reader.read_exact(&mut byte).map_err(|error|context_error(error,partial_facts(&bytes)))?;bytes.push(byte[0]);
        if bytes.len()>16_384{return Err(crate::http_auth::framing_error(io::ErrorKind::InvalidData,3,partial_facts(&bytes)));}
        if let Some(head)=message::header_block_end(&bytes){let header=crate::http_auth::parse_control_header(&bytes[..head])?;let length=header.length.unwrap_or(0);bytes.resize(head+length,0);reader.read_exact(&mut bytes[head..]).map_err(|error|context_error(error,header.facts))?;return Ok(bytes);}
    }
}
fn strict_header(header:&[u8],http_auth:bool)->io::Result<(usize,Option<u32>)>{
    let parsed=if http_auth{crate::http_auth::parse_header(header)?}else{crate::http_auth::parse_control_header(header)?};
    if http_auth&&parsed.length.is_none()&&parsed.facts.framing!=3{return Err(crate::http_auth::framing_error(io::ErrorKind::InvalidData,4,parsed.facts));}
    Ok((parsed.length.unwrap_or(0),parsed.cseq))
}
fn strict_control_frame(reader:&mut impl Read,channel:&mut ChaChaChannel)->io::Result<Vec<u8>>{
    let facts=crate::http_auth::Facts::default();let mut length=[0;2];reader.read_exact(&mut length).map_err(|error|context_error(error,facts))?;let count=u16::from_le_bytes(length)as usize;
    if count==0||count>1024{return Err(crate::http_auth::framing_error(io::ErrorKind::InvalidData,16,facts));}
    let mut frame=vec![0;count+18];frame[..2].copy_from_slice(&length);reader.read_exact(&mut frame[2..]).map_err(|error|context_error(error,facts))?;
    channel.decrypt(&frame).map_err(|_|crate::http_auth::framing_error(io::ErrorKind::InvalidData,17,facts))
}
fn read_bounded_encrypted(reader:&mut impl Read,channel:&mut ChaChaChannel,http_auth:bool)->io::Result<Vec<u8>>{
    let mut response=Vec::new();let mut facts=crate::http_auth::Facts::default();
    loop {
        response.extend_from_slice(&strict_control_frame(reader,channel).map_err(|error|context_error(error,facts))?);
        if response.len()>1_064_960{return Err(crate::http_auth::framing_error(io::ErrorKind::InvalidData,8,facts));}
        if let Some(head)=message::header_block_end(&response){
            let parsed=if http_auth{crate::http_auth::parse_header(&response[..head])?}else{crate::http_auth::parse_control_header(&response[..head])?};facts=parsed.facts;
            let(length,_)=strict_header(&response[..head],http_auth)?;let total=head+length;
            if response.len()>total{return Err(crate::http_auth::framing_error(io::ErrorKind::InvalidData,15,facts));}if response.len()==total{return Ok(response);}
        }else{facts=partial_facts(&response);if response.len()>16_384{return Err(crate::http_auth::framing_error(io::ErrorKind::InvalidData,3,facts));}}
    }
}

/// Decode an HTTP chunked transfer-encoded body.
fn read_chunked_body(reader: &mut impl BufRead) -> io::Result<Vec<u8>> {
    let mut body = Vec::new();
    loop {
        let mut size_line = String::new();
        reader.read_line(&mut size_line)?;
        let chunk_size = usize::from_str_radix(size_line.trim(), 16)
            .map_err(|_| io::Error::new(io::ErrorKind::InvalidData, "bad chunk size"))?;
        if chunk_size == 0 {
            // Trailing CRLF after last chunk.
            let mut _crlf = String::new();
            let _ = reader.read_line(&mut _crlf);
            break;
        }
        let mut chunk = vec![0u8; chunk_size];
        reader.read_exact(&mut chunk)?;
        body.extend_from_slice(&chunk);
        // Consume trailing CRLF after chunk data.
        let mut _crlf = String::new();
        reader.read_line(&mut _crlf)?;
    }
    Ok(body)
}

/// Extract the HTTP body from a raw response (everything after the blank line).
pub fn extract_body(response: &[u8]) -> &[u8] {
    for i in 0..response.len().saturating_sub(3) {
        if &response[i..i + 4] == b"\r\n\r\n" {
            return &response[i + 4..];
        }
    }
    &[]
}

/// Extract the HTTP status code from the first response line.
pub fn status_code(response:&[u8])->Option<u16>{crate::http_auth::status_line(response.split(|byte|*byte==b'\r'||*byte==b'\n').next()?).map(|(_,code)|code)}

fn new_session_id() -> String {
    use std::time::{SystemTime, UNIX_EPOCH};
    let t = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .subsec_nanos();
    format!(
        "{:08X}-{:04X}-{:04X}-{:04X}-{:012X}",
        t,
        t >> 16,
        0x4000 | (t >> 12 & 0x0FFF),
        0x8000 | (t >> 10 & 0x3FFF),
        t as u64 * 0x1234567
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use openair_crypto::chacha::MAX_FRAME_PLAINTEXT;
    use std::net::TcpListener;

    #[test]fn roomflow_control_standard_bodyless_rtsp_and_opaque_header_are_valid(){
        let cases=[b"RTSP/1.0 200 OK\r\nCSeq: 7\r\n\r\n".as_slice(),b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nContent-Length: 0\r\nServer: \xF6\r\n\r\n"];
        let rejected:Vec<_>=cases.iter().enumerate().filter_map(|(index,bytes)|read_bounded_plain(&mut std::io::Cursor::new(bytes),false).err().map(|_|index)).collect();assert!(rejected.is_empty(),"standard RTSP fixture rejected: {rejected:?}");
    }
    #[test]fn roomflow_http_standard_bodyless_chunked_and_opaque_header_values_are_accepted(){
        let cases=[b"HTTP/1.1 204 No Content\r\nServer: Sony\r\n\r\n".as_slice(),b"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n2\r\nM2\r\n0\r\n\r\n",b"HTTP/1.1 200 OK\r\nServer: \xF6\r\nContent-Length: 0\r\n\r\n"];
        let failures:Vec<_>=cases.iter().enumerate().filter_map(|(index,input)|read_bounded_plain(&mut std::io::Cursor::new(input),true).err().map(|_|index)).collect();assert!(failures.is_empty(),"legal HTTP fixtures rejected: {failures:?}");
    }
    #[test]fn roomflow_http_auth_without_cseq_is_framed_separately_from_strict_rtsp(){
        let request=authentication_request_bytes("192.0.2.1:7000".parse().unwrap(),"controller","session",1,"POST","/pair-pin-start",&[("X-Apple-HKP","3")],&[],None,true);
        let text=std::str::from_utf8(&request).unwrap();assert!(text.starts_with("POST /pair-pin-start HTTP/1.1\r\n"));assert!(text.contains("Host: 192.0.2.1:7000\r\n"));
        let response=b"HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n";assert_eq!(read_bounded_plain(&mut std::io::Cursor::new(response),true).unwrap(),response);assert!(read_bounded_plain(&mut std::io::Cursor::new(response),false).is_err());
        let rtsp=b"RTSP/1.0 200 OK\r\nContent-Length: 0\r\n\r\n";assert!(read_bounded_plain(&mut std::io::Cursor::new(rtsp),true).is_err());
        let echoed=strict_header(b"HTTP/1.1 200 OK\r\nCSeq: 7\r\nContent-Length: 0\r\n\r\n",true).unwrap().1;assert!(validate_cseq(echoed,1).is_err());assert!(validate_cseq(None,1).is_ok());assert!(validate_cseq(Some(1),1).is_ok());
        let rtsp_request=authentication_request_bytes("192.0.2.1:7000".parse().unwrap(),"controller","session",1,"SETUP","/stream",&[],&[],None,false);assert!(std::str::from_utf8(&rtsp_request).unwrap().starts_with("SETUP /stream RTSP/1.0\r\nCSeq: 1\r\n"));
    }
    #[test]fn roomflow_http_auth_keeps_capacity_length_duplicate_and_encoding_guards(){
        for bytes in [b"HTTP/1.1 200 OK\r\nContent-Length: 0\r\nContent-Length: 0\r\n\r\n".as_slice(),b"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nContent-Length: 0\r\n\r\n",b"HTTP/1.1 200 OK\r\nContent-Length: 1048577\r\n\r\n",b"HTTP/1.1 200 OK\r\nCSeq: 1\r\nCSeq: 1\r\nContent-Length: 0\r\n\r\n",b"HTTP/1.1 200 OK\r\nContent-Length: 4\r\n\r\nab"]{assert!(read_bounded_plain(&mut std::io::Cursor::new(bytes),true).is_err());}
        let input=b"HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\nM2!HTTP/1.1 403 Denied\r\nContent-Length: 0\r\n\r\n";let mut cursor=std::io::Cursor::new(input);assert_eq!(extract_body(&read_bounded_plain(&mut cursor,true).unwrap()),b"M2!");assert_eq!(status_code(&read_bounded_plain(&mut cursor,true).unwrap()),Some(403));
    }

    /// Stand in for a receiver: accept one connection, swallow whatever the
    /// client sends, then write `response` through an encrypted channel keyed
    /// the way the client expects to read.
    fn fake_receiver(response: Vec<u8>) -> (SocketAddr, std::thread::JoinHandle<()>, [u8; 32]) {
        let key = [0x5Au8; 32];
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();
        let handle = std::thread::spawn(move || {
            let (mut sock, _) = listener.accept().unwrap();
            // The request arrives first and we do not care what it says; read
            // one frame's worth so the client's write completes.
            let mut scratch = [0u8; 4096];
            let _ = sock.read(&mut scratch);
            let mut tx = ChaChaChannel::new(&key);
            // `encrypt` chunks at MAX_FRAME_PLAINTEXT on its own, which is
            // exactly what a real receiver does.
            let framed = tx.encrypt(&response).unwrap();
            sock.write_all(&framed).unwrap();
            // Hold the connection open so the client is reading from a live
            // socket rather than racing a close.
            std::thread::sleep(Duration::from_millis(300));
        });
        (addr, handle, key)
    }

    /// A response longer than one frame comes back whole.
    ///
    /// The regression: this read exactly one frame, so anything past 1024
    /// bytes of plaintext was cut off and — the part that would have been hard
    /// to diagnose — left in the socket, shifting every later response by one.
    #[test]
    fn a_response_spanning_several_frames_is_reassembled() {
        let body = vec![b'x'; MAX_FRAME_PLAINTEXT * 3 + 17];
        let mut response = format!(
            "RTSP/1.0 200 OK\r\nCSeq: 1\r\nContent-Length: {}\r\n\r\n",
            body.len()
        )
        .into_bytes();
        response.extend_from_slice(&body);
        assert!(
            response.len() > MAX_FRAME_PLAINTEXT,
            "the test is pointless if it fits in one frame"
        );

        let (addr, server, key) = fake_receiver(response.clone());
        let mut conn = RtspConnection::connect(addr, "AA:BB:CC:DD:EE:FF").unwrap();
        // Only the read direction is exercised; the write key is unused by the
        // receiver stub above.
        conn.enable_encryption(&[0x11u8; 32], &key);

        let got = conn.request("GET", "/info", &[], &[], None).unwrap();
        assert_eq!(got.len(), response.len(), "truncated to its first frame");
        assert_eq!(extract_body(&got), &body[..], "body came back mangled");
        server.join().unwrap();
    }

    /// A response that fits in one frame still works, unchanged.
    #[test]
    fn a_single_frame_response_is_unaffected() {
        let response = b"RTSP/1.0 200 OK\r\nCSeq: 1\r\nContent-Length: 4\r\n\r\nokay".to_vec();
        let (addr, server, key) = fake_receiver(response.clone());
        let mut conn = RtspConnection::connect(addr, "AA:BB:CC:DD:EE:FF").unwrap();
        conn.enable_encryption(&[0x11u8; 32], &key);

        let got = conn.request("GET", "/info", &[], &[], None).unwrap();
        assert_eq!(status_code(&got), Some(200));
        assert_eq!(extract_body(&got), b"okay");
        server.join().unwrap();
    }
}

#[cfg(test)]mod pin_start_ack_tests{
 use super::*;use std::io::Cursor;
 struct OpenAfterHeader(Cursor<Vec<u8>>);
 impl Read for OpenAfterHeader{fn read(&mut self,out:&mut[u8])->io::Result<usize>{let count=self.0.read(out)?;if count==0{Err(io::ErrorKind::TimedOut.into())}else{Ok(count)}}}
 #[test]fn roomflow_http_pin_start_ack_is_request_bound_and_preserves_the_next_response(){
  // Primary protocol trace: https://raw.githubusercontent.com/openairplay/ap2-sender/master/pairing.txt
  let mut open=OpenAfterHeader(Cursor::new(b"HTTP/1.1 200 OK\r\nServer: Synthetic\r\nCSeq: 1\r\n\r\n".to_vec()));
  let ack=read_authentication_plain(&mut open,"POST","/pair-pin-start",&[]).unwrap();assert_eq!(status_code(&ack),Some(200));assert!(extract_body(&ack).is_empty());crate::http_auth::validate_sequence(crate::http_auth::parse_header(&ack).unwrap(),1).unwrap();
  for(method,path,body)in[("POST","/pair-setup",b"M1".as_slice()),("POST","/pair-verify",b"M1"),("GET","/pair-pin-start",b""),("POST","/pair-pin-start",b"unexpected")]{let mut open=OpenAfterHeader(Cursor::new(ack.clone()));assert_eq!(read_authentication_plain(&mut open,method,path,body).unwrap_err().kind(),io::ErrorKind::TimedOut);}
  let m2=b"HTTP/1.1 200 OK\r\nContent-Length: 3\r\nCSeq: 2\r\n\r\nM2!";let mut all=ack.clone();all.extend_from_slice(m2);let mut cursor=Cursor::new(all);
  assert_eq!(read_authentication_plain(&mut cursor,"POST","/pair-pin-start",&[]).unwrap(),ack);assert_eq!(read_authentication_plain(&mut cursor,"POST","/pair-setup",b"M1").unwrap(),m2);
 }
 #[test]fn roomflow_http_pin_start_does_not_ignore_declared_body_denial_or_bad_framing(){
  for bytes in [b"HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\nx".as_slice(),b"HTTP/1.1 200 OK\r\nContent-Length: 0\r\nTransfer-Encoding: chunked\r\n\r\n",b"RTSP/1.0 200 OK\r\nCSeq: 1\r\n\r\n"]{assert!(read_authentication_plain(&mut Cursor::new(bytes),"POST","/pair-pin-start",&[]).is_err());}
  let response=read_authentication_plain(&mut Cursor::new(b"HTTP/1.1 403 Denied\r\nContent-Length: 0\r\n\r\n"),"POST","/pair-pin-start",&[]).unwrap();assert_eq!(status_code(&response),Some(403));
  let header=crate::http_auth::parse_header(b"HTTP/1.1 200 OK\r\nCSeq: 9\r\n\r\n").unwrap();assert!(crate::http_auth::validate_sequence(header,1).is_err());
 }
}

#[cfg(test)]mod bounded_control_tests{
 use super::*;use std::io::Cursor;
 fn encrypted(response:&[u8])->Vec<u8>{ChaChaChannel::new(&[41;32]).encrypt(response).unwrap()}
 #[test]fn roomflow_control_encrypted_bodyless_ack_and_framed_body_preserve_message_and_crypto_boundaries(){
  let ack=b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nServer: \xF6\r\n\r\n";let mut tx=ChaChaChannel::new(&[41;32]);let mut bytes=tx.encrypt(ack).unwrap();let next=b"RTSP/1.0 501 Not Implemented\r\nCSeq: 8\r\n\r\n";bytes.extend_from_slice(&tx.encrypt(next).unwrap());let mut reader=Cursor::new(bytes);let mut rx=ChaChaChannel::new(&[41;32]);
  let response=read_bounded_encrypted(&mut reader,&mut rx,false).unwrap();assert_eq!(response,ack);let header=crate::http_auth::parse_control_header(&response).unwrap();assert_eq!(header.facts.framing,3);crate::http_auth::validate_sequence(header,7).unwrap();assert_eq!(read_bounded_encrypted(&mut reader,&mut rx,false).unwrap(),next);assert_eq!(reader.position()as usize,reader.get_ref().len());assert_eq!(status_code(next),Some(501));
  let mut response=b"RTSP/1.0 200 OK\r\nCSeq: 9\r\nContent-Length: 2500\r\n\r\n".to_vec();response.extend(vec![b'x';2500]);let mut tx=ChaChaChannel::new(&[41;32]);let mut frames=tx.encrypt(&response[..13]).unwrap();frames.extend_from_slice(&tx.encrypt(&response[13..]).unwrap());assert_eq!(read_bounded_encrypted(&mut Cursor::new(frames),&mut ChaChaChannel::new(&[41;32]),false).unwrap(),response);
 }
 #[test]fn roomflow_control_encrypted_reader_retains_status_and_precise_rejection_categories(){
  for(response,reason)in[(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nContent-Length: bad\r\n\r\n".as_slice(),4),(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nContent-Length: 0\r\nContent-Length: 0\r\n\r\n",4),(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nContent-Length: 0\r\nTransfer-Encoding: chunked\r\n\r\n",5),(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nTransfer-Encoding: chunked\r\n\r\n",6),(b"RTSP/1.0 200 OK\r\nContent-Length: 0\r\n\r\n",10),(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nCSeq: 7\r\n\r\n",10),(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nContent-Length: 1048577\r\n\r\n",8),(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\n\r\nundeclared",15),(b"HTTP/1.1 200 OK\r\nCSeq: 7\r\n\r\n",4),(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nContent-Length: 0\r\nBad Header: injected\r\n\r\n",2)]{
   let error=read_bounded_encrypted(&mut Cursor::new(encrypted(response)),&mut ChaChaChannel::new(&[41;32]),false).unwrap_err();let detail=crate::http_auth::failure(&error).unwrap();assert_eq!(detail.reason,reason);assert_eq!(detail.facts.status,Some(200));assert!(!error.to_string().contains("injected"));
  }
  let header=crate::http_auth::parse_control_header(b"RTSP/1.0 403 Denied\r\nCSeq: 7\r\n\r\n").unwrap();let error=crate::http_auth::validate_sequence(header,8).unwrap_err();let detail=crate::http_auth::failure(&error).unwrap();assert_eq!(detail.reason,11);assert_eq!(detail.facts.status,Some(403));assert!(detail.facts.cseq_present);
  let error=read_bounded_encrypted(&mut Cursor::new(encrypted(b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nContent-Length: 4\r\n\r\nab")),&mut ChaChaChannel::new(&[41;32]),false).unwrap_err();let detail=crate::http_auth::failure(&error).unwrap();assert_eq!(detail.reason,9);assert_eq!(detail.facts.status,Some(200));assert_eq!(detail.facts.framing,1);
 }
 #[test]fn roomflow_control_crypto_capacity_tamper_replay_and_header_bounds_never_release_bad_plaintext(){
  for length in [0u16,1025]{let error=read_bounded_encrypted(&mut Cursor::new(length.to_le_bytes()),&mut ChaChaChannel::new(&[41;32]),false).unwrap_err();assert_eq!(crate::http_auth::failure(&error).unwrap().reason,16);}
  let reply=b"RTSP/1.0 200 OK\r\nCSeq: 7\r\n\r\n";let mut frame=encrypted(reply);*frame.last_mut().unwrap()^=1;let error=read_bounded_encrypted(&mut Cursor::new(frame),&mut ChaChaChannel::new(&[41;32]),false).unwrap_err();assert_eq!(crate::http_auth::failure(&error).unwrap().reason,17);
  let frame=encrypted(reply);let mut both=frame.clone();both.extend(frame);let mut reader=Cursor::new(both);let mut channel=ChaChaChannel::new(&[41;32]);assert_eq!(read_bounded_encrypted(&mut reader,&mut channel,false).unwrap(),reply);assert_eq!(crate::http_auth::failure(&read_bounded_encrypted(&mut reader,&mut channel,false).unwrap_err()).unwrap().reason,17);
  let mut header=b"RTSP/1.0 200 OK\r\nCSeq: 7\r\nServer: ".to_vec();header.extend(vec![b'x';17000]);let error=read_bounded_encrypted(&mut Cursor::new(encrypted(&header)),&mut ChaChaChannel::new(&[41;32]),false).unwrap_err();assert_eq!(crate::http_auth::failure(&error).unwrap().reason,3);
 }
}
