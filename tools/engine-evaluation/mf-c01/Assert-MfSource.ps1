#requires -Version 7.0
param([Parameter(Mandatory)][string]$CandidatePath)
$ErrorActionPreference='Stop'
$checks=@{
    'crates/client/src/lib.rs'=@('pub fn stream_audio_buffered_multi','for unit in access_units','build_buffered_audio_block','StreamCommand::SetOffset','let encoder_close_result = encoder.close();')
    'crates/audio-codec/src/lib.rs'=@('mod mf_native;','mod encoded;','MF-C01: MF and FDK backends are mutually exclusive','MF-C01: buffered AAC requires an explicit backend')
    'crates/audio-codec/src/mf_native.rs'=@('AACMFTEncoder','ProcessInput','ProcessOutput','ManuallyDrop::take','sample_time_100ns','validate_mf_user_data')
    'crates/audio-codec/src/mf_backend.rs'=@('mpsc::sync_channel(1)','native.encode','acceptance unknown','parent hard deadline')
    'apps/cli/src/main.rs'=@('if cfg!(feature = "mf-aac")','MF-C01 is compile-only: COM/MF activation and all CLI commands are disabled')
}
foreach($path in $checks.Keys){
    $file=Join-Path $CandidatePath $path
    if(-not (Test-Path -LiteralPath $file)){throw 'Required retained MF/buffered source missing.'}
    $text=[IO.File]::ReadAllText($file)
    foreach($token in $checks[$path]){if(-not $text.Contains($token)){throw "Required retained MF/buffered source contract missing: $path"}}
}
$client=[IO.File]::ReadAllText((Join-Path $CandidatePath 'crates/client/src/lib.rs'))
# R03: this exact tail has no fallible return before ALL receiver cleanup and end state.
# This is a source-shape regression guard, not Rust parsing or runtime cleanup evidence.
$cleanupTail='let encoder_close_result\s*=\s*encoder\.close\(\);\s*info!\("stream finished, tearing down"\);\s*for r in &mut group\s*\{\s*r\.finish\(\);\s*\}\s*if let Some\(s\) = &stats\s*\{\s*s\.mark_ended\(\);\s*\}\s*encoder_close_result\?;\s*Ok\(\(\)\)\s*\}'
if(-not [regex]::IsMatch($client,$cleanupTail)){throw 'R03: receiver cleanup and end state must precede encoder-close error propagation.'}
[pscustomobject]@{retainedBufferedSource=$true;inactiveCli=$true;ownedWorkerSource=$true;cleanupBeforeCloseError=$true;scope='Source shape check tied separately to reviewed Git blobs; active feature graph and actual compile still required.'}
