// SPDX-License-Identifier: GPL-3.0-only
use std::sync::atomic::{AtomicBool, Ordering};
use crate::encoded::{fail, AacEncoderError};

pub(crate) const MAX_STEPS: usize = 64;
pub(crate) struct Step {
    pub accepted: bool,
    pub needs_input: bool,
    pub produced: bool,
}

// The callback performs at most one ProcessInput (only if requested) and one ProcessOutput.
// Native samples remain retained by its caller. A successful submission is never retried.
pub(crate) fn submit(cancel: &AtomicBool, no_progress_limit: usize,
    mut step: impl FnMut(bool) -> Result<Step, AacEncoderError>) -> Result<(), AacEncoderError> {
    let (mut accepted, mut idle) = (false, 0);
    for _ in 0..MAX_STEPS {
        if cancel.load(Ordering::Acquire) { return Err(fail("codec pump cancelled")); }
        let next = step(!accepted)?;
        if accepted && next.accepted { return Err(fail("codec input accepted twice")); }
        accepted |= next.accepted;
        if accepted && next.needs_input { return Ok(()); }
        if !accepted && next.needs_input && !next.produced {
            idle += 1;
            if idle >= no_progress_limit { return Err(fail("codec NOTACCEPTING/NEED_MORE_INPUT without progress")); }
        } else { idle = 0; }
    }
    Err(fail("codec submission pump bound exceeded"))
}

pub(crate) fn drain(cancel: &AtomicBool, mut pull: impl FnMut() -> Result<bool, AacEncoderError>) -> Result<(), AacEncoderError> {
    for _ in 0..MAX_STEPS {
        if cancel.load(Ordering::Acquire) { return Err(fail("codec drain cancelled")); }
        if pull()? { return Ok(()); }
    }
    Err(fail("codec drain pump bound exceeded"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn notaccepting_pulls_output_then_accepts_once_and_drains_without_resubmitting() {
        let mut requested = Vec::new();
        let result = submit(&AtomicBool::new(false), 4, |input| {
            requested.push(input);
            Ok(match requested.len() {
                1 => Step { accepted: false, needs_input: false, produced: true },
                2 => Step { accepted: true, needs_input: false, produced: true },
                _ => Step { accepted: false, needs_input: true, produced: false },
            })
        });
        assert!(result.is_ok()); assert_eq!(requested, vec![true, true, false]);
    }

    #[test]
    fn stalled_rejected_input_and_infinite_output_are_bounded() {
        for (needs_input, expected) in [(true, 4), (false, MAX_STEPS)] {
            let mut calls = 0;
            let result = submit(&AtomicBool::new(false), 4, |_| {
                calls += 1; Ok(Step { accepted: false, needs_input, produced: !needs_input })
            });
            assert!(result.is_err()); assert_eq!(calls, expected);
        }
        let mut calls = 0;
        assert!(drain(&AtomicBool::new(false), || { calls += 1; Ok(false) }).is_err());
        assert_eq!(calls, MAX_STEPS);
    }

    #[test]
    fn cancellation_or_original_native_failure_stops_without_another_attempt() {
        let cancel = AtomicBool::new(false); let mut calls = 0;
        assert!(submit(&cancel, 4, |_| {
            calls += 1; cancel.store(true, Ordering::Release);
            Ok(Step { accepted: true, needs_input: false, produced: true })
        }).is_err()); assert_eq!(calls, 1);
        let mut calls = 0;
        let result = drain(&AtomicBool::new(false), || { calls += 1; Err(AacEncoderError("private native error".into(), Some(-1))) });
        match result { Err(error) => assert_eq!(error.1, Some(-1)), _ => panic!("native error suppressed") }
        assert_eq!(calls, 1);
        let mut calls = 0;
        assert!(drain(&AtomicBool::new(true), || { calls += 1; Ok(true) }).is_err()); assert_eq!(calls, 0);
    }

    #[test]
    fn need_more_input_after_one_accept_is_a_valid_priming_submission() {
        let mut calls = 0;
        assert!(submit(&AtomicBool::new(false), 4, |input| {
            calls += 1; assert!(input); Ok(Step { accepted: true, needs_input: true, produced: false })
        }).is_ok()); assert_eq!(calls, 1);
    }
}
