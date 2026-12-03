//! `cenet_native`: C ABI kernels for CivilEngineering.Net.
//!
//! Every exported function returns an `i32` status code (see `STATUS_*`) and never lets a panic
//! cross the FFI boundary: bodies run under `catch_unwind` and a panic becomes `STATUS_PANIC`.
//! Array arguments are raw pointers plus explicit lengths; the .NET side pins managed memory.

pub mod gpu;
mod gpu_ffi;
pub mod pointcloud;
pub mod sparse;
pub mod terrain;

use std::ffi::c_char;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::slice;

use sparse::{SkylineFactor, SolveError};

pub const STATUS_OK: i32 = 0;
pub const STATUS_INVALID_ARGUMENT: i32 = -1;
pub const STATUS_NOT_POSITIVE_DEFINITE: i32 = -2;
pub const STATUS_BUFFER_TOO_SMALL: i32 = -3;
pub const STATUS_PANIC: i32 = -4;
pub const STATUS_NULL_POINTER: i32 = -5;
/// No usable GPU (no adapter, disabled with CENET_DISABLE_GPU, or built without the `gpu` feature).
pub const STATUS_GPU_UNAVAILABLE: i32 = -6;
/// The GPU reported an error while running (validation, out of memory, device lost).
pub const STATUS_GPU_ERROR: i32 = -7;
/// An iterative solver stopped before reaching the requested tolerance.
pub const STATUS_NOT_CONVERGED: i32 = -8;

static VERSION: &[u8] = concat!("cenet_native ", env!("CARGO_PKG_VERSION"), "\0").as_bytes();

pub(crate) fn guard<F: FnOnce() -> i32>(f: F) -> i32 {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(code) => code,
        Err(_) => STATUS_PANIC,
    }
}

unsafe fn opt_slice<'a, T>(p: *const T, len: usize) -> Option<&'a [T]> {
    if p.is_null() { None } else { Some(slice::from_raw_parts(p, len)) }
}

unsafe fn opt_slice_mut<'a, T>(p: *mut T, len: usize) -> Option<&'a mut [T]> {
    if p.is_null() { None } else { Some(slice::from_raw_parts_mut(p, len)) }
}

fn map_err(e: SolveError, out_pivot: *mut i32) -> i32 {
    match e {
        SolveError::InvalidInput(_) => STATUS_INVALID_ARGUMENT,
        SolveError::NotPositiveDefinite(i) => {
            if !out_pivot.is_null() {
                unsafe { *out_pivot = i as i32 };
            }
            STATUS_NOT_POSITIVE_DEFINITE
        }
    }
}

/// Null-terminated UTF-8 version string with static lifetime.
#[no_mangle]
pub extern "C" fn cenet_version() -> *const c_char {
    VERSION.as_ptr() as *const c_char
}

/// ABI revision; bumped whenever exports are added or a signature changes.
/// 1: CPU kernels (0.1.0). 2: adds the `cenet_gpu_*` functions (0.2.0).
#[no_mangle]
pub extern "C" fn cenet_abi_version() -> i32 {
    2
}

pub(crate) unsafe fn csr<'a>(n: i32, row_ptr: *const i32, col_idx: *const i32, values: *const f64) -> Option<(usize, &'a [i32], &'a [i32], &'a [f64])> {
    if n < 0 || row_ptr.is_null() {
        return None;
    }
    let n = n as usize;
    let rp = slice::from_raw_parts(row_ptr, n + 1);
    let nnz = rp[n];
    if nnz < 0 || (nnz > 0 && (col_idx.is_null() || values.is_null())) {
        return None;
    }
    let nnz = nnz as usize;
    let ci: &[i32] = if nnz == 0 { &[] } else { slice::from_raw_parts(col_idx, nnz) };
    let v: &[f64] = if nnz == 0 { &[] } else { slice::from_raw_parts(values, nnz) };
    Some((n, rp, ci, v))
}

