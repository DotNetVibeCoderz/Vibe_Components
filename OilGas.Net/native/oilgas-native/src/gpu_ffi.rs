//! C ABI of the GPU kernels. These functions exist in every build; without the `gpu` cargo feature
//! (or without a usable adapter) they return `OG_ERR_GPU_UNAVAILABLE` and callers fall back to the
//! CPU kernels (`og_csr_pcg`, `og_kirchhoff2d`).

#[allow(unused_imports)]
use crate::{gpu, guard, kirchhoff, slice, slice_mut, OG_ERR_ARG, OG_ERR_GPU, OG_ERR_GPU_UNAVAILABLE, OG_ERR_NULL, OG_OK};

#[allow(dead_code)]
fn code(e: &gpu::GpuError) -> i32 {
    match e {
        gpu::GpuError::Unavailable(_) => OG_ERR_GPU_UNAVAILABLE,
        gpu::GpuError::Invalid(_) => OG_ERR_ARG,
        gpu::GpuError::Device(_) => OG_ERR_GPU,
    }
}

/// 1 when a hardware GPU adapter can be used by the `og_gpu_*` kernels, 0 otherwise (built
/// without the `gpu` feature, no adapter, or `OILGAS_DISABLE_GPU=1`). Creates the shared device on
/// the first call.
#[no_mangle]
pub extern "C" fn og_gpu_available() -> i32 {
    guard(|| i32::from(gpu::probe().is_ok()))
}

/// Writes the selected adapter's name ("<name> (<backend>)") as NUL-terminated UTF-8 into `buf`
/// (truncated at a character boundary to fit `len` bytes including the NUL). Returns the full name
/// length in bytes (excluding the NUL), so a call with `buf = null` queries the size; returns
/// `OG_ERR_GPU_UNAVAILABLE` when there is no usable GPU.
///
/// # Safety
/// `buf` must hold `len` writable bytes (or be null).
#[no_mangle]
pub unsafe extern "C" fn og_gpu_adapter_name(buf: *mut u8, len: usize) -> i32 {
    guard(|| {
        let name = match gpu::adapter_name() {
            Ok(n) => n,
            Err(_) => return OG_ERR_GPU_UNAVAILABLE,
        };
        if let Some(out) = slice_mut(buf, len) {
            if !out.is_empty() {
                let mut n = name.len().min(out.len() - 1);
                while n > 0 && !name.is_char_boundary(n) {
                    n -= 1;
                }
                out[..n].copy_from_slice(&name.as_bytes()[..n]);
                out[n] = 0;
            }
        }
        name.len().min(i32::MAX as usize) as i32
    })
}

/// GPU Jacobi-preconditioned conjugate gradient for SPD `A·x = b` in CSR form; same arguments and
/// return convention as `og_csr_pcg` (iterations ≥ 0, or a negative status). The CG iterations run
/// in f32 on the GPU inside an f64 iterative-refinement loop on the CPU, so `residual_out`
/// receives the true f64 relative residual `‖b − A·x‖₂/‖b‖₂`; `max_iter` caps the total GPU
/// iterations. Returns `OG_ERR_GPU_UNAVAILABLE` (-10) without a GPU, `OG_ERR_GPU` (-11) on a
/// device error, `OG_ERR_ARG` for invalid CSR or a non-positive diagonal.
///
/// # Safety
/// `row_ptr` has n+1 entries, `col_idx`/`values` have nnz entries, `b`/`x` have n entries.
#[no_mangle]
pub unsafe extern "C" fn og_gpu_csr_pcg(
    n: usize, row_ptr: *const i32, col_idx: *const i32, values: *const f64, nnz: usize,
    b: *const f64, x: *mut f64, tol: f64, max_iter: i32, residual_out: *mut f64,
) -> i32 {
    guard(|| {
        if n == 0 || max_iter <= 0 || !(tol >= 0.0) { return OG_ERR_ARG; }
        let (Some(_rp), Some(_ci), Some(_va), Some(_b), Some(_x)) =
            (slice(row_ptr, n + 1), slice(col_idx, nnz), slice(values, nnz), slice(b, n), slice_mut(x, n))
        else { return OG_ERR_NULL };
        #[cfg(feature = "gpu")]
        {
            match gpu::csr_pcg(n, _rp, _ci, _va, _b, _x, tol, max_iter as usize) {
                Ok((it, rel)) => {
                    if !residual_out.is_null() { *residual_out = rel; }
                    it.min(i32::MAX as usize) as i32
                }
                Err(e) => code(&e),
            }
        }
        #[cfg(not(feature = "gpu"))]
        {
            let _ = residual_out;
            OG_ERR_GPU_UNAVAILABLE
        }
    })
}

/// GPU post-stack 2D Kirchhoff time migration; same arguments as `og_kirchhoff2d` (one GPU
/// invocation per output sample, f32 arithmetic). Returns `OG_OK`, `OG_ERR_GPU_UNAVAILABLE`
/// (-10) without a GPU, `OG_ERR_GPU` (-11) on a device error, or an argument error.
///
/// # Safety
/// Pointers must be valid for the stated lengths; `image` must not alias `section`.
#[no_mangle]
pub unsafe extern "C" fn og_gpu_kirchhoff2d(
    section: *const f32, image: *mut f32, ntraces: usize, ns: usize, dx_m: f64, dt_ms: f64,
    vrms: *const f64, velocity_mps: f64, aperture_traces: i32,
) -> i32 {
    guard(|| {
        let Some(_p) = kirchhoff::validate(ntraces, ns, dx_m, dt_ms, velocity_mps, !vrms.is_null(), aperture_traces) else { return OG_ERR_ARG };
        let total = ntraces * ns;
        let (Some(_sec), Some(_img)) = (slice(section, total), slice_mut(image, total)) else { return OG_ERR_NULL };
        #[cfg(feature = "gpu")]
        {
            let vel: Vec<f64> = match slice(vrms, ns) {
                Some(v) => v.to_vec(),
                None => vec![velocity_mps; ns],
            };
            match gpu::kirchhoff2d(_sec, &vel, &_p, _img) {
                Ok(()) => OG_OK,
                Err(e) => code(&e),
            }
        }
        #[cfg(not(feature = "gpu"))]
        {
            OG_ERR_GPU_UNAVAILABLE
        }
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn gpu_entry_points_report_availability_consistently() {
        let available = og_gpu_available();
        let mut buf = [0u8; 128];
        let len = unsafe { og_gpu_adapter_name(buf.as_mut_ptr(), buf.len()) };
        if available == 1 {
            assert!(len > 0);
            assert!(buf.contains(&0));
        } else {
            assert_eq!(len, OG_ERR_GPU_UNAVAILABLE);
            // GPU kernels refuse to run and say so (callers fall back to the CPU kernels).
            let sec = vec![0.0f32; 8];
            let mut img = vec![0.0f32; 8];
            let code = unsafe { og_gpu_kirchhoff2d(sec.as_ptr(), img.as_mut_ptr(), 2, 4, 10.0, 4.0, std::ptr::null(), 2000.0, 1) };
            assert_eq!(code, OG_ERR_GPU_UNAVAILABLE);
        }
    }
}
