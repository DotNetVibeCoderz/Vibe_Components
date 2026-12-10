//! OilGas.Net native performance engine.
//!
//! Made by Gravicode Studios, led by Kang Fadhil.
//!
//! Every exported function uses the C ABI, takes raw pointers + lengths, never allocates
//! memory that crosses the boundary, and never lets a panic cross FFI: bodies run under
//! [`guard`] (`catch_unwind`, release profile uses `panic = "unwind"`) and a panic becomes
//! [`OG_ERR_PANIC`]. Status codes: 0 = OK, negative = error.
//!
//! The optional `gpu` cargo feature adds wgpu compute kernels (`og_gpu_*`). The GPU entry points
//! exist in every build and return [`OG_ERR_GPU_UNAVAILABLE`] when the feature is off, no hardware
//! adapter is present, or `OILGAS_DISABLE_GPU=1` is set.

pub mod cfd;
pub mod gpu;
mod gpu_ffi;
pub mod kirchhoff;
pub mod krylov;
pub mod optimizer;
pub mod reservoir;
pub mod seismic;
pub mod thermo;

use std::os::raw::c_char;
use std::panic::{catch_unwind, AssertUnwindSafe};

pub const OG_OK: i32 = 0;
pub const OG_ERR_NULL: i32 = -1;
pub const OG_ERR_ARG: i32 = -2;
pub const OG_ERR_NOCONV: i32 = -3;
/// No usable GPU: built without the `gpu` feature, no hardware adapter, or `OILGAS_DISABLE_GPU=1`.
pub const OG_ERR_GPU_UNAVAILABLE: i32 = -10;
/// The GPU reported an error while running (validation, out of memory, device lost).
pub const OG_ERR_GPU: i32 = -11;
/// A panic was caught at the FFI boundary (indicates invalid input such as out-of-range CSR indices).
pub const OG_ERR_PANIC: i32 = -12;

static VERSION: &[u8] = b"oilgas-native 1.0.0 (Gravicode Studios)\0";

/// Runs an FFI body and converts a panic into [`OG_ERR_PANIC`].
#[inline]
pub(crate) fn guard<F: FnOnce() -> i32>(f: F) -> i32 {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(code) => code,
        Err(_) => OG_ERR_PANIC,
    }
}

/// Returns a static, NUL-terminated version string.
#[no_mangle]
pub extern "C" fn og_version() -> *const c_char {
    VERSION.as_ptr() as *const c_char
}

/// Number of hardware threads the engine may use.
#[no_mangle]
pub extern "C" fn og_thread_count() -> i32 {
    std::thread::available_parallelism().map(|n| n.get() as i32).unwrap_or(1)
}

#[inline]
pub(crate) unsafe fn slice<'a, T>(p: *const T, n: usize) -> Option<&'a [T]> {
    if p.is_null() { None } else { Some(std::slice::from_raw_parts(p, n)) }
}

#[inline]
pub(crate) unsafe fn slice_mut<'a, T>(p: *mut T, n: usize) -> Option<&'a mut [T]> {
    if p.is_null() { None } else { Some(std::slice::from_raw_parts_mut(p, n)) }
}
