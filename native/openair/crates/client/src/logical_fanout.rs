//! Bounded nonblocking per-room fanout. A stalled queue loses only its room.
use std::sync::{Arc,mpsc,atomic::{AtomicBool,Ordering}};
#[derive(Debug, PartialEq, Eq)]
pub(crate) enum SubmitError { Full, Closed }

pub(crate) struct LogicalQueue<T>{tx:mpsc::SyncSender<Arc<T>>,active:Arc<AtomicBool>}
impl<T> LogicalQueue<T>{
    pub fn new(capacity:usize)->(Self,mpsc::Receiver<Arc<T>>,Arc<AtomicBool>){
        let(tx,rx)=mpsc::sync_channel(capacity);let active=Arc::new(AtomicBool::new(true));
        (Self{tx,active:active.clone()},rx,active)
    }
    pub fn submit(&self,value:Arc<T>) -> Result<(), SubmitError> {
        if !self.active() { return Err(SubmitError::Closed); }
        self.tx.try_send(value).map_err(|error| {
            self.deactivate();
            match error {
                mpsc::TrySendError::Full(_) => SubmitError::Full,
                mpsc::TrySendError::Disconnected(_) => SubmitError::Closed,
            }
        })
    }
    pub fn active(&self)->bool{self.active.load(Ordering::Acquire)}
    pub fn deactivate(&self){self.active.store(false,Ordering::Release);}
}
#[cfg(test)]mod tests{
    use super::*;
    #[test]fn a_stalled_room_does_not_block_the_remaining_timeline(){
        let(stalled,_held,_)=LogicalQueue::new(2);let(healthy,rx,_)=LogicalQueue::new(2);
        let started=std::time::Instant::now();
        for sequence in 0..10000{
            let pcm=Arc::new((sequence,[100i16,-100]));
            let _=stalled.submit(pcm.clone());healthy.submit(pcm).unwrap();
            let actual=rx.recv_timeout(std::time::Duration::from_secs(1)).unwrap();assert_eq!(actual.0,sequence);assert_eq!(actual.1,[100,-100]);
        }
        assert!(!stalled.active());assert!(healthy.active());assert!(started.elapsed()<std::time::Duration::from_secs(1));
    }
    #[test]fn a_disconnected_stereo_worker_is_not_reconnected(){
        let(queue,receiver,_)=LogicalQueue::new(8);drop(receiver);
        assert_eq!(queue.submit(Arc::new(1)), Err(SubmitError::Closed));assert!(!queue.active());assert_eq!(queue.submit(Arc::new(2)), Err(SubmitError::Closed));
    }
}
