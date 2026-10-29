// SPDX-License-Identifier: GPL-3.0-only
// RoomFlow MF-C01 research modification, 2026-10-25. Type-check only; never activate in C01.
use crate::encoded::{fail, sample_time_100ns, validate_mf_user_data, AccessUnit, AacEncoderError, MAX_UNIT_BYTES, MAX_UNITS_PER_SUBMISSION};
use std::{marker::PhantomData, mem::ManuallyDrop, rc::Rc, sync::atomic::AtomicBool};
use windows::{core::IUnknown, Win32::{Media::MediaFoundation::*, System::Com::*}};

const MAX_SILENT_ACCEPTS: u32 = 16;
impl From<windows::core::Error> for AacEncoderError {
    fn from(error: windows::core::Error) -> Self { AacEncoderError("MF operation failed".into(), Some(error.code().0)) }
}

struct ComApartment(PhantomData<Rc<()>>);
impl ComApartment {
    fn new() -> Result<Self, AacEncoderError> {
        unsafe { CoInitializeEx(None, COINIT_MULTITHREADED).ok()?; }
        // Both S_OK and S_FALSE are balanced, and failures never construct this owner.
        Ok(Self(PhantomData))
    }
}
impl Drop for ComApartment { fn drop(&mut self) { unsafe { CoUninitialize(); } } }
struct MfPlatform(crate::shutdown::CheckedShutdown<fn()->Result<(),i32>>);
impl MfPlatform {
    fn new() -> Result<Self, AacEncoderError> {
        unsafe { MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET)?; }
        Ok(Self(crate::shutdown::CheckedShutdown::new(||unsafe { MFShutdown().map_err(|e|e.code().0) })))
    }
    fn shutdown(&mut self) -> Result<(),i32> { self.0.finish() }
}

pub(crate) struct MfSession { mf: MfPlatform, _com: ComApartment }
impl MfSession {
    pub(crate) fn new() -> Result<Self, AacEncoderError> {
        let com = ComApartment::new()?;
        Ok(Self { mf: MfPlatform::new()?, _com: com })
    }
    // Mutable borrow requires every borrowed encoder/decoder/transform to be released first.
    pub(crate) fn shutdown(&mut self) -> Result<(),i32> { self.mf.shutdown() }
}

/// Transform cannot outlive its MF/COM session on this worker.
pub(crate) struct Native<'s> {
    transform: IMFTransform,
    input_id: u32,
    output_id: u32,
    input_info: MFT_INPUT_STREAM_INFO,
    accepted: u64,
    emitted: u64,
    silent_accepts: u32,
    ended: bool,
    pub(crate) timeline: crate::accounting::Timeline,
    _session: PhantomData<&'s MfSession>,
}

