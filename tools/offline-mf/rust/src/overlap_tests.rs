// SPDX-License-Identifier: GPL-3.0-only
// Pure signed-overlap regression matrix; never constructs codecs, sessions or native owners.
use super::{alignment, correlation};

const PAIRS: [(usize, usize); 4] = [(0, 0), (1, 1), (0, 1), (1, 0)];
const OFFSETS: [i32; 7] = [-8192, -37, -1, 0, 1, 37, 8192];

fn pcm(frames: usize, seed: u32) -> Vec<u8> {
    let (mut l, mut r) = (seed, seed ^ 0x373F373E);
    let (mut x, mut y) = (0i32, 0i32);
    let mut bytes = Vec::with_capacity(frames * 4);
    for _ in 0..frames {
        l ^= l << 13; l ^= l >> 17; l ^= l << 5;
        r ^= r << 13; r ^= r >> 17; r ^= r << 5;
        x = (7 * x + if l & 1 == 0 { -6000 } else { 6000 }) / 8;
        y = (7 * y + if r & 1 == 0 { -6000 } else { 6000 }) / 8;
        bytes.extend_from_slice(&(x as i16).to_le_bytes());
        bytes.extend_from_slice(&(y as i16).to_le_bytes());
    }
    bytes
}

fn sample(frame: &[u8], channel: usize) -> f64 {
    i16::from_le_bytes([frame[channel * 2], frame[channel * 2 + 1]]) as f64
}

// Independent oracle: enumerate ALL input frames, filter each mapped output index.
// No production interval/end-bound calculation is reused, including for support.
fn oracle(input: &[u8], output: &[u8], a: usize, b: usize, lag: i32, step: usize) -> (f64, usize) {
    let (mut xy, mut xx, mut yy) = (0.0, 0.0, 0.0);
    let mut support = 0;
    for (i, frame) in input.chunks_exact(4).enumerate() {
        let mapped = i as i64 + i64::from(lag);
        if mapped < 0 { continue; }
        let Some(other) = output.chunks_exact(4).nth(mapped as usize) else { continue; };
        if support % step == 0 {
            let x = sample(frame, a); let y = sample(other, b);
            xy += x * y; xx += x * x; yy += y * y;
        }
        support += 1;
    }
    let minimum = 1024.max((input.len() / 4).min(output.len() / 4) / 2);
    let score = if support < minimum || xx == 0.0 || yy == 0.0 { 0.0 } else { xy / (xx * yy).sqrt() };
    (score, support)
}

fn shifted(input: &[u8], frames: usize, lag: i32) -> Vec<u8> {
    // Nonoverlapping prefix/tail uses independent PCM so accidentally including it changes scores.
    let mut output = pcm(frames, 0xACE02468);
    for (i, frame) in input.chunks_exact(4).enumerate() {
        let j = i as i64 + i64::from(lag);
        if j >= 0 && j < frames as i64 { output[j as usize * 4..j as usize * 4 + 4].copy_from_slice(frame); }
    }
    output
}

fn assert_fixed_lag(input: &[u8], output: &[u8], lag: i32) {
    for (a, b) in PAIRS {
        for step in [64, 4, 1] {
            let expected = oracle(input, output, a, b, lag, step).0;
            let actual = correlation(input, output, a, b, lag, step);
            assert!((actual - expected).abs() < 1e-12,
                "fixed lag: input={} output={} channels={a}/{b} lag={lag} step={step}: actual={actual} oracle={expected}", input.len()/4, output.len()/4);
        }
    }
}

fn checked_alignment(input: &[u8], output: &[u8]) -> [(f64, i32); 4] {
    let mut scores = [(0.0, 0); 4];
    for (index, (a, b)) in PAIRS.into_iter().enumerate() {
        let (actual, lag) = alignment(input, output, a, b);
        assert!((-8192..=8192).contains(&lag));
        let (expected, _) = oracle(input, output, a, b, lag, 1);
        assert!((actual - expected).abs() < 1e-12,
            "selected lag: input={} output={} channels={a}/{b} lag={lag}: actual={actual} oracle={expected}", input.len()/4, output.len()/4);
        scores[index] = (actual, lag);
    }
    scores
}

fn candidate(scores: [(f64, i32); 4], input_frames: usize, decoded_frames: usize) -> bool {
    scores[0].0 >= 0.80 && scores[1].0 >= 0.80 &&
    scores[0].0 - scores[2].0.abs() >= 0.20 && scores[1].0 - scores[3].0.abs() >= 0.20 &&
    (scores[0].1 - scores[1].1).abs() <= 1 &&
    decoded_frames + 8192 >= input_frames && decoded_frames <= input_frames + 16384
}

