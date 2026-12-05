// SPDX-License-Identifier: GPL-3.0-only
// RoomFlow MF-C01 compile-only research, 2026-10-25. CLI activation is forbidden.
use crate::encoded::{fail, AccessUnit, AacEncoderError};
use crate::mf_native::Native;
use std::sync::{mpsc::{self, Receiver, SyncSender}, Arc, atomic::{AtomicBool, Ordering}};
use std::thread::JoinHandle;
use std::time::Duration;

const RESPONSE_LIMIT: Duration = Duration::from_secs(2);
enum Command {
    Encode { pcm: Vec<i16>, origin: u64, reply: SyncSender<Result<Vec<AccessUnit>, AacEncoderError>> },
    Stop,
}

pub(crate) struct Backend {
    commands: Option<SyncSender<Command>>,
    cancel: Arc<AtomicBool>,
    done: Receiver<Result<(), AacEncoderError>>,
    thread: Option<JoinHandle<()>>,
    closed: bool,
    completion: Option<Result<(), AacEncoderError>>,
}

impl Backend {
    pub(crate) fn new() -> Result<Self, AacEncoderError> {
        let (commands, input) = mpsc::sync_channel(1);
        let (ready_tx, ready_rx) = mpsc::sync_channel(1);
        let (done_tx, done) = mpsc::sync_channel(1);
        let cancel = Arc::new(AtomicBool::new(false));
        let worker_cancel = Arc::clone(&cancel);
        // No COM pointer crosses this boundary. Only the owning MTA thread creates/releases it.
        let thread = std::thread::Builder::new().name("mf-c01-encoder".into()).spawn(move || {
            let result = run(input, worker_cancel, ready_tx);
            // run has released Native/MF/COM before completion acknowledgement.
            let _ = done_tx.send(result);
        }).map_err(|e| fail(e.to_string()))?;
        let backend = Self { commands: Some(commands), cancel, done, thread: Some(thread), closed: false, completion: None };
        match ready_rx.recv_timeout(RESPONSE_LIMIT) {
            Ok(Ok(())) => Ok(backend),
            Ok(Err(e)) => { backend.cancel.store(true, Ordering::Release); Err(e) },
            Err(_) => { backend.cancel.store(true, Ordering::Release); Err(fail("MF initialization timeout; activation remains unaccepted")) }
        }
    }

    pub(crate) fn encode(&mut self, samples: &[i16], origin: u64) -> Result<Vec<AccessUnit>, AacEncoderError> {
        if self.closed || samples.len() != 2048 { return Err(fail("invalid/closed MF submission")); }
        let (reply, response) = mpsc::sync_channel(1);
        let command = Command::Encode { pcm: samples.to_vec(), origin, reply };
        if self.commands.as_ref().ok_or_else(|| fail("MF worker closed"))?.try_send(command).is_err() {
            self.closed = true;
            self.cancel.store(true, Ordering::Release);
            return Err(fail("MF command queue full/disconnected; submission not accepted"));
        }
        match response.recv_timeout(RESPONSE_LIMIT) {
            Ok(result) => { if result.is_err() { self.closed = true; self.cancel.store(true, Ordering::Release); } result },
            Err(_) => {
                self.closed = true;
                self.cancel.store(true, Ordering::Release);
                // Acceptance is unknown. Never retry this submission or accept another block.
                Err(fail("MF reply deadline; acceptance unknown, encoder poisoned"))
            }
        }
    }

    pub(crate) fn close(&mut self) -> Result<(), AacEncoderError> {
        if let Some(result) = &self.completion { return result.clone(); }
        self.closed = true;
        if let Some(sender) = self.commands.take() {
            if sender.try_send(Command::Stop).is_err() { self.cancel.store(true, Ordering::Release); }
        }
        match self.done.recv_timeout(RESPONSE_LIMIT) {
            Ok(result) => { self.completion = Some(result.clone()); result },
            Err(_) => { self.cancel.store(true, Ordering::Release); Err(fail("MF cleanup deadline; native call may still be blocked")) }
        }
    }
}

#[cfg(test)]
mod close_tests {
    use super::*;
    // Synthetic channels only. Backend::new/Native::new/MF/COM are never called.
    #[test]
    fn repeated_close_reuses_observed_completion_and_sends_one_stop() {
        let (commands, input) = mpsc::sync_channel(1);
        let (done_tx, done) = mpsc::sync_channel(1);
        done_tx.send(Ok(())).unwrap();
        let mut backend = Backend { commands: Some(commands), cancel: Arc::new(AtomicBool::new(false)),
            done, thread: None, closed: false, completion: None };
        assert!(backend.close().is_ok()); assert!(backend.close().is_ok());
        assert!(matches!(input.try_recv(), Ok(Command::Stop)));
        assert!(matches!(input.try_recv(), Err(mpsc::TryRecvError::Disconnected)));
    }
    #[test]
    fn repeated_close_preserves_final_failure_instead_of_consuming_completion_twice() {
        let (commands, _input) = mpsc::sync_channel(1);
        let (done_tx, done) = mpsc::sync_channel(1);
        done_tx.send(Err(fail("synthetic final cleanup failure"))).unwrap();
        let mut backend = Backend { commands: Some(commands), cancel: Arc::new(AtomicBool::new(false)),
            done, thread: None, closed: false, completion: None };
        assert_eq!(backend.close().unwrap_err().to_string(), "AAC encoder error: synthetic final cleanup failure");
        assert_eq!(backend.close().unwrap_err().to_string(), "AAC encoder error: synthetic final cleanup failure");
    }
}

impl Drop for Backend {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Release);
        self.commands.take();
        if let Some(thread) = self.thread.take() {
            if thread.is_finished() { let _ = thread.join(); }
            // Otherwise drop only the handle. The worker retains/releases its own COM lifetime.
            // Cancellation DOES NOT interrupt a synchronous native call. Before any activation,
            // an owned disposable helper with a parent hard deadline is a separate mandatory gate.
        }
    }
}

fn run(input: Receiver<Command>, cancel: Arc<AtomicBool>, ready: SyncSender<Result<(), AacEncoderError>>) -> Result<(), AacEncoderError> {
    let mut native = match Native::new() {
        Ok(native) => native,
        Err(e) => { let _ = ready.send(Err(e)); return Err(fail("MF startup failed")); }
    };
    if ready.send(Ok(())).is_err() { return Err(fail("MF owner abandoned initialization")); }
    while !cancel.load(Ordering::Acquire) {
        match input.recv_timeout(Duration::from_millis(50)) {
            Ok(Command::Encode { pcm, origin, reply }) => {
                let result = native.encode(&pcm, origin, &cancel);
                let failed = result.is_err();
                if reply.send(result).is_err() || failed { return Err(fail("MF submission failed/abandoned")); }
            }
            Ok(Command::Stop) => return native.finish(&cancel),
            Err(mpsc::RecvTimeoutError::Timeout) => {},
            Err(mpsc::RecvTimeoutError::Disconnected) => return Ok(()),
        }
    }
    Err(fail("MF worker cancelled; no native-interruption guarantee"))
}
