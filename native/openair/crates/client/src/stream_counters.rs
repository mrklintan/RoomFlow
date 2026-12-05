//! Ephemeral scalar signal/transport diagnostics, never PCM or media hashes.
#[derive(Default,Clone,Copy)]
pub(crate) struct StreamCounters {pub input_frames:u64,pub nonzero_samples:u64,pub peak:u16,pub encoded_units:u64,pub sent_units:u64,pub sent_bytes:u64}
impl StreamCounters{
    pub fn observe(&mut self,pcm:&[i16]){
        self.input_frames=self.input_frames.saturating_add((pcm.len()/2)as u64);
        self.nonzero_samples=self.nonzero_samples.saturating_add(pcm.iter().filter(|sample|**sample!=0).count()as u64);
        self.peak=self.peak.max(pcm.iter().map(|sample|sample.unsigned_abs()).max().unwrap_or(0));
    }
}
#[cfg(test)]mod tests{
 use super::*;
 #[test]fn silence_and_signal_are_distinct_without_retaining_pcm(){let mut counts=StreamCounters::default();counts.observe(&[0;2048]);assert_eq!(counts.input_frames,1024);assert_eq!(counts.nonzero_samples,0);counts.observe(&[-32768,12,0,1]);assert_eq!(counts.input_frames,1026);assert_eq!(counts.nonzero_samples,3);assert_eq!(counts.peak,32768);assert_eq!(counts.encoded_units,0);assert_eq!(counts.sent_units,0);}
}
