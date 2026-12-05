use std::{sync::mpsc,time::Duration,thread::JoinHandle};
/// Owned terminal-I/O deadline. Drop cancels and joins the deadline worker;
/// the shutdown closure cannot survive the request or retain its socket.
pub struct ShutdownDeadline{cancel:mpsc::Sender<()>,worker:Option<JoinHandle<()>>}
impl ShutdownDeadline{
 pub(crate) fn start(timeout:Duration,shutdown:impl FnOnce()+Send+'static)->std::io::Result<Self>{
  let(cancel,rx)=mpsc::channel();let worker=std::thread::Builder::new().name("RoomFlow teardown deadline".into()).spawn(move||{if matches!(rx.recv_timeout(timeout),Err(mpsc::RecvTimeoutError::Timeout)){shutdown();}})?;
  Ok(Self{cancel,worker:Some(worker)})
 }
}
impl Drop for ShutdownDeadline{fn drop(&mut self){let _=self.cancel.send(());if let Some(worker)=self.worker.take(){let _=worker.join();}}}
#[cfg(test)]mod tests{
 use super::*;
 #[test]fn roomflow_terminal_deadline_closes_stalled_io_and_is_joined(){let(tx,rx)=mpsc::channel();let deadline=ShutdownDeadline::start(Duration::from_millis(10),move||{let _=tx.send(());}).unwrap();rx.recv_timeout(Duration::from_secs(1)).unwrap();drop(deadline);}
 #[test]fn roomflow_terminal_deadline_is_cancelled_and_joined_after_success(){let(tx,rx)=mpsc::channel();let deadline=ShutdownDeadline::start(Duration::from_secs(1),move||{let _=tx.send(());}).unwrap();drop(deadline);assert!(matches!(rx.try_recv(),Err(mpsc::TryRecvError::Disconnected)));}
}
