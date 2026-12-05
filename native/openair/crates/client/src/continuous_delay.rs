//! Per-logical-receiver PCM delay. Both read heads advance at the original
//! sample rate; a 50 ms crossfade changes offset without pitch resampling,
//! inserting silence, pausing input, resetting an encoder or changing timestamps.
//! A transition can briefly color/attenuate phase-opposed material. It is not a
//! claim of transparent time stretching or measured receiver/listening support.
//! This module contains no OS, codec, network, clock or transport calls.

const BLOCK_FRAMES: usize = 1024;
const CHANNELS: usize = 2;
const HISTORY_FRAMES: usize = 44_100 + BLOCK_FRAMES + 2;
const FADE_FRAMES: u32 = 2205;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum DelayError {
    InvalidDelay,
    InvalidBlock,
    TimelineOverflow,
    CommandGenerationOverflow,
    HistoryUnavailable,
}

pub struct DelayBlock {
    pub pcm_stereo: Vec<i16>,
    /// Last completely settled offset, not a claim that a pending target applied.
    pub applied_ms: u16,
    pub settled: bool,
}

#[derive(Clone, Copy)]
struct Transition {
    from_ms: u16,
    to_ms: u16,
    progress: u32,
}

pub struct ContinuousDelay {
    history: Vec<[i16; CHANNELS]>,
    written: u64,
    applied_ms: u16,
    requested_ms: u16,
    generation: u64,
    transition: Option<Transition>,
    startup_padding: bool,
}

impl Default for ContinuousDelay {
    fn default() -> Self { Self::new() }
}

impl ContinuousDelay {
    pub fn new() -> Self {
        Self { history: vec![[0; CHANNELS]; HISTORY_FRAMES], written: 0,
            applied_ms: 0, requested_ms: 0, generation: 0, transition: None, startup_padding: false }
    }

    /// Configure the starting offset before any stream samples. Negative-time
    /// input is silence only during initial priming; no old audio is replayed
    /// to establish a preselected initial offset. Live requests still wait for
    /// real history and never fade into missing past samples.
    pub fn with_initial_delay(milliseconds: u16) -> Result<Self, DelayError> {
        if milliseconds > 1000 || milliseconds % 5 != 0 { return Err(DelayError::InvalidDelay); }
        let mut delay = Self::new();
        delay.applied_ms = milliseconds;
        delay.requested_ms = milliseconds;
        delay.startup_padding = true;
        Ok(delay)
    }

    /// Store one latest target. An already audible crossfade finishes before
    /// starting the latest target, avoiding an abrupt reset of its waveform.
    pub fn set_target(&mut self, milliseconds: u16) -> Result<u64, DelayError> {
        if milliseconds > 1000 || milliseconds % 5 != 0 { return Err(DelayError::InvalidDelay); }
        let generation = self.generation.checked_add(1).ok_or(DelayError::CommandGenerationOverflow)?;
        self.requested_ms = milliseconds;
        self.generation = generation;
        Ok(generation)
    }

    /// Cancel only this target generation. Return continuously to the last
    /// settled value; a stale cancellation must not override a newer command.
    pub fn cancel_target(&mut self, generation: u64) -> Result<bool, DelayError> {
        if generation != self.generation { return Ok(false); }
        self.set_target(self.applied_ms)?;
        Ok(true)
    }

    pub fn requested_ms(&self) -> u16 { self.requested_ms }
    pub fn applied_ms(&self) -> u16 { self.applied_ms }

    /// Accept/produce exactly one 1024-frame interleaved stereo block. History
    /// is always bounded. Early requests wait for real past input instead of
    /// fading to synthetic startup silence when that history does not exist.
    pub fn process_block(&mut self, input: &[i16]) -> Result<DelayBlock, DelayError> {
        if input.len() != BLOCK_FRAMES * CHANNELS { return Err(DelayError::InvalidBlock); }
        let start = self.written;
        let end = start.checked_add(BLOCK_FRAMES as u64).ok_or(DelayError::TimelineOverflow)?;
        for (index, stereo) in input.chunks_exact(CHANNELS).enumerate() {
            let slot = ((start + index as u64) % HISTORY_FRAMES as u64) as usize;
            self.history[slot] = [stereo[0], stereo[1]];
        }
        self.written = end;
        let mut pcm_stereo = Vec::with_capacity(BLOCK_FRAMES * CHANNELS);
        for index in 0..BLOCK_FRAMES {
            let position = start + index as u64;
            if self.transition.is_none() && self.applied_ms != self.requested_ms &&
                position >= half_frames(self.requested_ms).div_ceil(2) as u64 {
                self.transition = Some(Transition { from_ms: self.applied_ms,
                    to_ms: self.requested_ms, progress: 0 });
            }
            let sample = if let Some(mut transition) = self.transition {
                let from = self.read(position, transition.from_ms)?;
                let to = self.read(position, transition.to_ms)?;
                let weight = f64::from(transition.progress) / f64::from(FADE_FRAMES - 1);
                let mixed = [from[0] * (1.0 - weight) + to[0] * weight,
                    from[1] * (1.0 - weight) + to[1] * weight];
                transition.progress += 1;
                if transition.progress == FADE_FRAMES {
                    self.applied_ms = transition.to_ms;
                    self.transition = None;
                } else { self.transition = Some(transition); }
                mixed
            } else { self.read(position, self.applied_ms)? };
            for channel in sample {
                pcm_stereo.push(channel.round().clamp(f64::from(i16::MIN), f64::from(i16::MAX)) as i16);
            }
        }
        Ok(DelayBlock { pcm_stereo, applied_ms: self.applied_ms,
            settled: self.transition.is_none() && self.applied_ms == self.requested_ms })
    }

