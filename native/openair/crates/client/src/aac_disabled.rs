// SPDX-License-Identifier: GPL-3.0-only
// RoomFlow research modification, 2026-10-25. No receiver/source work in disabled APIs.
use super::*;

pub const AAC_DISABLED: &str = "AAC/buffered audio is disabled in this ALAC-only compile research build";

#[allow(unused_variables)]
pub fn stream_audio_buffered(addr: SocketAddr, device_id: &str, source: &mut dyn AudioSource, volume_db: Option<f32>) -> Result<(), Box<dyn std::error::Error>> {
    Err(AAC_DISABLED.into())
}

#[allow(unused_variables)]
pub fn stream_audio_buffered_with_latency(addr: SocketAddr, device_id: &str, source: &mut dyn AudioSource, volume_db: Option<f32>, latency_ms: u64) -> Result<(), Box<dyn std::error::Error>> {
    Err(AAC_DISABLED.into())
}

#[allow(unused_variables)]
pub fn stream_audio_buffered_multi(targets: &[GroupTarget], source: &mut dyn AudioSource, volume_db: Option<f32>, latency_ms: u64, volume_rx: Option<std::sync::mpsc::Receiver<f32>>, metadata_rx: Option<std::sync::mpsc::Receiver<NowPlaying>>, stats: Option<Arc<StreamStats>>) -> Result<(), Box<dyn std::error::Error>> {
    Err(AAC_DISABLED.into())
}
