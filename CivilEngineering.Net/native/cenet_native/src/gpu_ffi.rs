//! C ABI of the GPU kernels. These functions exist in every build; without the `gpu` cargo feature
//! (or without a usable adapter) they return `STATUS_GPU_UNAVAILABLE`. The message of the last
//! failure on the calling thread is available through [`cenet_gpu_last_error`].

use std::cell::RefCell;
use std::ffi::c_void;
use std::slice;

use crate::gpu::{self, AdapterDescription, GpuError, SolveStats};
use crate::{guard, STATUS_BUFFER_TOO_SMALL, STATUS_GPU_ERROR, STATUS_GPU_UNAVAILABLE, STATUS_INVALID_ARGUMENT, STATUS_NOT_CONVERGED, STATUS_NULL_POINTER, STATUS_OK};

thread_local! {
    static LAST_ERROR: RefCell<String> = const { RefCell::new(String::new()) };
}

fn set_error(message: impl Into<String>) {
    let m = message.into();
    LAST_ERROR.with(|e| *e.borrow_mut() = m);
}

#[allow(dead_code)]
fn fail(e: GpuError) -> i32 {
    let code = match &e {
        GpuError::Unavailable(_) => STATUS_GPU_UNAVAILABLE,
        GpuError::Invalid(_) => STATUS_INVALID_ARGUMENT,
        GpuError::Device(_) => STATUS_GPU_ERROR,
        GpuError::NotConverged(_) => STATUS_NOT_CONVERGED,
    };
    set_error(e.to_string());
    code
}

/// Adapter description with a fixed-size, NUL-terminated UTF-8 name.
#[repr(C)]
pub struct CenetGpuAdapter {
    pub name: [u8; 256],
    /// 0 none, 1 Vulkan, 2 Metal, 3 DX12, 4 OpenGL, 5 browser WebGPU.
    pub backend: i32,
    /// 0 other, 1 integrated, 2 discrete, 3 virtual, 4 CPU (software).
    pub device_type: i32,
    pub vendor: u32,
    pub device: u32,
    pub max_buffer_size: u64,
    pub max_storage_binding: u64,
    /// 1 for the adapter the kernels use.
    pub selected: i32,
    pub reserved: i32,
}

/// Statistics of a GPU solve.
#[repr(C)]
pub struct CenetGpuSolveStats {
    pub outer_iterations: i32,
    pub inner_iterations: i32,
    pub relative_residual: f64,
}

fn write_adapter(d: &AdapterDescription, out: &mut CenetGpuAdapter) {
    out.name = [0u8; 256];
    let bytes = d.name.as_bytes();
    let mut len = bytes.len().min(255);
    while len > 0 && !d.name.is_char_boundary(len) {
        len -= 1;
    }
    out.name[..len].copy_from_slice(&bytes[..len]);
    out.backend = d.backend;
    out.device_type = d.device_type;
    out.vendor = d.vendor;
    out.device = d.device;
    out.max_buffer_size = d.max_buffer_size;
    out.max_storage_binding = d.max_storage_binding;
    out.selected = d.selected as i32;
    out.reserved = 0;
}

#[allow(dead_code)]
fn write_stats(s: &SolveStats, out: *mut CenetGpuSolveStats) {
    if !out.is_null() {
        unsafe {
            *out = CenetGpuSolveStats {
                outer_iterations: s.outer_iterations,
                inner_iterations: s.inner_iterations,
                relative_residual: s.relative_residual,
            };
        }
    }
}

/// Creates the shared GPU device on first call. `STATUS_OK` means the GPU kernels can run.
#[no_mangle]
pub extern "C" fn cenet_gpu_probe() -> i32 {
    guard(|| match gpu::probe() {
        Ok(()) => STATUS_OK,
        Err(m) => {
            set_error(m);
            STATUS_GPU_UNAVAILABLE
        }
    })
}

/// Copies the last GPU error message of the calling thread (UTF-8, not NUL-terminated) into
/// `buffer`. `*out_len` receives the full length; `STATUS_BUFFER_TOO_SMALL` when it does not fit.
///
/// # Safety
/// `buffer` must hold `capacity` bytes (or be null with capacity 0).
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_last_error(buffer: *mut u8, capacity: i32, out_len: *mut i32) -> i32 {
    guard(|| {
        if out_len.is_null() {
            return STATUS_NULL_POINTER;
        }
        LAST_ERROR.with(|e| {
            let e = e.borrow();
            let bytes = e.as_bytes();
            *out_len = bytes.len() as i32;
            if bytes.is_empty() {
                return STATUS_OK;
            }
            if buffer.is_null() || capacity < bytes.len() as i32 {
                return STATUS_BUFFER_TOO_SMALL;
            }
            slice::from_raw_parts_mut(buffer, bytes.len()).copy_from_slice(bytes);
            STATUS_OK
        })
    })
}