impl<'s> Native<'s> {
    pub(crate) fn new(_session: &'s MfSession) -> Result<Self, AacEncoderError> {
        unsafe {
            let transform: IMFTransform = CoCreateInstance(&AACMFTEncoder, None::<&IUnknown>, CLSCTX_INPROC_SERVER)?;
            let (mut inputs, mut outputs) = (0, 0);
            transform.GetStreamCount(&mut inputs, &mut outputs)?;
            if inputs != 1 || outputs != 1 { return Err(fail("unsupported MF stream count")); }
            let (mut input_ids, mut output_ids) = ([0], [0]);
            if let Err(e) = transform.GetStreamIDs(&mut input_ids, &mut output_ids) {
                if e.code().0 != 0x80004001u32 as i32 { return Err(e.into()); }
                input_ids = [0];
                output_ids = [0];
            }
            let (input_id, output_id) = (input_ids[0], output_ids[0]);
            let input = MFCreateMediaType()?;
            input.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
            input.SetGUID(&MF_MT_SUBTYPE, &MFAudioFormat_PCM)?;
            input.SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, 16)?;
            input.SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, 44_100)?;
            input.SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, 2)?;
            input.SetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT, 4)?;
            input.SetUINT32(&MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 176_400)?;
            let output = MFCreateMediaType()?;
            output.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
            output.SetGUID(&MF_MT_SUBTYPE, &MFAudioFormat_AAC)?;
            output.SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, 16)?;
            output.SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, 44_100)?;
            output.SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, 2)?;
            output.SetUINT32(&MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 20_000)?; // documented 160-kbit prototype
            output.SetUINT32(&MF_MT_AAC_PAYLOAD_TYPE, 0)?;
            output.SetUINT32(&MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION, 0x29)?;
            transform.SetOutputType(output_id, &output, 0)?;
            transform.SetInputType(input_id, &input, 0)?;
            validate_pcm(&transform.GetInputCurrentType(input_id)?)?;
            validate_output(&transform.GetOutputCurrentType(output_id)?)?;
            let mut input_info = MFT_INPUT_STREAM_INFO::default();
            transform.GetInputStreamInfo(input_id, &mut input_info)?;
            if input_info.cbSize > 4096 || input_info.cbMaxLookahead > 16 * 4096 || input_info.hnsMaxLatency < 0 { return Err(fail("unsupported MF input buffering")); }
            alignment_mask(input_info.cbAlignment)?;
            transform.ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)?;
            transform.ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)?;
            Ok(Self { transform, input_id, output_id, input_info, accepted: 0, emitted: 0,
                silent_accepts: 0, ended: false, timeline: Default::default(), _session: PhantomData })
        }
    }

    pub(crate) fn encode(&mut self, pcm: &[i16], origin: u64, cancel: &AtomicBool) -> Result<Vec<AccessUnit>, AacEncoderError> {
        if self.ended || pcm.len() != 2048 || origin != self.accepted { return Err(fail("invalid/noncontiguous MF PCM input")); }
        let end = origin.checked_add(1024).ok_or_else(|| fail("MF input position overflow"))?;
        let start_time = sample_time_100ns(origin)?;
        let duration = sample_time_100ns(end)?.checked_sub(start_time).filter(|v| *v > 0).ok_or_else(|| fail("invalid MF sample duration"))?;
        let bytes: Vec<u8> = pcm.iter().flat_map(|s| s.to_le_bytes()).collect();
        let input = unsafe {
            let buffer = MFCreateAlignedMemoryBuffer(4096, alignment_mask(self.input_info.cbAlignment)?)?;
            let locked = BufferLock::new(&buffer)?;
            if locked.max < bytes.len() || locked.pointer.is_null() { return Err(fail("short MF input buffer")); }
            std::ptr::copy_nonoverlapping(bytes.as_ptr(), locked.pointer, bytes.len());
            locked.finish()?;
            buffer.SetCurrentLength(4096)?;
            let sample = MFCreateSample()?;
            sample.AddBuffer(&buffer)?;
            sample.SetSampleTime(start_time)?;
            sample.SetSampleDuration(duration)?;
            sample
        };
        // input remains owned and unmodified across NOTACCEPTING; never resubmit after success.
        let mut units = Vec::new();
        crate::pump::submit(cancel, 4, |submit| {
            let accepted = if submit {
                match unsafe { self.transform.ProcessInput(self.input_id, &input, 0) } {
                    Ok(()) => { self.accepted = end; true },
                    Err(e) if e.code() == MF_E_NOTACCEPTING => false,
                    Err(e) => return Err(e.into()),
                }
            } else { false };
            let before = units.len();
            let needs_input = self.pull_one(&mut units)?;
            Ok(crate::pump::Step { accepted, needs_input, produced: units.len() > before })
        })?;
        self.silent_accepts = if units.is_empty() { self.silent_accepts + 1 } else { 0 };
        if self.silent_accepts > MAX_SILENT_ACCEPTS { return Err(fail("MF priming/input buffering bound exceeded")); }
        Ok(units)
    }

    /// true means NEED_MORE_INPUT. Every successful sample becomes exactly one AccessUnit.
    fn pull_one(&mut self, units: &mut Vec<AccessUnit>) -> Result<bool, AacEncoderError> {
        unsafe {
            let info = self.transform.GetOutputStreamInfo(self.output_id)?;
            if info.dwFlags & MFT_OUTPUT_STREAM_LAZY_READ.0 as u32 != 0 { return Err(fail("MF lazy-read output could discard input")); }
            let provides = info.dwFlags & MFT_OUTPUT_STREAM_PROVIDES_SAMPLES.0 as u32 != 0;
            let can_provide = info.dwFlags & MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES.0 as u32 != 0;
            if info.cbSize as usize > MAX_UNIT_BYTES { return Err(fail("MF output allocation limit")); }
            let sample = if provides || (can_provide && info.cbSize == 0) { None } else {
                if info.cbSize == 0 { return Err(fail("MF caller allocation size missing")); }
                let sample = MFCreateSample()?;
                sample.AddBuffer(&MFCreateAlignedMemoryBuffer(info.cbSize, alignment_mask(info.cbAlignment)?)?)?;
                Some(sample)
            };
            let mut output = OutputSlot(MFT_OUTPUT_DATA_BUFFER { dwStreamID: self.output_id,
                pSample: ManuallyDrop::new(sample), dwStatus: 0, pEvents: ManuallyDrop::new(None) });
            let mut status = 0;
            let result = self.transform.ProcessOutput(0, std::slice::from_mut(&mut output.0), &mut status);
            match result {
                Err(e) if e.code() == MF_E_TRANSFORM_NEED_MORE_INPUT => return Ok(true),
                Err(e) if e.code() == MF_E_TRANSFORM_STREAM_CHANGE => return Err(fail("MF output stream/format change rejected")),
                Err(e) => return Err(e.into()),
                Ok(()) => {},
            }
            if output.0.pEvents.is_some() { return Err(fail("unexpected MF output events rejected and released")); }
            let incomplete = MFT_OUTPUT_DATA_BUFFER_INCOMPLETE.0 as u32;
            if status != 0 || output.0.dwStatus & !incomplete != 0 { return Err(fail("unsupported MF output status/format change")); }
            if let Some(sample) = output.take_sample() {
                if units.len() == MAX_UNITS_PER_SUBMISSION { return Err(fail("MF access-unit queue bound exceeded")); }
                let total = sample.GetTotalLength()? as usize;
                let count = sample.GetBufferCount()?;
                if total == 0 || total > MAX_UNIT_BYTES || count == 0 || count > 16 { return Err(fail("invalid MF output sample size/buffers")); }
                // Merge buffers of THIS sample only, never distinct compressed samples.
                let buffer = sample.ConvertToContiguousBuffer()?;
                let locked = BufferLock::new(&buffer)?;
                if locked.current != total || locked.pointer.is_null() { return Err(fail("MF sample buffer length mismatch")); }
                let payload = std::slice::from_raw_parts(locked.pointer, total).to_vec();
                locked.finish()?;
                self.timeline.accept(sample.GetSampleTime()?, sample.GetSampleDuration()?, 1024)?;
                units.push(AccessUnit { payload, encoded_origin_samples: self.emitted.checked_mul(1024).ok_or_else(|| fail("MF output position overflow"))?,
                    input_accepted_through: self.accepted, native_time_100ns: sample.GetSampleTime().ok(), priming_samples: None });
                self.emitted = self.emitted.checked_add(1).ok_or_else(|| fail("MF unit counter overflow"))?;
            }
            Ok(false) // including INCOMPLETE: keep pulling, bounded by the caller's pump budget
        }
    }

    pub(crate) fn finish(&mut self, cancel: &AtomicBool) -> Result<(), AacEncoderError> {
        unsafe {
            self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0)?;
            self.transform.ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, 0)?;
        }
        let mut tail = Vec::new();
        crate::pump::drain(cancel, || self.pull_one(&mut tail))?;
        unsafe { self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0)?; }
        self.ended = true;
        Ok(()) // This unused backend scaffold discards its final Stop tail; the probe retains it.

    }
}
impl Drop for Native<'_> {
    fn drop(&mut self) { if !self.ended { unsafe { let _ = self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0); } } }
}

