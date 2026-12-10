//! OilGas.Net native performance engine.
//!
//! Made by Gravicode Studios, led by Kang Fadhil.
//!
//! Every exported function uses the C ABI, takes raw pointers + lengths, never allocates
//! memory that crosses the boundary, and never panics across FFI (panic = "abort" in release,
//! and all inputs are validated). Status codes: 0 = OK, negative = error.

pub mod cfd;
pub mod optimizer;
pub mod reservoir;
pub mod seismic;
pub mod thermo;

use std::os::raw::c_char;

pub const OG_OK: i32 = 0;
pub const OG_ERR_NULL: i32 = -1;
pub const OG_ERR_ARG: i32 = -2;
pub const OG_ERR_NOCONV: i32 = -3;

static VERSION: &[u8] = b"oilgas-native 1.0.0 (Gravicode Studios)\0";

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