/// Describes the adapter the kernels use.
///
/// # Safety
/// `out` must point to a writable `CenetGpuAdapter`.
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_adapter(out: *mut CenetGpuAdapter) -> i32 {
    guard(|| {
        if out.is_null() {
            return STATUS_NULL_POINTER;
        }
        match gpu::selected_adapter() {
            Ok(d) => {
                write_adapter(&d, &mut *out);
                STATUS_OK
            }
            Err(m) => {
                set_error(m);
                STATUS_GPU_UNAVAILABLE
            }
        }
    })
}

/// Lists every adapter visible to Vulkan, Metal and DX12 (software adapters included).
/// `*out_count` receives the number found; `STATUS_BUFFER_TOO_SMALL` when `capacity` is smaller.
///
/// # Safety
/// `out` must hold `capacity` entries (or be null with capacity 0).
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_enumerate(out: *mut CenetGpuAdapter, capacity: i32, out_count: *mut i32) -> i32 {
    guard(|| {
        if out_count.is_null() {
            return STATUS_NULL_POINTER;
        }
        let list = gpu::enumerate_adapters();
        *out_count = list.len() as i32;
        if list.is_empty() {
            return STATUS_OK;
        }
        if out.is_null() || capacity < list.len() as i32 {
            return STATUS_BUFFER_TOO_SMALL;
        }
        let dst = slice::from_raw_parts_mut(out, list.len());
        for (d, o) in list.iter().zip(dst.iter_mut()) {
            write_adapter(d, o);
        }
        STATUS_OK
    })
}

/// Uploads a symmetric positive-definite CSR matrix (full or lower triangle; entries above the
/// diagonal are ignored) for GPU PCG solves. Release with [`cenet_gpu_spd_free`].
///
/// # Safety
/// `row_ptr` holds n + 1 ints, `col_idx`/`values` `row_ptr[n]` entries; `out_handle` is writable.
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_spd_create(
    n: i32,
    row_ptr: *const i32,
    col_idx: *const i32,
    values: *const f64,
    out_handle: *mut *mut c_void,
) -> i32 {
    guard(|| {
        if out_handle.is_null() {
            return STATUS_NULL_POINTER;
        }
        *out_handle = std::ptr::null_mut();
        let Some((_n, _rp, _ci, _v)) = crate::csr(n, row_ptr, col_idx, values) else { return STATUS_INVALID_ARGUMENT };
        #[cfg(feature = "gpu")]
        {
            match gpu::SpdGpuSolver::new(_n, _rp, _ci, _v) {
                Ok(s) => {
                    *out_handle = Box::into_raw(Box::new(s)) as *mut c_void;
                    STATUS_OK
                }
                Err(e) => fail(e),
            }
        }
        #[cfg(not(feature = "gpu"))]
        {
            if let Err(m) = gpu::probe() {
                set_error(m);
            }
            STATUS_GPU_UNAVAILABLE
        }
    })
}

/// Solves `nrhs` column-major right-hand sides with GPU PCG + f64 iterative refinement until
/// `‖b − A·x‖₂ ≤ tolerance·‖b‖₂`. On `STATUS_NOT_CONVERGED`, `x` holds the best iterate and
/// `out_stats` (nullable) the achieved residual.
///
/// # Safety
/// `handle` must be live; `rhs` and `x` hold `n * nrhs` doubles and do not alias.
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_spd_solve(
    handle: *const c_void,
    rhs: *const f64,
    x: *mut f64,
    nrhs: i32,
    tolerance: f64,
    max_outer: i32,
    out_stats: *mut CenetGpuSolveStats,
) -> i32 {
    guard(|| {
        if handle.is_null() || rhs.is_null() || x.is_null() {
            return STATUS_NULL_POINTER;
        }
        if nrhs < 0 || !(tolerance > 0.0) || max_outer < 1 {
            return STATUS_INVALID_ARGUMENT;
        }
        #[cfg(feature = "gpu")]
        {
            let s = &*(handle as *const gpu::SpdGpuSolver);
            let len = s.n() * nrhs as usize;
            let b = slice::from_raw_parts(rhs, len);
            let xs = slice::from_raw_parts_mut(x, len);
            match s.solve(b, xs, nrhs as usize, tolerance, max_outer as usize) {
                Ok(st) => {
                    write_stats(&st, out_stats);
                    STATUS_OK
                }
                Err(GpuError::NotConverged(st)) => {
                    write_stats(&st, out_stats);
                    fail(GpuError::NotConverged(st))
                }
                Err(e) => fail(e),
            }
        }
        #[cfg(not(feature = "gpu"))]
        {
            let _ = out_stats;
            STATUS_GPU_UNAVAILABLE
        }
    })
}