fn alignment_mask(alignment: u32) -> Result<u32, AacEncoderError> {
    if alignment == 0 { return Ok(0); }
    if !alignment.is_power_of_two() || alignment > 65_536 { return Err(fail("invalid MF buffer alignment")); }
    Ok(alignment - 1)
}

unsafe fn validate_pcm(media: &IMFMediaType) -> Result<(), AacEncoderError> {
    if media.GetGUID(&MF_MT_MAJOR_TYPE)? != MFMediaType_Audio || media.GetGUID(&MF_MT_SUBTYPE)? != MFAudioFormat_PCM ||
        media.GetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND)? != 44100 || media.GetUINT32(&MF_MT_AUDIO_NUM_CHANNELS)? != 2 ||
        media.GetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE)? != 16 || media.GetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT)? != 4 ||
        media.GetUINT32(&MF_MT_AUDIO_AVG_BYTES_PER_SECOND)? != 176400 {
        return Err(fail("negotiated PCM type differs from S16LE/44100/stereo"));
    }
    Ok(())
}

unsafe fn validate_output(media: &IMFMediaType) -> Result<(), AacEncoderError> {
    if media.GetGUID(&MF_MT_MAJOR_TYPE)? != MFMediaType_Audio || media.GetGUID(&MF_MT_SUBTYPE)? != MFAudioFormat_AAC || media.GetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND)? != 44100 || media.GetUINT32(&MF_MT_AUDIO_NUM_CHANNELS)? != 2 || media.GetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE)? != 16 || media.GetUINT32(&MF_MT_AUDIO_AVG_BYTES_PER_SECOND)? != 20000 || media.GetUINT32(&MF_MT_AAC_PAYLOAD_TYPE)? != 0 || media.GetUINT32(&MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION)? != 0x29 {
        return Err(fail("MF did not retain required prototype format"));
    }
    let size = media.GetBlobSize(&MF_MT_USER_DATA)? as usize;
    if size > 1024 { return Err(fail("MF format metadata bound")); }
    let mut blob = vec![0; size];
    let mut actual = 0;
    media.GetBlob(&MF_MT_USER_DATA, &mut blob, Some(&mut actual))?;
    if actual as usize != size { return Err(fail("MF metadata size changed")); }
    validate_mf_user_data(&blob)
}

