// SPDX-License-Identifier: GPL-3.0-only
// RoomFlow MF-C01 research modification, 2026-10-25; retains original FDK 256-kbit control.
use crate::encoded::{fail, AccessUnit, AacEncoderError, MAX_UNITS_PER_SUBMISSION};

pub(crate) struct Backend {
    inner: fdk_aac::enc::Encoder,
    accepted: u64,
    emitted: u64,
}

impl Backend {
    pub(crate) fn close(&mut self) -> Result<(), AacEncoderError> { Ok(()) }
    pub(crate) fn new() -> Result<Self, AacEncoderError> {
        let inner = fdk_aac::enc::Encoder::new(fdk_aac::enc::EncoderParams {
            bit_rate: fdk_aac::enc::BitRate::Cbr(256_000), sample_rate: 44100,
            transport: fdk_aac::enc::Transport::Raw, channels: fdk_aac::enc::ChannelMode::Stereo,
            audio_object_type: fdk_aac::enc::AudioObjectType::Mpeg4LowComplexity,
        }).map_err(|e| fail(e.to_string()))?;
        Ok(Self { inner, accepted: 0, emitted: 0 })
    }

    pub(crate) fn encode(&mut self, samples: &[i16], origin: u64) -> Result<Vec<AccessUnit>, AacEncoderError> {
        if origin != self.accepted { return Err(fail("noncontiguous FDK input")); }
        let mut units = Vec::new();
        let mut consumed = 0usize;
        for _ in 0..32 {
            if consumed == samples.len() { return Ok(units); }
            let mut bytes = [0u8; 4096];
            let info = self.inner.encode(&samples[consumed..], &mut bytes).map_err(|e| fail(e.to_string()))?;
            if info.input_consumed > samples.len() - consumed || info.input_consumed % 2 != 0 || info.output_size > bytes.len() {
                return Err(fail("invalid FDK progress"));
            }
            consumed += info.input_consumed;
            self.accepted = origin.checked_add((consumed / 2) as u64).ok_or_else(|| fail("FDK position overflow"))?;
            if info.output_size > 0 {
                if units.len() == MAX_UNITS_PER_SUBMISSION { return Err(fail("FDK unit queue limit")); }
                units.push(AccessUnit { payload: bytes[..info.output_size].to_vec(),
                    encoded_origin_samples: self.emitted.checked_mul(1024).ok_or_else(|| fail("FDK output overflow"))?,
                    input_accepted_through: self.accepted, native_time_100ns: None, priming_samples: None });
                self.emitted = self.emitted.checked_add(1).ok_or_else(|| fail("FDK count overflow"))?;
            }
            if info.input_consumed == 0 && info.output_size == 0 { return Err(fail("FDK made no progress; input retained until failure")); }
        }
        Err(fail("FDK progress limit"))
    }
}