/// Factorises a symmetric positive-definite CSR matrix (full or lower triangle; entries above the
/// diagonal are ignored). On success `*out_handle` receives an opaque factor to be released with
/// [`cenet_spd_free`]. On `STATUS_NOT_POSITIVE_DEFINITE`, `*out_pivot` receives the failing
/// equation in the original numbering.
///
/// # Safety
/// Pointers must reference arrays of the stated sizes (`row_ptr`: n+1, others: `row_ptr[n]`).
#[no_mangle]
pub unsafe extern "C" fn cenet_spd_factor(
    n: i32,
    row_ptr: *const i32,
    col_idx: *const i32,
    values: *const f64,
    reorder: i32,
    out_handle: *mut *mut SkylineFactor,
    out_pivot: *mut i32,
) -> i32 {
    guard(|| {
        if out_handle.is_null() {
            return STATUS_NULL_POINTER;
        }
        *out_handle = std::ptr::null_mut();
        let Some((n, rp, ci, v)) = csr(n, row_ptr, col_idx, values) else { return STATUS_INVALID_ARGUMENT };
        match SkylineFactor::factor(n, rp, ci, v, reorder != 0) {
            Ok(f) => {
                *out_handle = Box::into_raw(Box::new(f));
                STATUS_OK
            }
            Err(e) => map_err(e, out_pivot),
        }
    })
}

/// Solves with a factor from [`cenet_spd_factor`]. `rhs` and `x` hold `nrhs` column-major vectors
/// of length n; they may not alias.
///
/// # Safety
/// `handle` must be live; buffers must hold `n * nrhs` doubles.
#[no_mangle]
pub unsafe extern "C" fn cenet_spd_solve(handle: *const SkylineFactor, rhs: *const f64, x: *mut f64, nrhs: i32) -> i32 {
    guard(|| {
        if handle.is_null() || rhs.is_null() || x.is_null() {
            return STATUS_NULL_POINTER;
        }
        if nrhs < 0 {
            return STATUS_INVALID_ARGUMENT;
        }
        let f = &*handle;
        let len = f.n() * nrhs as usize;
        let b = slice::from_raw_parts(rhs, len);
        let xs = slice::from_raw_parts_mut(x, len);
        f.solve_many(b, xs, nrhs as usize);
        STATUS_OK
    })
}

/// Stored factor entries (envelope size including the diagonal), or -1 for a null handle.
///
/// # Safety
/// `handle` must be null or live.
#[no_mangle]
pub unsafe extern "C" fn cenet_spd_profile(handle: *const SkylineFactor) -> i64 {
    if handle.is_null() {
        return -1;
    }
    (*handle).profile() as i64
}

/// Copies the fill-reducing permutation (`perm[new] = old`, length n) into `out`.
///
/// # Safety
/// `out` must hold n ints.
#[no_mangle]
pub unsafe extern "C" fn cenet_spd_permutation(handle: *const SkylineFactor, out: *mut i32) -> i32 {
    guard(|| {
        if handle.is_null() || out.is_null() {
            return STATUS_NULL_POINTER;
        }
        let f = &*handle;
        let o = slice::from_raw_parts_mut(out, f.n());
        for (d, &p) in o.iter_mut().zip(f.permutation()) {
            *d = p as i32;
        }
        STATUS_OK
    })
}

/// Releases a factor. Null is ignored.
///
/// # Safety
/// `handle` must come from [`cenet_spd_factor`] and not be used afterwards.
#[no_mangle]
pub unsafe extern "C" fn cenet_spd_free(handle: *mut SkylineFactor) {
    if !handle.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| drop(Box::from_raw(handle))));
    }
}

