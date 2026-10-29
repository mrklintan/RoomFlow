// SPDX-License-Identifier: GPL-3.0-only
#[cfg(any(not(feature = "mf-aac"), feature = "fdk-aac", not(target_os = "windows")))]
compile_error!("Only Windows MF is supported; no alternate backend/fallback.");
pub mod protocol;
pub mod inert_policy;
pub mod probe;
#[allow(dead_code)] mod encoded;
#[allow(dead_code, unused_mut)] mod mf_backend;
mod mf_native;

mod shutdown;
mod accounting;
mod pump;
