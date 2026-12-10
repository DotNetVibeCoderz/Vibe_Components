//! OilGas.Native.Optimizer — Nelder-Mead minimizer driven through a C callback so .NET code
//! (via an UnmanagedCallersOnly function pointer) can supply the objective.

use crate::{slice_mut, OG_ERR_ARG, OG_ERR_NULL};
use std::os::raw::c_void;

/// Objective callback: f(x, n, user_data) -> value.
pub type Objective = unsafe extern "C" fn(x: *const f64, n: usize, user: *mut c_void) -> f64;

/// Minimize `f` starting at `x` (in/out, n values). Returns iterations, writes best value to `f_out`.
///
/// # Safety
/// `x` must hold n values; `f` must be a valid function pointer for the duration of the call.
#[no_mangle]
pub unsafe extern "C" fn og_nelder_mead(f: Option<Objective>, user: *mut c_void, x: *mut f64, n: usize,
    step: f64, tol: f64, max_iter: i32, f_out: *mut f64) -> i32 { crate::guard(|| {
    let Some(f) = f else { return OG_ERR_NULL };
    if n == 0 || max_iter <= 0 { return OG_ERR_ARG; }
    let Some(x0) = slice_mut(x, n) else { return OG_ERR_NULL };
    let eval = |p: &[f64]| unsafe { f(p.as_ptr(), n, user) };

    let mut pts: Vec<Vec<f64>> = Vec::with_capacity(n + 1);
    pts.push(x0.to_vec());
    for i in 0..n {
        let mut p = x0.to_vec();
        p[i] += if p[i] != 0.0 { step * p[i] } else { step.max(1e-4) };
        pts.push(p);
    }
    let mut vals: Vec<f64> = pts.iter().map(|p| eval(p)).collect();
    let mut it = 0;
    while it < max_iter {
        let mut idx: Vec<usize> = (0..=n).collect();
        idx.sort_by(|&a, &b| vals[a].partial_cmp(&vals[b]).unwrap_or(std::cmp::Ordering::Equal));
        let (best, worst, second) = (idx[0], idx[n], idx[n - 1]);
        if (vals[worst] - vals[best]).abs() <= tol * (vals[best].abs() + tol) { break; }
        let mut c = vec![0.0; n];
        for &i in &idx[..n] { for k in 0..n { c[k] += pts[i][k] / n as f64; } }
        let along = |t: f64, w: &Vec<f64>| -> Vec<f64> { (0..n).map(|k| c[k] + t * (w[k] - c[k])).collect() };
        let xr = along(-1.0, &pts[worst]);
        let fr = eval(&xr);
        if fr < vals[best] {
            let xe = along(-2.0, &pts[worst]);
            let fe = eval(&xe);
            if fe < fr { pts[worst] = xe; vals[worst] = fe; } else { pts[worst] = xr; vals[worst] = fr; }
        } else if fr < vals[second] {
            pts[worst] = xr; vals[worst] = fr;
        } else {
            let xc = if fr < vals[worst] { along(-0.5, &pts[worst]) } else { along(0.5, &pts[worst]) };
            let fc = eval(&xc);
            if fc < fr.min(vals[worst]) {
                pts[worst] = xc; vals[worst] = fc;
            } else {
                let b = pts[best].clone();
                for i in 0..=n {
                    if i == best { continue; }
                    for k in 0..n { pts[i][k] = b[k] + 0.5 * (pts[i][k] - b[k]); }
                    vals[i] = eval(&pts[i]);
                }
            }
        }
        it += 1;
    }
    let mut bi = 0;
    for i in 1..=n { if vals[i] < vals[bi] { bi = i; } }
    x0.copy_from_slice(&pts[bi]);
    if let Some(fo) = slice_mut(f_out, 1) { fo[0] = vals[bi]; }
    it
})
}

#[cfg(test)]
mod tests {
    use super::*;

    unsafe extern "C" fn rosen(x: *const f64, _n: usize, _u: *mut c_void) -> f64 {
        let (a, b) = (*x, *x.add(1));
        (1.0 - a).powi(2) + 100.0 * (b - a * a).powi(2)
    }

    #[test]
    fn rosenbrock() {
        let mut x = [-1.2, 1.0];
        let mut fv = 0.0;
        unsafe { og_nelder_mead(Some(rosen), std::ptr::null_mut(), x.as_mut_ptr(), 2, 0.1, 1e-14, 10000, &mut fv) };
        assert!((x[0] - 1.0).abs() < 1e-3 && (x[1] - 1.0).abs() < 1e-3, "{x:?}");
    }
}
