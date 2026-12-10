//! OilGas.Native.CFD — red-black SOR solver for the 2D variable-coefficient Poisson equation
//! div(λ grad p) = -q on a cell-centred grid (used for Darcy pressure and pressure projection).

use crate::{slice, slice_mut, OG_ERR_ARG, OG_ERR_NULL};

/// Solve on an nx × ny grid (row-major, index = j*nx + i).
/// * `lambda` — cell mobility/conductivity (harmonic averaging is applied on faces)
/// * `rhs` — source term q per cell (already multiplied by cell area/volume)
/// * `p` — initial guess in, solution out
/// * `fixed` — 1 = Dirichlet cell (value kept at p), 0 = free; may be null (then all free with
///   zero-flux boundaries — a reference cell must be fixed for a unique solution)
///
/// Returns the number of iterations used (>= 0) or a negative error code. `residual_out` receives the
/// final max-norm update.
///
/// # Safety
/// All arrays must hold nx*ny elements.
#[no_mangle]
pub unsafe extern "C" fn og_poisson2d_sor(
    nx: usize, ny: usize, lambda: *const f64, rhs: *const f64, p: *mut f64, fixed: *const u8,
    omega: f64, tol: f64, max_iter: i32, residual_out: *mut f64,
) -> i32 { crate::guard(|| {
    let n = nx * ny;
    if nx < 2 || ny < 2 || !(0.0..2.0).contains(&omega) || max_iter <= 0 { return OG_ERR_ARG; }
    let (Some(lam), Some(q), Some(p)) = (slice(lambda, n), slice(rhs, n), slice_mut(p, n)) else { return OG_ERR_NULL };
    let fixed = slice(fixed, n);

    // Precompute face transmissibilities (harmonic mean) — east and north faces.
    let mut te = vec![0f64; n];
    let mut tn = vec![0f64; n];
    for j in 0..ny {
        for i in 0..nx {
            let c = j * nx + i;
            if i + 1 < nx { te[c] = harm(lam[c], lam[c + 1]); }
            if j + 1 < ny { tn[c] = harm(lam[c], lam[c + nx]); }
        }
    }

    let mut it = 0;
    let mut maxdiff = f64::MAX;
    while it < max_iter && maxdiff > tol {
        maxdiff = 0.0;
        for color in 0..2usize {
            for j in 0..ny {
                let start = (j + color) % 2;
                let mut i = start;
                while i < nx {
                    let c = j * nx + i;
                    if let Some(f) = fixed { if f[c] != 0 { i += 2; continue; } }
                    let mut diag = 0.0;
                    let mut sum = q[c];
                    if i > 0 { let t = te[c - 1]; diag += t; sum += t * p[c - 1]; }
                    if i + 1 < nx { let t = te[c]; diag += t; sum += t * p[c + 1]; }
                    if j > 0 { let t = tn[c - nx]; diag += t; sum += t * p[c - nx]; }
                    if j + 1 < ny { let t = tn[c]; diag += t; sum += t * p[c + nx]; }
                    if diag > 0.0 {
                        let gs = sum / diag;
                        let new = p[c] + omega * (gs - p[c]);
                        let d = (new - p[c]).abs();
                        if d > maxdiff { maxdiff = d; }
                        p[c] = new;
                    }
                    i += 2;
                }
            }
        }
        it += 1;
    }
    if !residual_out.is_null() { *residual_out = maxdiff; }
    it
})
}

#[inline]
fn harm(a: f64, b: f64) -> f64 {
    if a <= 0.0 || b <= 0.0 { 0.0 } else { 2.0 * a * b / (a + b) }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn linear_pressure_between_fixed_columns() {
        let (nx, ny) = (20usize, 5usize);
        let n = nx * ny;
        let lam = vec![1.0; n];
        let q = vec![0.0; n];
        let mut p = vec![0.0; n];
        let mut fixed = vec![0u8; n];
        for j in 0..ny {
            fixed[j * nx] = 1; p[j * nx] = 100.0;
            fixed[j * nx + nx - 1] = 1; p[j * nx + nx - 1] = 0.0;
        }
        let mut res = 0.0;
        let it = unsafe { og_poisson2d_sor(nx, ny, lam.as_ptr(), q.as_ptr(), p.as_mut_ptr(), fixed.as_ptr(), 1.8, 1e-10, 20000, &mut res) };
        assert!(it > 0);
        let mid = p[2 * nx + 10];
        let expected = 100.0 * (1.0 - 10.0 / 19.0);
        assert!((mid - expected).abs() < 1e-5, "{mid} vs {expected}");
    }
}