/// One-shot factor-and-solve for `nrhs` column-major right-hand sides.
///
/// # Safety
/// See [`cenet_spd_factor`] and [`cenet_spd_solve`].
#[no_mangle]
pub unsafe extern "C" fn cenet_spd_solve_csr(
    n: i32,
    row_ptr: *const i32,
    col_idx: *const i32,
    values: *const f64,
    rhs: *const f64,
    x: *mut f64,
    nrhs: i32,
    reorder: i32,
    out_pivot: *mut i32,
) -> i32 {
    guard(|| {
        if rhs.is_null() || x.is_null() {
            return STATUS_NULL_POINTER;
        }
        if nrhs < 0 {
            return STATUS_INVALID_ARGUMENT;
        }
        let Some((n, rp, ci, v)) = csr(n, row_ptr, col_idx, values) else { return STATUS_INVALID_ARGUMENT };
        match SkylineFactor::factor(n, rp, ci, v, reorder != 0) {
            Ok(f) => {
                let len = n * nrhs as usize;
                f.solve_many(slice::from_raw_parts(rhs, len), slice::from_raw_parts_mut(x, len), nrhs as usize);
                STATUS_OK
            }
            Err(e) => map_err(e, out_pivot),
        }
    })
}

/// Slope (degrees), aspect (compass degrees, -1 = flat) and hillshade (0..255) over a row-major DEM
/// (row 0 = north) with Horn's method. Any output pointer may be null. `has_nodata` != 0 enables
/// `nodata`; NaN is always treated as no-data.
///
/// # Safety
/// `z` and non-null outputs must hold `rows * cols` doubles.
#[no_mangle]
pub unsafe extern "C" fn cenet_dem_slope_hillshade(
    rows: i32,
    cols: i32,
    z: *const f64,
    cell_x: f64,
    cell_y: f64,
    z_factor: f64,
    azimuth_deg: f64,
    altitude_deg: f64,
    has_nodata: i32,
    nodata: f64,
    slope_out: *mut f64,
    aspect_out: *mut f64,
    hillshade_out: *mut f64,
) -> i32 {
    guard(|| {
        if rows < 0 || cols < 0 || !(cell_x > 0.0) || !(cell_y > 0.0) {
            return STATUS_INVALID_ARGUMENT;
        }
        let (r, c) = (rows as usize, cols as usize);
        let len = r * c;
        if len == 0 {
            return STATUS_OK;
        }
        let Some(zs) = opt_slice(z, len) else { return STATUS_NULL_POINTER };
        let p = terrain::TerrainParams {
            rows: r,
            cols: c,
            cell_x,
            cell_y,
            z_factor,
            azimuth_deg,
            altitude_deg,
            nodata: if has_nodata != 0 { Some(nodata) } else { None },
        };
        terrain::slope_aspect_hillshade(
            zs,
            &p,
            opt_slice_mut(slope_out, len),
            opt_slice_mut(aspect_out, len),
            opt_slice_mut(hillshade_out, len),
        );
        STATUS_OK
    })
}

/// Voxel-grid downsampling of `count` interleaved xyz points. Writes up to `capacity` centroids
/// (interleaved xyz) to `out` and the number of occupied voxels to `*out_count`. When `out` is null
/// or `capacity` is too small, returns `STATUS_BUFFER_TOO_SMALL` with `*out_count` set, so callers
/// can allocate and call again.
///
/// # Safety
/// `xyz` must hold `3 * count` doubles, `out` (if non-null) `3 * capacity`.
#[no_mangle]
pub unsafe extern "C" fn cenet_voxel_downsample(
    xyz: *const f64,
    count: i64,
    voxel_size: f64,
    out: *mut f64,
    capacity: i64,
    out_count: *mut i64,
) -> i32 {
    guard(|| {
        if out_count.is_null() {
            return STATUS_NULL_POINTER;
        }
        if count < 0 || capacity < 0 || !(voxel_size > 0.0) || !voxel_size.is_finite() {
            return STATUS_INVALID_ARGUMENT;
        }
        let pts: &[f64] = if count == 0 {
            &[]
        } else {
            match opt_slice(xyz, 3 * count as usize) {
                Some(s) => s,
                None => return STATUS_NULL_POINTER,
            }
        };
        let result = pointcloud::voxel_downsample(pts, voxel_size);
        let voxels = (result.len() / 3) as i64;
        *out_count = voxels;
        if voxels == 0 {
            return STATUS_OK;
        }
        if out.is_null() || capacity < voxels {
            return STATUS_BUFFER_TOO_SMALL;
        }
        slice::from_raw_parts_mut(out, result.len()).copy_from_slice(&result);
        STATUS_OK
    })
}
