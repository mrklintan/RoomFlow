//! Host-owned system capture, excluding only this non-rendering engine tree.
//! Windows build20348+; compiled source is not proof that endpoint mute leaves
//! this capture unchanged. Keep all use on one MTA thread in an owned process.
use std::{marker::PhantomData, rc::Rc, sync::mpsc, time::Duration};
use windows::{core::{implement, Error, HRESULT, Interface, PROPVARIANT, Result}, Win32::{
    Foundation::{CloseHandle, HANDLE, WAIT_OBJECT_0, WAIT_TIMEOUT, E_FAIL},
    Media::Audio::*, System::{Com::*, Threading::*},
}};

// Same ABI as the documented VT_BLOB member of PROPVARIANT. Both backing boxes
// belong to the completion COM object and outlive asynchronous activation.
#[repr(C)]
struct BlobVariant { vt: u16, reserved: [u16; 3], length: u32, data: *const AUDIOCLIENT_ACTIVATION_PARAMS }

#[implement(IActivateAudioInterfaceCompletionHandler, IAgileObject)]
struct Completion {
    result: mpsc::SyncSender<Result<IAudioClient>>,
    _params: Box<AUDIOCLIENT_ACTIVATION_PARAMS>,
    _variant: Box<BlobVariant>,
}
// COM invokes this agile callback on an MTA thread. No STA interface, mutable
// shared pointer, diagnostic payload, or capture/render work is kept here.
impl IAgileObject_Impl for Completion {}
impl IActivateAudioInterfaceCompletionHandler_Impl for Completion {
    fn ActivateCompleted(&self, operation: Option<&IActivateAudioInterfaceAsyncOperation>) -> Result<()> {
        let result = (|| unsafe {
            let operation = operation.ok_or_else(|| Error::from(E_FAIL))?;
            let mut status = HRESULT(0);
            let mut unknown = None;
            operation.GetActivateResult(&mut status, &mut unknown)?;
            status.ok()?;
            unknown.ok_or_else(|| Error::from(E_FAIL))?.cast::<IAudioClient>()
        })();
        let _ = self.result.try_send(result);
        Ok(())
    }
}

struct Mta;
impl Mta {
    fn enter() -> Result<Self> { unsafe { CoInitializeEx(None, COINIT_MULTITHREADED).ok()?; } Ok(Self) }
}
impl Drop for Mta { fn drop(&mut self) { unsafe { CoUninitialize(); } } }
struct Event(HANDLE);
impl Drop for Event { fn drop(&mut self) { unsafe { let _ = CloseHandle(self.0); } } }

// No Debug: captured bytes and device timestamps never become log text.
pub struct Packet { pub pcm_stereo_le: Vec<u8>, pub device_position: u64, pub qpc_100ns: u64 }
pub struct ProcessLoopback {
    client: IAudioClient,
    capture: IAudioCaptureClient,
    event: Event,
    _operation: IActivateAudioInterfaceAsyncOperation,
    _completion: IActivateAudioInterfaceCompletionHandler,
    first_packet: bool,
    poisoned: bool,
    _mta: Mta,
    _same_thread: PhantomData<Rc<()>>,
}
impl ProcessLoopback {
    /// Invoke only in the verified non-rendering RoomFlow engine process.
    /// The UI retains this process's original identity/handle; no arbitrary PID
    /// or UI process tree is accepted as a capture exclusion parameter.
    pub fn start_excluding_self() -> Result<Self> {
        let mta = Mta::enter()?;
        let params = Box::new(AUDIOCLIENT_ACTIVATION_PARAMS {
            ActivationType: AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
            Anonymous: AUDIOCLIENT_ACTIVATION_PARAMS_0 { ProcessLoopbackParams: AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS {
                TargetProcessId: unsafe { GetCurrentProcessId() },
                ProcessLoopbackMode: PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE,
            } },
        });
        let variant = Box::new(BlobVariant { vt: 65, reserved: [0; 3],
            length: std::mem::size_of::<AUDIOCLIENT_ACTIVATION_PARAMS>() as u32, data: &*params });
        const _: () = assert!(std::mem::size_of::<BlobVariant>() == std::mem::size_of::<PROPVARIANT>());
        let variant_ptr = &*variant as *const BlobVariant as *const PROPVARIANT;
        let (tx, rx) = mpsc::sync_channel(1);
        let completion: IActivateAudioInterfaceCompletionHandler = Completion { result: tx, _params: params, _variant: variant }.into();
        let operation = unsafe { ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, &IAudioClient::IID,
            Some(variant_ptr), &completion)? };
        let client = rx.recv_timeout(Duration::from_secs(5)).map_err(|_| Error::from(E_FAIL))??;
        let format = WAVEFORMATEX { wFormatTag: 1, nChannels: 2, nSamplesPerSec: 44100,
            nAvgBytesPerSec: 176400, nBlockAlign: 4, wBitsPerSample: 16, cbSize: 0 };
        let event = Event(unsafe { CreateEventW(None, false, false, None)? });
        unsafe {
            client.Initialize(AUDCLNT_SHAREMODE_SHARED,
                AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK |
                AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                200_000, 0, &format, None)?;
            client.SetEventHandle(event.0)?;
        }
        let capture = unsafe { client.GetService::<IAudioCaptureClient>()? };
        unsafe { client.Start()?; }
        Ok(Self { client, capture, event, _operation: operation, _completion: completion,
            first_packet: true, poisoned: false, _mta: mta, _same_thread: PhantomData })
    }

    /// None means no packet during this bounded wait, never a fabricated PCM
    /// frame. Quiet-clock handling belongs to the host's measured clock policy.
    pub fn next_packet(&mut self) -> Result<Option<Packet>> {
        if self.poisoned { return Err(Error::from(E_FAIL)); }
        let result = self.next_inner();
        if result.is_err() { self.poisoned = true; }
        result
    }
    fn next_inner(&mut self) -> Result<Option<Packet>> {
        unsafe {
            if self.capture.GetNextPacketSize()? == 0 {
                match WaitForSingleObject(self.event.0, 100) {
                    WAIT_OBJECT_0 => {}, WAIT_TIMEOUT => return Ok(None), _ => return Err(Error::from(E_FAIL)),
                }
                if self.capture.GetNextPacketSize()? == 0 { return Ok(None); }
            }
            let mut data = std::ptr::null_mut();let mut frames = 0;let mut flags = 0;
            let mut position = 0;let mut qpc = 0;
            self.capture.GetBuffer(&mut data, &mut frames, &mut flags, Some(&mut position), Some(&mut qpc))?;
            let copied = (|| {
                if frames == 0 || frames > 16384 || (flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR.0 as u32) != 0 ||
                    (!self.first_packet && (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY.0 as u32) != 0) {
                    return Err(Error::from(E_FAIL));
                }
                let count = frames as usize * 4;
                let pcm = if (flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32) != 0 { vec![0u8; count] }
                    else { if data.is_null() {return Err(Error::from(E_FAIL));} std::slice::from_raw_parts(data, count).to_vec() };
                Ok(Packet { pcm_stereo_le: pcm, device_position: position, qpc_100ns: qpc })
            })();
            // Release exactly once even when the packet is rejected. A failure
            // poisons capture and is never answered by resubmitting the buffer.
            self.capture.ReleaseBuffer(frames)?;
            self.first_packet = false;
            copied.map(Some)
        }
    }
}
impl Drop for ProcessLoopback { fn drop(&mut self) { unsafe { let _ = self.client.Stop(); } } }