/// Releases a solver from [`cenet_gpu_spd_create`]. Null is ignored.
///
/// # Safety
/// `handle` must come from [`cenet_gpu_spd_create`] and not be used afterwards.
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_spd_free(handle: *mut c_void) {
    if handle.is_null() {
        return;
    }
    #[cfg(feature = "gpu")]
    {
        let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| drop(Box::from_raw(handle as *mut gpu::SpdGpuSolver))));
    }
}

/// Creates a D2Q9 lattice on the GPU. `solid` holds nx·ny bytes (non-zero = obstacle), row-major
/// with x fastest. Parameters are in lattice units; `smagorinsky` is C_s (0 = plain BGK).
///
/// # Safety
/// `solid` must hold `nx * ny` bytes; `out_handle` must be writable.
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_lbm_create(
    nx: i32,
    ny: i32,
    solid: *const u8,
    inlet_velocity: f64,
    relaxation_time: f64,
    smagorinsky: f64,
    out_handle: *mut *mut c_void,
) -> i32 {
    guard(|| {
        if out_handle.is_null() || solid.is_null() {
            return STATUS_NULL_POINTER;
        }
        *out_handle = std::ptr::null_mut();
        if nx < 3 || ny < 3 {
            return STATUS_INVALID_ARGUMENT;
        }
        let _mask = slice::from_raw_parts(solid, nx as usize * ny as usize);
        #[cfg(feature = "gpu")]
        {
            match gpu::LbmGpu::new(nx as usize, ny as usize, _mask, inlet_velocity, relaxation_time, smagorinsky) {
                Ok(l) => {
                    *out_handle = Box::into_raw(Box::new(l)) as *mut c_void;
                    STATUS_OK
                }
                Err(e) => fail(e),
            }
        }
        #[cfg(not(feature = "gpu"))]
        {
            let _ = (inlet_velocity, relaxation_time, smagorinsky);
            if let Err(m) = gpu::probe() {
                set_error(m);
            }
            STATUS_GPU_UNAVAILABLE
        }
    })
}

/// Advances a GPU lattice by `steps` time steps.
///
/// # Safety
/// `handle` must be live.
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_lbm_step(handle: *const c_void, steps: i32) -> i32 {
    guard(|| {
        if handle.is_null() {
            return STATUS_NULL_POINTER;
        }
        if steps < 0 {
            return STATUS_INVALID_ARGUMENT;
        }
        #[cfg(feature = "gpu")]
        {
            match (*(handle as *const gpu::LbmGpu)).step(steps as usize) {
                Ok(()) => STATUS_OK,
                Err(e) => fail(e),
            }
        }
        #[cfg(not(feature = "gpu"))]
        {
            STATUS_GPU_UNAVAILABLE
        }
    })
}

/// Writes density and velocity (lattice units, zero in solids) of the current state. Any output
/// may be null; non-null outputs hold nx·ny doubles.
///
/// # Safety
/// `handle` must be live.
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_lbm_macroscopic(handle: *const c_void, rho: *mut f64, ux: *mut f64, uy: *mut f64) -> i32 {
    guard(|| {
        if handle.is_null() {
            return STATUS_NULL_POINTER;
        }
        #[cfg(feature = "gpu")]
        {
            let l = &*(handle as *const gpu::LbmGpu);
            let (nx, ny) = l.size();
            let n = nx * ny;
            let m = match l.macroscopic() {
                Ok(m) => m,
                Err(e) => return fail(e),
            };
            for (k, p) in [rho, ux, uy].into_iter().enumerate() {
                if !p.is_null() {
                    let out = slice::from_raw_parts_mut(p, n);
                    for (o, &v) in out.iter_mut().zip(&m[k * n..(k + 1) * n]) {
                        *o = v as f64;
                    }
                }
            }
            STATUS_OK
        }
        #[cfg(not(feature = "gpu"))]
        {
            let _ = (rho, ux, uy);
            STATUS_GPU_UNAVAILABLE
        }
    })
}

/// Releases a lattice from [`cenet_gpu_lbm_create`]. Null is ignored.
///
/// # Safety
/// `handle` must come from [`cenet_gpu_lbm_create`] and not be used afterwards.
#[no_mangle]
pub unsafe extern "C" fn cenet_gpu_lbm_free(handle: *mut c_void) {
    if handle.is_null() {
        return;
    }
    #[cfg(feature = "gpu")]
    {
        let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| drop(Box::from_raw(handle as *mut gpu::LbmGpu))));
    }
}
