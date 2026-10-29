// SPDX-License-Identifier: GPL-3.0-only
// Pure accounting shared by the real codec and nonnative counterexamples.
use crate::encoded::{fail, sample_time_100ns, AacEncoderError};

#[derive(Default)]
pub(crate) struct Timeline {
    pub frames: u64,
    pub samples: u32,
    pub first: Option<i64>,
    pub end: i64,
}

impl Timeline {
    pub fn accept(&mut self, time: i64, duration: i64, frames: u64) -> Result<(), AacEncoderError> {
        if frames == 0 || frames > 16384 || duration <= 0 {
            return Err(fail("invalid native sample framing"));
        }
        let end_frames = self.frames.checked_add(frames).ok_or_else(|| fail("frame overflow"))?;
        let first = self.first.unwrap_or(time);
        let expected = first.checked_add(sample_time_100ns(self.frames)?).ok_or_else(|| fail("time overflow"))?;
        let expected_end = first.checked_add(sample_time_100ns(end_frames)?).ok_or_else(|| fail("time overflow"))?;
        let end = time.checked_add(duration).ok_or_else(|| fail("time overflow"))?;
        // Two 100ns ticks cover rational rounding, never a missing/duplicated PCM frame.
        if (i128::from(time) - i128::from(expected)).abs() > 2 ||
            (i128::from(end) - i128::from(expected_end)).abs() > 2 {
            return Err(fail("native sample time gap/overlap/duration"));
        }
        self.first = Some(first);
        self.end = end;
        self.frames = end_frames;
        self.samples += 1;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rational_timeline_counts_full_frames_with_measured_negative_priming_origin() {
        let mut t = Timeline::default();
        for i in 0..128 {
            let a = sample_time_100ns(i * 1024).unwrap();
            let b = sample_time_100ns((i + 1) * 1024).unwrap();
            t.accept(a - 232200, b - a, 1024).unwrap();
        }
        assert_eq!(t.frames, 131072);
        assert_eq!(t.samples, 128);
        assert_eq!(t.first, Some(-232200));
    }

    #[test]
    fn missing_duplicate_reordered_and_misframed_samples_fail_without_repair() {
        for time in [0, 464399, -232199] {
            let mut t = Timeline::default();
            t.accept(0, 232199, 1024).unwrap();
            assert!(t.accept(time, 232200, 1024).is_err());
            assert_eq!(t.frames, 1024);
        }
        for (duration, frames) in [(0, 1024), (232199, 0), (232199, 2048), (232199, 16385), (i64::MAX, 1024)] {
            assert!(Timeline::default().accept(0, duration, frames).is_err());
        }
    }

    #[test]
    fn rounding_cannot_accumulate_into_a_false_continuous_timeline() {
        let mut t = Timeline::default();
        assert!((0..128).any(|i| t.accept(i * 232199, 232199, 1024).is_err()));
    }
}