fn corrupt_overlap_end(input: &[u8], output: &mut [u8], lag: i32, tail: bool) -> usize {
    let mapped: Vec<usize> = input.chunks_exact(4).enumerate().filter_map(|(i, _)| {
        let j = i as i64 + i64::from(lag);
        (j >= 0 && j < output.len() as i64 / 4).then_some(j as usize)
    }).collect();
    let count = mapped.len().min(8192);
    let chosen = if tail { &mapped[mapped.len()-count..] } else { &mapped[..count] };
    for &j in chosen {
        for c in 0..2 {
            let at = j * 4 + c * 2;
            let x = i16::from_le_bytes([output[at], output[at+1]]);
            let replacement = if x >= 0 { -32767i16 } else { 32767i16 };
            output[at..at+2].copy_from_slice(&replacement.to_le_bytes());
        }
    }
    count
}

#[test]
fn clean_shorter_equal_longer_both_signed_boundary_and_interior_offsets_match_oracle() {
    let input = pcm(24576, 0x13579BDF); let mut layouts = 0;
    for frames in [16384, 24576, 32768, 40960] {
        for lag in OFFSETS {
            let output = shifted(&input, frames, lag);
            assert_fixed_lag(&input, &output, lag);
            let scores = checked_alignment(&input, &output);
            assert!(candidate(scores, input.len()/4, frames), "clean length={frames} lag={lag}: {scores:?}");
            assert_eq!(scores[0].1, lag); assert_eq!(scores[1].1, lag);
            assert!(scores[0].0 > 0.999999 && scores[1].0 > 0.999999);
            layouts += 1;
        }
    }
    assert_eq!(layouts, 28);
    println!("clean matrix: {layouts} length/lag layouts, 112 selected channel pairs, 336 fixed-lag stage scores; all positive controls retained");
}

#[test]
fn corrupted_overlap_head_and_tail_matrix_matches_oracle_and_rejects_candidate() {
    let input = pcm(24576, 0x13579BDF); let mut layouts = 0;
    for frames in [16384, 24576, 32768, 40960] {
        for lag in OFFSETS {
            for tail in [false, true] {
                let mut output = shifted(&input, frames, lag);
                assert_eq!(corrupt_overlap_end(&input, &mut output, lag, tail), 8192);
                assert_fixed_lag(&input, &output, lag);
                let scores = checked_alignment(&input, &output);
                assert!(!candidate(scores, input.len()/4, frames), "corrupted length={frames} lag={lag} tail={tail}: {scores:?}");
                layouts += 1;
            }
        }
    }
    assert_eq!(layouts, 56);
    println!("corruption matrix: {layouts} length/lag/head-or-tail layouts, 224 selected pairs, 672 fixed-lag stage scores; all rejected");
}

#[test]
fn exact_reviewer_shorter_negative_boundary_omitted_tail_cannot_false_pass() {
    let input = pcm(122880, 0x13579BDF);
    let mut output = input[8192 * 4..].to_vec();
    assert_eq!(output.len()/4, 114688);
    assert_eq!(corrupt_overlap_end(&input, &mut output, -8192, true), 8192);
    assert_fixed_lag(&input, &output, -8192);
    let (left, left_count) = oracle(&input, &output, 0, 0, -8192, 1);
    let (right, right_count) = oracle(&input, &output, 1, 1, -8192, 1);
    assert_eq!((left_count, right_count), (114688, 114688));
    assert!((left - -0.05470803181189817).abs() < 1e-12);
    assert!((right - -0.04757642524313414).abs() < 1e-12);
    let scores = checked_alignment(&input, &output);
    assert!(!candidate(scores, 122880, 114688));
    println!("reviewer omitted-tail case: 114688 valid pairs, full oracle L/R={left}/{right}, actual selected={scores:?}, candidate=false");
}

#[test]
fn minimum_support_empty_and_one_frame_boundaries_match_enumerated_policy() {
    for (input_frames, output_frames) in [(0,0), (4096,0), (0,4096), (4096,1023), (4096,1024), (4096,4096)] {
        let input = pcm(input_frames, 0x13579BDF);
        for lag in [-8192, -2049, -2048, -1, 0, 1, 2048, 2049, 8192] {
            let output = shifted(&input, output_frames, lag);
            assert_fixed_lag(&input, &output, lag);
        }
    }
    let input = pcm(4096, 0x13579BDF);
    assert_eq!(correlation(&input, &shifted(&input,4096,2049),0,0,2049,1),0.0); // 2047 < half support
    assert_eq!(correlation(&input, &shifted(&input,4096,2048),0,0,2048,1),1.0); // exactly half
    assert_eq!(correlation(&input, &shifted(&input,1024,1),0,0,1,1),0.0); // 1023 < absolute minimum
    assert_eq!(correlation(&input, &shifted(&input,1024,0),0,0,0,1),1.0); // exactly 1024
    println!("support matrix: 54 length/lag layouts, 648 fixed-lag channel/stage scores; original minimum support retained");
}
