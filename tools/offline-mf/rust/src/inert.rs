// SPDX-License-Identifier: GPL-3.0-only
// The real executable/bootstrap/pipe/identity path enters here BEFORE any codec constructor.
use super::*;
use std::{ffi::c_void,mem::{size_of,zeroed},ptr::{null,null_mut},time::Duration};
pub use roomflow_offline_mf::inert_policy::Case;
pub fn root(case:Case,binding:&Packet,mut control:File,_data:File)->Result<(),Box<dyn std::error::Error>>{
 let first=Packet::read(&mut control)?;
 if !binding.matches(&first)||!binding.current(now()?){return Err(protocol::invalid().into());}
 case.admit_inert(first.kind())?;
 if case==Case::StalledData||case==Case::HelperCrash {
  if first.kind()!=7{return Err(protocol::invalid().into());}
  binding.message(3).write(&mut control)?;
  if case==Case::HelperCrash{std::process::exit(17);}
  let mut write=control.try_clone()?;let expected=binding.clone();
  // Independent real control pipe while the DATA consumer deliberately never reads/acks.
  let _control=std::thread::spawn(move||{if let Ok(stop)=Packet::read(&mut control){if stop.kind()==5&&expected.matches(&stop){let _=expected.message(6).write(&mut write);}}});
  std::thread::sleep(Duration::from_secs(30));return Err(protocol::invalid().into());
 }
 if first.kind()!=5{return Err(protocol::invalid().into());}
 binding.message(6).write(&mut control)?;
 if matches!(case,Case::RetainedDescendant|Case::OwnerDeathPrePermit){std::thread::sleep(Duration::from_secs(30));}
 Ok(())
}
#[repr(C)]#[derive(Default)]struct Startup {size:u32,reserved:*mut u16,desktop:*mut u16,title:*mut u16,x:u32,y:u32,xsize:u32,ysize:u32,xc:u32,yc:u32,fill:u32,flags:u32,show:u16,rb:u16,r:*mut u8,stdin:isize,stdout:isize,stderr:isize}
#[repr(C)]struct StartupEx {startup:Startup,attributes:*mut c_void}
#[repr(C)]struct Info {process:isize,thread:isize,pid:u32,tid:u32}
#[link(name="kernel32")]extern "system"{
 fn OpenProcess(access:u32,inherit:i32,pid:u32)->isize;
 fn InitializeProcThreadAttributeList(list:*mut c_void,count:u32,flags:u32,bytes:*mut usize)->i32;
 fn UpdateProcThreadAttribute(list:*mut c_void,flags:u32,attribute:usize,value:*const c_void,bytes:usize,old:*mut c_void,returned:*mut usize)->i32;
 fn DeleteProcThreadAttributeList(list:*mut c_void);
 fn CreateProcessW(image:*const u16,command:*mut u16,pa:*const c_void,ta:*const c_void,inherit:i32,flags:u32,environment:*const c_void,directory:*const u16,start:*const StartupEx,info:*mut Info)->i32;
 fn ResumeThread(thread:isize)->u32;
}
fn wide(s:&str)->Vec<u16>{s.encode_utf16().chain(Some(0)).collect()}
pub struct Leaf { _process:OwnedHandle,_thread:OwnedHandle }
pub fn spawn(control_name:&str,binding:&Packet,data:&mut File)->Result<Leaf,Box<dyn std::error::Error>>{
 let started=now()?;
 let root=unsafe{OpenProcess(0x101000,1,std::process::id())};if root<=0{return Err(io::Error::last_os_error().into());}
 let root_owner=unsafe{OwnedHandle::from_raw_handle(root as *mut c_void)};
 let mut bytes=0;unsafe{InitializeProcThreadAttributeList(null_mut(),1,0,&mut bytes)};
 if bytes==0||bytes>65536{return Err(protocol::invalid().into());}
 let mut storage=vec![0usize;(bytes+size_of::<usize>()-1)/size_of::<usize>()];let attrs=storage.as_mut_ptr() as *mut c_void;
 if unsafe{InitializeProcThreadAttributeList(attrs,1,0,&mut bytes)}==0{return Err(io::Error::last_os_error().into());}
 let result=(||{
  if unsafe{UpdateProcThreadAttribute(attrs,0,0x20002,&root as *const _ as *const c_void,size_of::<isize>(),null_mut(),null_mut())}==0{return Err(io::Error::last_os_error().into());}
  let path=std::env::current_exe()?;let image=path.to_str().ok_or_else(protocol::invalid)?;
  if image.contains('"'){return Err(protocol::invalid().into());}
  let pipe=control_name.strip_suffix("-C").ok_or_else(protocol::invalid)?.to_owned()+"-L";
  let hex:String=binding.0.iter().map(|x|format!("{x:02X}")).collect();
  let command=format!("\"{image}\" --offline-inert-leaf {root:X} {pipe} {hex}");
  let windows=std::env::var("SystemRoot")?;let env=wide(&format!("SystemRoot={windows}\0windir={windows}\0"));
  let startup=StartupEx{startup:Startup{size:size_of::<StartupEx>() as u32,flags:1,..Default::default()},attributes:attrs};
  let mut info:Info=unsafe{zeroed()};let mut cmd=wide(&command);
  if unsafe{CreateProcessW(wide(image).as_ptr(),cmd.as_mut_ptr(),null(),null(),1,0x8040c,env.as_ptr() as *const c_void,wide(path.parent().unwrap().to_str().unwrap()).as_ptr(),&startup,&mut info)}==0{return Err(io::Error::last_os_error().into());}
  // Retain BOTH returned handles before metadata or resume; failure never reopens by PID.
  let process=unsafe{OwnedHandle::from_raw_handle(info.process as *mut c_void)};let thread=unsafe{OwnedHandle::from_raw_handle(info.thread as *mut c_void)};
  let returned=now()?;let birth=created(info.process)?;let retained=now()?;
  if unsafe{GetProcessId(info.process)}!=info.pid||unsafe{ResumeThread(info.thread)}==u32::MAX{return Err(io::Error::last_os_error().into());}
  let resumed=now()?;let mut receipt=[0u8;64];receipt[..8].copy_from_slice(b"RFLEAF01");receipt[8..12].copy_from_slice(&info.pid.to_le_bytes());
  for(at,value)in[(16,birth),(24,started),(32,returned),(40,retained),(48,resumed)]{receipt[at..at+8].copy_from_slice(&value.to_le_bytes());}
  data.write_all(&receipt)?;data.flush()?;Ok(Leaf{_process:process,_thread:thread})
 })();
 unsafe{DeleteProcThreadAttributeList(attrs)};drop(root_owner);result
}
pub fn leaf(args:&[String])->Result<(),Box<dyn std::error::Error>>{
 if args.len()!=4{return Err(protocol::invalid().into());}
 let value=isize::from_str_radix(&args[1],16)?;if value<=0{return Err(protocol::invalid().into());}
 let _parent=unsafe{OwnedHandle::from_raw_handle(value as *mut c_void)};
 let binding=Packet::parse(&protocol::from_hex(&args[3])?,false)?;
 if unsafe{GetProcessId(value)}!=protocol::u32_at(&binding.0,16)||created(value)?!=protocol::i64_at(&binding.0,20)||
  unsafe{WaitForSingleObject(value,0)}!=258||!binding.current(now()?)||protocol::from_hex(env!("ROOMFLOW_SOURCE_SHA"))?!=binding.0[88..108]{return Err(protocol::invalid().into());}
 let mut pipe=connect(&args[2],protocol::u32_at(&binding.0,28))?;
 pipe.write_all(b"RFMF-L01")?;binding.message(1).write(&mut pipe)?;
 let ready=Packet::read(&mut pipe)?;if ready.kind()!=3||!binding.matches(&ready){return Err(protocol::invalid().into());}
 std::thread::sleep(Duration::from_secs(25));Err(protocol::invalid().into())
}
