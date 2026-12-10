//! OilGas.Native.Reservoir — sparse CSR preconditioned conjugate gradient (Jacobi) used for the
//! IMPES pressure equation, plus a Buckley-Leverett explicit saturation update.

use crate::{slice, slice_mut, OG_ERR_ARG, OG_ERR_NULL};

/// Solve A x = b for symmetric positive definite A in CSR form with Jacobi-preconditioned CG.
/// Returns iterations used (>=0) or a negative error code; `residual_out` receives ||r||/||b||.
///
/// # Safety
/// `row_ptr` has n+1 entries, `col_idx`/`values` have nnz entries, `b`/`x` have n entries.
#[no_mangle]
pub unsafe extern "C" fn og_csr_pcg(
    n: usize, row_ptr: *const i32, col_idx: *const i32, values: *const f64, nnz: usize,
    b: *const f64, x: *mut f64, tol: f64, max_iter: i32, residual_out: *mut f64,
) -> i32 { crate::guard(|| {
    if n == 0 || max_iter <= 0 { return OG_ERR_ARG; }
    let (Some(rp), Some(ci), Some(va), Some(b), Some(x)) =
        (slice(row_ptr, n + 1), slice(col_idx, nnz), slice(values, nnz), slice(b, n), slice_mut(x, n))
    else { return OG_ERR_NULL };

    let spmv = |v: &[f64], out: &mut [f64]| {
        for i in 0..n {
            let mut s = 0.0;
            for k in rp[i] as usize..rp[i + 1] as usize { s += va[k] * v[ci[k] as usize]; }
            out[i] = s;
        }
    };

    let mut inv_diag = vec![1.0f64; n];
    for i in 0..n {
        for k in rp[i] as usize..rp[i + 1] as usize {
            if ci[k] as usize == i && va[k] != 0.0 { inv_diag[i] = 1.0 / va[k]; }
        }
    }

    let mut r = vec![0.0; n];
    let mut ap = vec![0.0; n];
    spmv(x, &mut ap);
    for i in 0..n { r[i] = b[i] - ap[i]; }
    let mut z: Vec<f64> = (0..n).map(|i| r[i] * inv_diag[i]).collect();
    let mut p = z.clone();
    let mut rz: f64 = dot(&r, &z);
    let bnorm = dot(b, b).sqrt().max(1e-300);
    let mut it = 0;
    let mut rel = dot(&r, &r).sqrt() / bnorm;
    while it < max_iter && rel > tol {
        spmv(&p, &mut ap);
        let pap = dot(&p, &ap);
        if pap == 0.0 { break; }
        let alpha = rz / pap;
        for i in 0..n { x[i] += alpha * p[i]; r[i] -= alpha * ap[i]; }
        rel = dot(&r, &r).sqrt() / bnorm;
        for i in 0..n { z[i] = r[i] * inv_diag[i]; }
        let rz_new = dot(&r, &z);
        let beta = rz_new / rz;
        for i in 0..n { p[i] = z[i] + beta * p[i]; }
        rz = rz_new;
        it += 1;
    }
    if !residual_out.is_null() { *residual_out = rel; }
    it
})
}

#[inline]
fn dot(a: &[f64], b: &[f64]) -> f64 {
    a.iter().zip(b).map(|(x, y)| x * y).sum()
}

/// Corey fractional flow of water: fw = 1 / (1 + (kro μw)/(krw μo)).
#[inline]
pub fn frac_flow(sw: f64, swc: f64, sor: f64, nw: f64, no: f64, krw_max: f64, kro_max: f64, mu_w: f64, mu_o: f64) -> f64 {
    let se = ((sw - swc) / (1.0 - swc - sor)).clamp(0.0, 1.0);
    let krw = krw_max * se.powf(nw);
    let kro = kro_max * (1.0 - se).powf(no);
    if krw <= 0.0 { return 0.0; }
    1.0 / (1.0 + kro * mu_w / (krw * mu_o))
}

/// 1D explicit upwind Buckley-Leverett saturation transport for `steps` steps.
/// `sw` is updated in place; cell 0 receives injection at fw = 1.
///
/// # Safety
/// `sw` must hold n f64 values; `params` must hold 7 values: [swc, sor, nw, no, krw_max, kro_max, mu_w/mu_o].
#[no_mangle]
pub unsafe extern "C" fn og_buckley_leverett_1d(sw: *mut f64, n: usize, params: *const f64, courant: f64, steps: i32) -> i32 { crate::guard(|| {
    if n < 2 || steps < 0 || courant <= 0.0 { return OG_ERR_ARG; }
    let (Some(s), Some(pr)) = (slice_mut(sw, n), slice(params, 7)) else { return OG_ERR_NULL };
    let mut fw = vec![0.0; n];
    for _ in 0..steps {
        for i in 0..n { fw[i] = frac_flow(s[i], pr[0], pr[1], pr[2], pr[3], pr[4], pr[5], pr[6], 1.0); }
        for i in (1..n).rev() { s[i] -= courant * (fw[i] - fw[i - 1]); }
        s[0] -= courant * (fw[0] - 1.0);
        for v in s.iter_mut() { *v = v.clamp(pr[0], 1.0 - pr[1]); }
    }
    0
})
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pcg_tridiagonal() {
        // 1D Laplacian with Dirichlet ends: 2 -1 ... system, b = 1
        let n = 50usize;
        let mut rp = vec![0i32];
        let mut ci = vec![];
        let mut va = vec![];
        for i in 0..n {
            if i > 0 { ci.push((i - 1) as i32); va.push(-1.0); }
            ci.push(i as i32); va.push(2.0);
            if i + 1 < n { ci.push((i + 1) as i32); va.push(-1.0); }
            rp.push(ci.len() as i32);
        }
        let b = vec![1.0; n];
        let mut x = vec![0.0; n];
        let mut res = 0.0;
        let it = unsafe { og_csr_pcg(n, rp.as_ptr(), ci.as_ptr(), va.as_ptr(), va.len(), b.as_ptr(), x.as_mut_ptr(), 1e-12, 1000, &mut res) };
        assert!(it > 0 && res < 1e-10);
        // analytic: x_i = (i+1)(n-i)/2
        assert!((x[24] - 25.0 * 26.0 / 2.0).abs() < 1e-6);
    }
}
