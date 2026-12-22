//! Pure offline Rust engine vendored from `uriva/retype` v0.3.4 (MIT) with a C ABI (`ffi`)
//! for Cotabby for Windows. Network, tray, daemon, report, and update modules are intentionally
//! omitted so all inference remains strictly local.

pub mod context_lm;
pub mod detector;
pub mod detector_space_ctx;
pub mod detector_switch;
pub mod detector_typo;
pub mod ffi;
pub mod keyboard_align;
pub mod keycodes;
pub mod neural_lm;
pub mod npy;
pub mod typo_model;
pub mod wordfreq;