    fn read(&self, position: u64, milliseconds: u16) -> Result<[f64; CHANNELS], DelayError> {
        // Every permitted 5 ms step is exactly 441 half-frames at 44100 Hz.
        let half = half_frames(milliseconds);
        let newer = position.checked_sub(u64::from(half / 2));
        let a = self.historical(newer)?;
        if half % 2 == 0 { return Ok([f64::from(a[0]), f64::from(a[1])]); }
        let b = self.historical(position.checked_sub(u64::from(half / 2) + 1))?;
        Ok([(f64::from(a[0]) + f64::from(b[0])) * 0.5,
            (f64::from(a[1]) + f64::from(b[1])) * 0.5])
    }

    fn historical(&self, index: Option<u64>) -> Result<[i16; CHANNELS], DelayError> {
        match index {
            Some(index) => self.sample(index),
            None if self.startup_padding => Ok([0; CHANNELS]),
            None => Err(DelayError::HistoryUnavailable),
        }
    }

    fn sample(&self, index: u64) -> Result<[i16; CHANNELS], DelayError> {
        if index >= self.written || index < self.written.saturating_sub(HISTORY_FRAMES as u64) {
            return Err(DelayError::HistoryUnavailable);
        }
        Ok(self.history[(index % HISTORY_FRAMES as u64) as usize])
    }
}

fn half_frames(milliseconds: u16) -> u32 { u32::from(milliseconds / 5) * 441 }

#[cfg(test)]
mod tests {
    use super::*;

    fn block(start: usize, source: impl Fn(usize) -> [i16; 2]) -> Vec<i16> {
        (start..start + BLOCK_FRAMES).flat_map(source).collect()
    }
    fn warm(delay: &mut ContinuousDelay, source: impl Fn(usize) -> [i16; 2] + Copy) -> usize {
        let blocks = 45;
        for index in 0..blocks { delay.process_block(&block(index * BLOCK_FRAMES, source)).unwrap(); }
        blocks * BLOCK_FRAMES
    }

    #[test]
    fn zero_delay_is_bit_exact_and_invalid_commands_do_not_change_state() {
        let mut delay = ContinuousDelay::new();
        assert_eq!(delay.set_target(7), Err(DelayError::InvalidDelay));
        assert_eq!(delay.set_target(1005), Err(DelayError::InvalidDelay));
        assert!(matches!(delay.process_block(&[1, 2]), Err(DelayError::InvalidBlock)));
        for n in 0..8 {
            let input = block(n * BLOCK_FRAMES, |i| [i as i16, !(i as i16)]);
            let result = delay.process_block(&input).unwrap();
            assert_eq!(result.pcm_stereo, input);
            assert_eq!(result.applied_ms, 0);
            assert!(result.settled);
        }
    }

    #[test]
    fn preselected_initial_delay_positions_the_first_impulse_without_replaying_audio() {
        let mut delay = ContinuousDelay::with_initial_delay(5).unwrap();
        let input = block(0, |index| if index == 0 { [10000, -10000] } else { [0, 0] });
        let output = delay.process_block(&input).unwrap();
        assert!(output.settled);
        assert_eq!(output.applied_ms, 5);
        let impulses: Vec<_> = output.pcm_stereo.chunks_exact(2).enumerate()
            .filter(|(_, pair)| *pair != [0, 0]).map(|(index, pair)| (index, pair[0], pair[1])).collect();
        assert_eq!(impulses, vec![(220, 5000, -5000), (221, 5000, -5000)]);
    }

    #[test]
    fn early_maximum_request_waits_for_real_history_without_fading_to_zeros() {
        let mut delay = ContinuousDelay::new();
        delay.set_target(1000).unwrap();
        let constant = block(0, |_| [1234, -2345]);
        for index in 0..50 {
            let result = delay.process_block(&constant).unwrap();
            assert_eq!(result.pcm_stereo, constant);
            if index < 43 { assert!(!result.settled); assert_eq!(result.applied_ms, 0); }
        }
        assert_eq!(delay.applied_ms(), 1000);
        assert_eq!(delay.history.len(), HISTORY_FRAMES);
    }