/// Never clone/transmute the generated output record: its references require exactly one release.
struct OutputSlot(MFT_OUTPUT_DATA_BUFFER);
impl OutputSlot {
    unsafe fn take_sample(&mut self) -> Option<IMFSample> {
        let sample = ManuallyDrop::take(&mut self.0.pSample);
        self.0.pSample = ManuallyDrop::new(None);
        sample
    }
}
impl Drop for OutputSlot {
    fn drop(&mut self) { unsafe { ManuallyDrop::drop(&mut self.0.pSample); ManuallyDrop::drop(&mut self.0.pEvents); } }
}

struct BufferLock<'a> { buffer: &'a IMFMediaBuffer, pointer: *mut u8, max: usize, current: usize, locked: bool }
impl<'a> BufferLock<'a> {
    unsafe fn new(buffer: &'a IMFMediaBuffer) -> Result<Self, AacEncoderError> {
        let (mut pointer, mut max, mut current) = (std::ptr::null_mut(), 0, 0);
        buffer.Lock(&mut pointer, Some(&mut max), Some(&mut current))?;
        let lock = Self { buffer, pointer, max: max as usize, current: current as usize, locked: true };
        if current > max { return Err(fail("MF current length exceeds capacity")); }
        Ok(lock)
    }
    unsafe fn finish(mut self) -> Result<(), AacEncoderError> { self.locked = false; self.buffer.Unlock()?; Ok(()) }
}
impl Drop for BufferLock<'_> { fn drop(&mut self) { if self.locked { unsafe { let _ = self.buffer.Unlock(); } } } }

include!("decoder.inc.rs");
