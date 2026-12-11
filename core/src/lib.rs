//! Cadabra's shared core: the logic the Mac app (Swift) and the Windows app (C#) must decide the same way.
//! It never touches the system: the apps send events in and do what comes back. See docs/rust-core.md.

pub mod dictation;
pub mod text;
pub mod ffi;
pub mod keys;
pub mod corrector;
pub mod hotwords;
pub mod learned;
pub mod pieces;
pub mod memory;
pub mod onnx;

pub const VERSION: &str = env!("CARGO_PKG_VERSION");
