// SPDX-License-Identifier: GPL-3.0-only
// RoomFlow MF-C01 research modification, 2026-10-25. Compile only; no activation accepted.
pub const AAC_FRAMES_PER_PACKET: usize = 1024;
pub const MAX_UNITS_PER_SUBMISSION: usize = 8;
pub const MAX_UNIT_BYTES: usize = 65_536;

#[derive(Debug, thiserror::Error)]
#[error("AAC encoder error: {0}")]
pub struct AacEncoderError(pub(crate) String, pub(crate) Option<i32>);

pub(crate) fn fail(message: impl Into<String>) -> AacEncoderError {
    AacEncoderError(message.into(), None)
}

/// An individual compressed access unit, never a concatenation of output samples.
// Intentionally no Debug implementation: encoded payload bytes are never diagnostic text.
pub struct AccessUnit {
    pub payload: Vec<u8>,
    /// Compressed-stream position. NOT a proven audible PCM origin before priming is measured.
    pub encoded_origin_samples: u64,
    pub input_accepted_through: u64,
    pub native_time_100ns: Option<i64>,
    pub priming_samples: Option<u32>,
}

/// Cumulative rational timestamp conversion; no repeated block-duration rounding.
pub fn sample_time_100ns(position: u64) -> Result<i64, AacEncoderError> {
    let ticks = u128::from(position).checked_mul(10_000_000).ok_or_else(|| fail("timestamp overflow"))? / 44_100;
    i64::try_from(ticks).map_err(|_| fail("timestamp out of range"))
}

/// Only the documented canonical raw LC/44100/stereo/1024 form is accepted by this prototype.
pub(crate) fn validate_mf_user_data(data: &[u8]) -> Result<(), AacEncoderError> {
    if data.len() != 14 { return Err(fail("unsupported HEAAC suffix/ASC length")); }
    let word = |i| u16::from_le_bytes([data[i], data[i + 1]]);
    if word(0) != 0 || word(2) != 0x29 || word(4) != 0 || word(6) != 0 || data[8..12] != [0; 4] {
        return Err(fail("unsupported raw AAC header suffix"));
    }
    // AOT=2, frequency-index=4, channel-config=2, frameLength/dependsOnCore/extension=0.
    if data[12..] != [0x12, 0x10] { return Err(fail("ASC is not canonical LC/44100/stereo/1024")); }
    Ok(())
}

#[cfg(all(feature = "fdk-aac", not(feature = "mf-aac")))]
use crate::fdk_backend::Backend;
#[cfg(all(feature = "mf-aac", not(feature = "fdk-aac"), target_os = "windows"))]
use crate::mf_backend::Backend;

pub struct AacEncoder {
    backend: Backend,
    submitted_samples: u64,
    emitted_units: u64,
    poisoned: bool,
}

impl AacEncoder {
    pub fn new() -> Result<Self, AacEncoderError> {
        Ok(Self { backend: Backend::new()?, submitted_samples: 0, emitted_units: 0, poisoned: false })
    }

    pub fn close(&mut self) -> Result<(), AacEncoderError> {
        self.poisoned = true;
        self.backend.close()
    }

    /// One bounded PCM submission, zero or several independent encoded access units.
    pub fn encode(&mut self, samples: &[i16]) -> Result<Vec<AccessUnit>, AacEncoderError> {
        if self.poisoned || samples.len() != AAC_FRAMES_PER_PACKET * 2 {
            return Err(fail("closed/poisoned encoder or invalid PCM block"));
        }
        let origin = self.submitted_samples;
        self.submitted_samples = origin.checked_add(1024).ok_or_else(|| fail("input position overflow"))?;
        let result = self.backend.encode(samples, origin);
        let units = match result {
            Ok(units) => units,
            Err(error) => { self.poisoned = true; return Err(error); }
        };
        if units.len() > MAX_UNITS_PER_SUBMISSION { self.poisoned = true; return Err(fail("output queue limit")); }
        for unit in &units {
            let expected = self.emitted_units.checked_mul(1024).ok_or_else(|| fail("output position overflow"))?;
            if unit.payload.is_empty() || unit.payload.len() > MAX_UNIT_BYTES || unit.encoded_origin_samples != expected || unit.input_accepted_through > self.submitted_samples {
                self.poisoned = true;
                return Err(fail("invalid access unit or accounting"));
            }
            self.emitted_units = self.emitted_units.checked_add(1).ok_or_else(|| fail("output count overflow"))?;
        }
        Ok(units)
    }
}