    #[test]
    fn five_ms_uses_exact_half_sample_delay_and_identical_stereo_trajectory() {
        fn ramp(i: usize) -> [i16; 2] { let value = (i % 12000) as i16 - 6000; [value, -value] }
        let mut delay = ContinuousDelay::new();
        let mut position = warm(&mut delay, ramp);
        delay.set_target(5).unwrap();
        for _ in 0..3 { delay.process_block(&block(position, ramp)).unwrap(); position += BLOCK_FRAMES; }
        let result = delay.process_block(&block(position, ramp)).unwrap();
        assert!(result.settled);
        assert_eq!(result.applied_ms, 5);
        for index in 0..BLOCK_FRAMES {
            let earlier = ramp(position + index - 221);
            let later = ramp(position + index - 220);
            for channel in 0..2 {
                let expected = ((f64::from(earlier[channel]) + f64::from(later[channel])) / 2.0).round() as i16;
                assert_eq!(result.pcm_stereo[index * 2 + channel], expected);
            }
            assert_eq!(result.pcm_stereo[index * 2], -result.pcm_stereo[index * 2 + 1]);
        }
    }

    #[test]
    fn latest_target_wins_and_stale_cancel_cannot_replace_it() {
        let mut delay = ContinuousDelay::new();
        let mut position = warm(&mut delay, |_| [2000, -2000]);
        let first = delay.set_target(1000).unwrap();
        delay.process_block(&block(position, |_| [2000, -2000])).unwrap(); position += BLOCK_FRAMES;
        let latest = delay.set_target(5).unwrap();
        assert!(latest > first);
        assert!(!delay.cancel_target(first).unwrap());
        for _ in 0..6 {
            let result = delay.process_block(&block(position, |_| [2000, -2000])).unwrap(); position += BLOCK_FRAMES;
            assert!(result.pcm_stereo.chunks_exact(2).all(|v| v == [2000, -2000]));
        }
        assert_eq!(delay.applied_ms(), 5);
        assert_eq!(delay.requested_ms(), 5);
    }

    #[test]
    fn cancellation_returns_continuously_to_last_settled_offset() {
        let mut delay = ContinuousDelay::new();
        let mut position = warm(&mut delay, |_| [1000, -1000]);
        let command = delay.set_target(500).unwrap();
        let pending = delay.process_block(&block(position, |_| [1000, -1000])).unwrap(); position += BLOCK_FRAMES;
        assert!(!pending.settled);
        assert_eq!(pending.applied_ms, 0);
        assert!(delay.cancel_target(command).unwrap());
        for _ in 0..6 {
            let result = delay.process_block(&block(position, |_| [1000, -1000])).unwrap(); position += BLOCK_FRAMES;
            assert!(result.pcm_stereo.chunks_exact(2).all(|v| v == [1000, -1000]));
        }
        assert_eq!(delay.applied_ms(), 0);
        assert_eq!(delay.requested_ms(), 0);
    }

    #[test]
    fn settled_maximum_delay_preserves_channel_impulses_across_ring_wraps() {
        let mut delay = ContinuousDelay::new();
        delay.set_target(1000).unwrap();
        let left_at = 90000;
        let right_at = 92000;
        let mut found = Vec::new();
        for index in 0..150 {
            let position = index * BLOCK_FRAMES;
            let result = delay.process_block(&block(position, |i| [if i == left_at { 12345 } else { 0 },
                if i == right_at { -12345 } else { 0 }])).unwrap();
            for (frame, pair) in result.pcm_stereo.chunks_exact(2).enumerate() {
                if pair != [0, 0] { found.push((position + frame, pair[0], pair[1])); }
            }
        }
        assert_eq!(found, vec![(left_at + 44100, 12345, 0), (right_at + 44100, 0, -12345)]);
        assert_eq!(delay.history.len(), HISTORY_FRAMES);
    }

    #[test]
    fn transitions_in_both_directions_have_no_step_click_or_stereo_phase_split() {
        fn sine(i: usize) -> [i16; 2] {
            let sample = (12000.0 * (i as f64 * 440.0 * std::f64::consts::TAU / 44100.0).sin()).round() as i16;
            [sample, -sample]
        }
        let mut delay = ContinuousDelay::new();
        let mut position = warm(&mut delay, sine);
        let mut previous = sine(position - 1)[0];
        for target in [5, 1000, 15, 0] {
            delay.set_target(target).unwrap();
            for _ in 0..5 {
                let result = delay.process_block(&block(position, sine)).unwrap(); position += BLOCK_FRAMES;
                for pair in result.pcm_stereo.chunks_exact(2) {
                    assert_eq!(pair[0], -pair[1]);
                    assert!((i32::from(pair[0]) - i32::from(previous)).abs() < 800);
                    previous = pair[0];
                }
            }
            assert_eq!(delay.applied_ms(), target);
        }
    }
}
