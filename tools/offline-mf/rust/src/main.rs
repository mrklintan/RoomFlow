// SPDX-License-Identifier: GPL-3.0-only
use roomflow_offline_mf::{protocol::{self,Packet,Admission,PcmState},probe};
use std::{fs::{File,OpenOptions},io::{self,Read,Write},os::windows::io::{AsRawHandle,FromRawHandle,OwnedHandle},sync::{Arc,Mutex,atomic::{AtomicBool,Ordering}}};
use sha2::{Digest,Sha256};

#[link(name="kernel32")]
extern "system" {
 fn GetProcessId(handle:isize)->u32;
 fn GetCurrentProcess()->isize;
 fn GetProcessTimes(handle:isize,created:*mut i64,exited:*mut i64,kernel:*mut i64,user:*mut i64)->i32;
 fn GetNamedPipeServerProcessId(handle:isize,pid:*mut u32)->i32;
 fn ProcessIdToSessionId(pid:u32,session:*mut u32)->i32;
 fn QueryPerformanceCounter(value:*mut i64)->i32;
 fn QueryPerformanceFrequency(value:*mut i64)->i32;
 fn WaitForSingleObject(handle:isize,milliseconds:u32)->u32;
}
fn now()->io::Result<i64>{let mut n=0;if unsafe{QueryPerformanceCounter(&mut n)}==0{Err(io::Error::last_os_error())}else{Ok(n)}}
fn created(handle:isize)->io::Result<i64>{let(mut c,mut e,mut k,mut u)=(0,0,0,0);if unsafe{GetProcessTimes(handle,&mut c,&mut e,&mut k,&mut u)}==0{return Err(io::Error::last_os_error());}Ok(c)}
fn connect(name:&str,parent:u32)->io::Result<File>{
 if !name.starts_with("RoomFlow-OfflineMf-") || name.len()>100 || !name.bytes().all(|c|c.is_ascii_alphanumeric() || c==b'-'){return Err(protocol::invalid());}
 let f=OpenOptions::new().read(true).write(true).open(format!("\\\\.\\pipe\\{name}"))?;let mut pid=0;
 if unsafe{GetNamedPipeServerProcessId(f.as_raw_handle() as isize,&mut pid)}==0 || pid!=parent{return Err(protocol::invalid());}Ok(f)
}
mod inert;
fn run()->Result<(),Box<dyn std::error::Error>>{
 let args:Vec<String>=std::env::args().skip(1).collect();
 if args.first().map(String::as_str)==Some("--offline-inert-leaf"){return inert::leaf(&args);}
 if args.len()!=6 || args[0]!="--owned-offline-mf" {return Err(protocol::invalid().into());}
 let case=inert::Case::parse(&args[5])?;
 let parent_value=isize::from_str_radix(&args[3],16)?;
 if parent_value<=0{return Err(protocol::invalid().into());}
 // Own only the explicitly inherited retained-parent handle; never look up/open a PID.
 let parent=unsafe{OwnedHandle::from_raw_handle(parent_value as *mut std::ffi::c_void)};
 let bootstrap=Packet::parse(&protocol::from_hex(&args[4])?,true)?;
 let parent_pid=protocol::u32_at(&bootstrap.0,28);let mut frequency=0;
 if unsafe{GetProcessId(parent_value)}!=parent_pid || created(parent_value)?!=protocol::i64_at(&bootstrap.0,32) ||
  unsafe{WaitForSingleObject(parent_value,0)}!=258 || unsafe{QueryPerformanceFrequency(&mut frequency)}==0 || frequency!=protocol::i64_at(&bootstrap.0,180) ||
  protocol::from_hex(env!("ROOMFLOW_SOURCE_SHA"))?!=bootstrap.0[88..108] || !bootstrap.current(now()?) || protocol::i64_at(&bootstrap.0,172)-now()?>20*frequency{return Err(protocol::invalid().into());}
 let(mut parent_session,mut child_session)=(0,0);
 if unsafe{ProcessIdToSessionId(parent_pid,&mut parent_session)}==0 || unsafe{ProcessIdToSessionId(std::process::id(),&mut child_session)}==0 || parent_session!=child_session{return Err(protocol::invalid().into());}
 let binding=bootstrap.child(std::process::id(),created(unsafe{GetCurrentProcess()})?)?;
 let mut control=connect(&args[1],parent_pid)?;let mut data=connect(&args[2],parent_pid)?;
 protocol::send_client_first(&mut control,&mut data)?;
 if case==inert::Case::StalledControl {std::thread::sleep(std::time::Duration::from_secs(30));return Err(protocol::invalid().into());}
 let _leaf=if matches!(case,inert::Case::RetainedDescendant|inert::Case::OwnerDeathPrePermit){Some(inert::spawn(&args[1],&binding,&mut data)?)}else{None};
 binding.message(1).write(&mut control)?;
 if case!=inert::Case::Codec {return inert::root(case,&binding,control,data);}
 let permit=Packet::read(&mut control)?;let mut admission=Admission::new(binding.clone());admission.permit(&permit,now()?)?;
 binding.message(3).write(&mut control)?;
 let cancel=Arc::new(AtomicBool::new(false));let control_write=Arc::new(Mutex::new(control.try_clone()?));
 let control_cancel=Arc::clone(&cancel);let stop_writer=Arc::clone(&control_write);let expected=binding.clone();
 // This thread remains independent of PCM input and every synchronous COM/MF operation.
 let control_thread=std::thread::spawn(move||{
  let result=Packet::read(&mut control);
  control_cancel.store(true,Ordering::Release);
  if let Ok(p)=result {if p.kind()==5 && expected.matches(&p){if let Ok(mut w)=stop_writer.lock(){let _=expected.message(6).write(&mut *w);}}}
 });
 let mut pcm=PcmState::new(protocol::u32_at(&binding.0,188) as usize)?;
 loop{
  if cancel.load(Ordering::Acquire) || !binding.current(now()?){return Err(protocol::invalid().into());}
  let mut header=[0;24];data.read_exact(&mut header)?;let length=protocol::u32_at(&header,16) as usize;
  if length>protocol::MAX_PAYLOAD{return Err(protocol::invalid().into());}
  let mut bytes=vec![0;length];data.read_exact(&mut bytes)?;
  if pcm.accept(&header,&bytes)?{break;}
  data.write_all(&header[..8])?;data.flush()?;
 }
 if Sha256::digest(&pcm.bytes)[..]!=binding.0[140..172] || cancel.load(Ordering::Acquire) || !binding.current(now()?){return Err(protocol::invalid().into());}
 // FIRST native codec operation: only after authenticated, single-use permit + exact input hash.
 let report=match probe::run(&pcm.bytes,&cancel){
  Ok(report)=>report,
  Err(error)=>error.report()
 };
 if report.len()>4096 || cancel.load(Ordering::Acquire) || !binding.current(now()?){return Err(protocol::invalid().into());}
 data.write_all(&(report.len() as u32).to_le_bytes())?;data.write_all(&report)?;data.flush()?;
 binding.message(4).write(&mut *control_write.lock().map_err(|_|protocol::invalid())?)?;
 control_thread.join().map_err(|_|protocol::invalid())?;
 drop(parent);Ok(())
}
fn main(){if run().is_err(){eprintln!("Offline MF helper rejected or failed; no audio qualification.");std::process::exit(2);}}
