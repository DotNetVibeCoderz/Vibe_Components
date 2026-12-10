//! OilGas.Native.Krylov: preconditioned Krylov solvers for general (non-symmetric) sparse CSR systems, such as the
//! fully implicit reservoir Jacobian or the IMPEC pressure equation.
//!
//! * [`og_csr_bicgstab`]: right-preconditioned BiCGSTAB (van der Vorst, 1992) that restarts on breakdown.
//! * [`og_csr_gmres`]: right-preconditioned restarted GMRES(m) with modified Gram-Schmidt and Givens rotations.
//!
//! Preconditioners: 0 = none, 1 = Jacobi (diagonal scaling), 2 = ILU(0) (IKJ, zero fill-in on the pattern of A).
//! ILU(0) is factored once per call; all work vectors are allocated once per call, never per iteration.
//! The algorithms mirror the managed reference (`OilGas.Simulation.BiCgStabSolver` and the managed fallback in
//! `OilGas.Interop.Rust`), including the 4-way unrolled dot product, so iteration counts agree closely.

use crate::{slice, slice_mut, OG_ERR_ARG, OG_ERR_NULL};

/// No preconditioning.
pub const OG_PRECOND_NONE: i32 = 0;
/// Jacobi (diagonal) preconditioning.
pub const OG_PRECOND_JACOBI: i32 = 1;
/// ILU(0) preconditioning (requires sorted column indices and a diagonal entry in every row).
pub const OG_PRECOND_ILU0: i32 = 2;

const TINY_PIVOT: f64 = 1e-300;
const NO_POS: usize = usize::MAX;

/// Borrowed, validated CSR matrix.
struct Csr<'a> {
    n: usize,
    rp: &'a [i32],
    ci: &'a [i32],
    va: &'a [f64],
}

impl Csr<'_> {
    #[inline]
    fn row(&self, i: usize) -> (usize, usize) {
        (self.rp[i] as usize, self.rp[i + 1] as usize)
    }

    /// out = A v.
    fn spmv(&self, v: &[f64], out: &mut [f64]) {
        debug_assert!(v.len() >= self.n && out.len() >= self.n);
        for i in 0..self.n {
            let (s, e) = self.row(i);
            let cols = &self.ci[s..e];
            let vals = &self.va[s..e];
            let mut acc = 0.0;
            for (c, a) in cols.iter().zip(vals) {
                // SAFETY: every column index was validated to lie in 0..n and v.len() >= n.
                acc += a * unsafe { *v.get_unchecked(*c as usize) };
            }
            out[i] = acc;
        }
    }
}

/// Validate the CSR structure: row pointers non-negative and monotone with rp[n] <= nnz, column indices in range.
/// With `need_ilu`, additionally require strictly increasing columns per row and a diagonal entry in every row.
/// Returns the position of the diagonal entry of each row (`NO_POS` when absent).
fn validate(n: usize, rp: &[i32], ci: &[i32], nnz: usize, need_ilu: bool) -> Result<Vec<usize>, i32> {
    if rp[0] < 0 { return Err(OG_ERR_ARG); }
    for i in 0..n {
        if rp[i + 1] < rp[i] { return Err(OG_ERR_ARG); }
    }
    if rp[n] as usize > nnz { return Err(OG_ERR_ARG); }
    let mut diag = vec![NO_POS; n];
    for i in 0..n {
        let (s, e) = (rp[i] as usize, rp[i + 1] as usize);
        let mut prev: i64 = -1;
        for (q, &c) in ci[s..e].iter().enumerate() {
            if c < 0 || c as usize >= n { return Err(OG_ERR_ARG); }
            if need_ilu && (c as i64) <= prev { return Err(OG_ERR_ARG); }
            prev = c as i64;
            if c as usize == i && diag[i] == NO_POS { diag[i] = s + q; }
        }
        if need_ilu && diag[i] == NO_POS { return Err(OG_ERR_ARG); }
    }
    Ok(diag)
}

enum Precond {
    None,
    Jacobi(Vec<f64>),
    Ilu { lu: Vec<f64>, diag: Vec<usize> },
}

impl Precond {
    fn build(a: &Csr, diag: Vec<usize>, kind: i32) -> Precond {
        let n = a.n;
        match kind {
            OG_PRECOND_JACOBI => Precond::Jacobi(
                (0..n)
                    .map(|i| {
                        let d = if diag[i] == NO_POS { 0.0 } else { a.va[diag[i]] };
                        if d != 0.0 { 1.0 / d } else { 1.0 }
                    })
                    .collect(),
            ),
            OG_PRECOND_ILU0 => {
                let nnz = a.rp[n] as usize;
                let mut lu = a.va[..nnz].to_vec();
                let mut iw = vec![NO_POS; n];
                // IKJ ILU(0): for each row i, eliminate with previous rows k < i restricted to the pattern of A.
                for i in 0..n {
                    let (rs, re) = a.row(i);
                    for q in rs..re { iw[a.ci[q] as usize] = q; }
                    for q in rs..re {
                        let k = a.ci[q] as usize;
                        if k >= i { break; }
                        let piv = lu[diag[k]];
                        let lik = lu[q] / if piv != 0.0 { piv } else { TINY_PIVOT };
                        lu[q] = lik;
                        for m in diag[k] + 1..a.rp[k + 1] as usize {
                            let pos = iw[a.ci[m] as usize];
                            if pos != NO_POS {
                                let u = lu[m];
                                lu[pos] -= lik * u;
                            }
                        }
                    }
                    if lu[diag[i]].abs() < TINY_PIVOT { lu[diag[i]] = TINY_PIVOT; }
                    for q in rs..re { iw[a.ci[q] as usize] = NO_POS; }
                }
                Precond::Ilu { lu, diag }
            }
            _ => Precond::None,
        }
    }

    /// z = M^{-1} r.
    fn apply(&self, a: &Csr, r: &[f64], z: &mut [f64]) {
        let n = a.n;
        match self {
            Precond::None => z[..n].copy_from_slice(&r[..n]),
            Precond::Jacobi(d) => {
                for i in 0..n { z[i] = r[i] * d[i]; }
            }
            Precond::Ilu { lu, diag } => {
                for i in 0..n {
                    let mut s = r[i];
                    let (rs, d) = (a.rp[i] as usize, diag[i]);
                    for q in rs..d {
                        // SAFETY: column indices validated in range; in the L part they are < i (sorted, diagonal present).
                        s -= lu[q] * unsafe { *z.get_unchecked(a.ci[q] as usize) };
                    }
                    z[i] = s;
                }
                for i in (0..n).rev() {
                    let mut s = z[i];
                    let (d, re) = (diag[i], a.rp[i + 1] as usize);
                    for q in d + 1..re {
                        s -= lu[q] * unsafe { *z.get_unchecked(a.ci[q] as usize) };
                    }
                    z[i] = s / lu[d];
                }
            }
        }
    }
}

/// Dot product with four independent accumulators (same summation order as the managed fallback).
#[inline]
fn dot(a: &[f64], b: &[f64]) -> f64 {
    let n = a.len().min(b.len());
    let (a, b) = (&a[..n], &b[..n]);
    let (mut s0, mut s1, mut s2, mut s3) = (0.0, 0.0, 0.0, 0.0);
    let (ca, cb) = (a.chunks_exact(4), b.chunks_exact(4));
    let (ra, rb) = (ca.remainder(), cb.remainder());
    for (x, y) in ca.zip(cb) {
        s0 += x[0] * y[0];
        s1 += x[1] * y[1];
        s2 += x[2] * y[2];
        s3 += x[3] * y[3];
    }
    for (x, y) in ra.iter().zip(rb) {
        s0 += x * y;
    }
    (s0 + s1) + (s2 + s3)
}

#[inline]
fn norm(a: &[f64]) -> f64 { dot(a, a).sqrt() }

/// ||b - A x|| / ||b|| using `tmp` as scratch.
fn true_residual(a: &Csr, b: &[f64], x: &[f64], bnorm: f64, tmp: &mut [f64]) -> f64 {
    a.spmv(x, tmp);
    for i in 0..a.n { tmp[i] = b[i] - tmp[i]; }
    norm(tmp) / bnorm
}

/// r = b - A x (true residual, `tmp` is scratch); returns ||r|| / ||b||.
fn true_residual_into(a: &Csr, b: &[f64], x: &[f64], bnorm: f64, r: &mut [f64], tmp: &mut [f64]) -> f64 {
    a.spmv(x, tmp);
    for i in 0..a.n { r[i] = b[i] - tmp[i]; }
    norm(r) / bnorm
}

/// Right-preconditioned BiCGSTAB. Convergence of the recursively updated residual is confirmed with the true
/// residual; on a gap the iteration restarts from the true residual. Returns the iterations used. `bnorm` must be > 0.
fn bicgstab(a: &Csr, pc: &Precond, b: &[f64], x: &mut [f64], bnorm: f64, tol: f64, max_iter: i32) -> i32 {
    let n = a.n;
    let mut r = vec![0.0; n];
    let mut t = vec![0.0; n];
    a.spmv(x, &mut t);
    for i in 0..n { r[i] = b[i] - t[i]; }
    let res0 = norm(&r) / bnorm;
    if res0 < tol { return 0; }
    let mut r0 = r.clone();
    let mut p = vec![0.0; n];
    let mut v = vec![0.0; n];
    let mut s = vec![0.0; n];
    let mut ph = vec![0.0; n];
    let mut sh = vec![0.0; n];
    let (mut rho, mut alpha, mut omega) = (1.0f64, 1.0f64, 1.0f64);
    let mut it = 1;
    while it <= max_iter {
        let mut rho_new = dot(&r0, &r);
        if rho_new.abs() < 1e-300 || omega == 0.0 {
            // breakdown: restart with the current residual as shadow vector
            r0.copy_from_slice(&r);
            rho_new = dot(&r0, &r);
            p.fill(0.0);
            v.fill(0.0);
            rho = 1.0; alpha = 1.0; omega = 1.0;
            if rho_new == 0.0 { break; }
        }
        let beta = rho_new / rho * (alpha / omega);
        rho = rho_new;
        for i in 0..n { p[i] = r[i] + beta * (p[i] - omega * v[i]); }
        pc.apply(a, &p, &mut ph);
        a.spmv(&ph, &mut v);
        let r0v = dot(&r0, &v);
        if r0v == 0.0 { omega = 0.0; it += 1; continue; }
        alpha = rho / r0v;
        for i in 0..n { s[i] = r[i] - alpha * v[i]; }
        let sn = norm(&s) / bnorm;
        if sn < tol {
            for i in 0..n { x[i] += alpha * ph[i]; }
            // Accept only if the true residual agrees; otherwise restart from it (residual gap).
            if true_residual_into(a, b, x, bnorm, &mut r, &mut t) < tol { return it; }
            omega = 0.0;
            it += 1;
            continue;
        }
        pc.apply(a, &s, &mut sh);
        a.spmv(&sh, &mut t);
        let tt = dot(&t, &t);
        omega = if tt > 0.0 { dot(&t, &s) / tt } else { 0.0 };
        for i in 0..n {
            x[i] += alpha * ph[i] + omega * sh[i];
            r[i] = s[i] - omega * t[i];
        }
        let res = norm(&r) / bnorm;
        if !res.is_finite() { break; }
        if res < tol {
            if true_residual_into(a, b, x, bnorm, &mut r, &mut t) < tol { return it; }
            omega = 0.0;
        }
        it += 1;
    }
    it.min(max_iter)
}

/// Right-preconditioned restarted GMRES(m) with modified Gram-Schmidt and Givens rotations.
/// Returns the total number of Arnoldi steps. `bnorm` must be > 0, `m` in 1..=n.
fn gmres(a: &Csr, pc: &Precond, b: &[f64], x: &mut [f64], bnorm: f64, tol: f64, max_iter: i32, m: usize) -> i32 {
    let n = a.n;
    let mut v = vec![0.0; (m + 1) * n]; // Krylov basis, column-major blocks of n
    let mut h = vec![0.0; (m + 1) * m]; // Hessenberg, h[row * m + col]
    let mut cs = vec![0.0; m];
    let mut sn = vec![0.0; m];
    let mut g = vec![0.0; m + 1];
    let mut y = vec![0.0; m];
    let mut w = vec![0.0; n];
    let mut z = vec![0.0; n];
    let mut total = 0i32;
    loop {
        a.spmv(x, &mut w);
        for i in 0..n { v[i] = b[i] - w[i]; }
        let beta = norm(&v[..n]);
        let rel = beta / bnorm;
        if rel < tol || total >= max_iter || !rel.is_finite() { break; }
        let inv = 1.0 / beta;
        for e in v[..n].iter_mut() { *e *= inv; }
        g.fill(0.0);
        g[0] = beta;
        let mut k = 0usize;
        while k < m && total < max_iter {
            pc.apply(a, &v[k * n..(k + 1) * n], &mut z);
            a.spmv(&z, &mut w);
            for j in 0..=k {
                let vj = &v[j * n..(j + 1) * n];
                let hjk = dot(&w, vj);
                h[j * m + k] = hjk;
                for i in 0..n { w[i] -= hjk * vj[i]; }
            }
            let hk1 = norm(&w);
            h[(k + 1) * m + k] = hk1;
            if hk1 > 0.0 {
                let inv = 1.0 / hk1;
                let vk1 = &mut v[(k + 1) * n..(k + 2) * n];
                for i in 0..n { vk1[i] = w[i] * inv; }
            }
            for j in 0..k {
                let (hj, hj1) = (h[j * m + k], h[(j + 1) * m + k]);
                h[j * m + k] = cs[j] * hj + sn[j] * hj1;
                h[(j + 1) * m + k] = -sn[j] * hj + cs[j] * hj1;
            }
            let (hkk, hk1k) = (h[k * m + k], h[(k + 1) * m + k]);
            let r = (hkk * hkk + hk1k * hk1k).sqrt();
            let (c, s) = if r == 0.0 { (1.0, 0.0) } else { (hkk / r, hk1k / r) };
            cs[k] = c;
            sn[k] = s;
            h[k * m + k] = c * hkk + s * hk1k;
            h[(k + 1) * m + k] = 0.0;
            g[k + 1] = -s * g[k];
            g[k] *= c;
            k += 1;
            total += 1;
            if g[k].abs() / bnorm < tol || hk1 == 0.0 { break; }
        }
        // y = H(0..k, 0..k)^{-1} g(0..k)
        for i in (0..k).rev() {
            let mut s = g[i];
            for j in i + 1..k { s -= h[i * m + j] * y[j]; }
            let d = h[i * m + i];
            y[i] = if d != 0.0 { s / d } else { 0.0 };
        }
        // x += M^{-1} (V y)
        w.fill(0.0);
        for j in 0..k {
            let yj = y[j];
            let vj = &v[j * n..(j + 1) * n];
            for i in 0..n { w[i] += yj * vj[i]; }
        }
        pc.apply(a, &w, &mut z);
        for i in 0..n { x[i] += z[i]; }
    }
    total
}

/// Shared FFI front end: argument checks, validation, preconditioner set-up, the b = 0 short cut and the final
/// true relative residual.
#[allow(clippy::too_many_arguments)]
unsafe fn run(
    n: usize, row_ptr: *const i32, col_idx: *const i32, values: *const f64, nnz: usize,
    b: *const f64, x: *mut f64, tol: f64, max_iter: i32, precond: i32, residual_out: *mut f64,
    solve: impl FnOnce(&Csr, &Precond, &[f64], &mut [f64], f64) -> i32,
) -> i32 {
    if n == 0 || max_iter <= 0 || !(tol >= 0.0) || !(OG_PRECOND_NONE..=OG_PRECOND_ILU0).contains(&precond) {
        return OG_ERR_ARG;
    }
    let (Some(rp), Some(ci), Some(va), Some(b), Some(x)) =
        (slice(row_ptr, n + 1), slice(col_idx, nnz), slice(values, nnz), slice(b, n), slice_mut(x, n))
    else { return OG_ERR_NULL };
    let diag = match validate(n, rp, ci, nnz, precond == OG_PRECOND_ILU0) {
        Ok(d) => d,
        Err(code) => return code,
    };
    let a = Csr { n, rp, ci, va };
    let bnorm = norm(b);
    if bnorm == 0.0 {
        x.fill(0.0);
        if !residual_out.is_null() { *residual_out = 0.0; }
        return 0;
    }
    let pc = Precond::build(&a, diag, precond);
    let it = solve(&a, &pc, b, x, bnorm);
    if !residual_out.is_null() {
        let mut tmp = vec![0.0; n];
        *residual_out = true_residual(&a, b, x, bnorm, &mut tmp);
    }
    it
}

/// Solve A x = b for a general sparse CSR matrix with right-preconditioned BiCGSTAB.
/// `precond`: 0 = none, 1 = Jacobi, 2 = ILU(0) (needs sorted columns and a diagonal in every row).
/// `x` is the initial guess on entry and the solution on exit. Returns the iterations used (also when the tolerance
/// was not reached) or a negative error code; `residual_out` (optional) receives the true ||b - A x|| / ||b||.
/// If b = 0, x is set to 0 and 0 is returned.
///
/// # Safety
/// `row_ptr` has n+1 entries, `col_idx`/`values` have nnz entries, `b`/`x` have n entries.
#[no_mangle]
pub unsafe extern "C" fn og_csr_bicgstab(
    n: usize, row_ptr: *const i32, col_idx: *const i32, values: *const f64, nnz: usize,
    b: *const f64, x: *mut f64, tol: f64, max_iter: i32, precond: i32, residual_out: *mut f64,
) -> i32 { crate::guard(|| {
    run(n, row_ptr, col_idx, values, nnz, b, x, tol, max_iter, precond, residual_out,
        |a, pc, b, x, bnorm| bicgstab(a, pc, b, x, bnorm, tol, max_iter))
})
}

/// Solve A x = b for a general sparse CSR matrix with right-preconditioned restarted GMRES(`restart`)
/// (modified Gram-Schmidt, Givens rotations). `restart` is clamped to n. Other arguments and the return value are as
/// for [`og_csr_bicgstab`]; the iteration count is the total number of Arnoldi steps.
///
/// # Safety
/// `row_ptr` has n+1 entries, `col_idx`/`values` have nnz entries, `b`/`x` have n entries.
#[no_mangle]
pub unsafe extern "C" fn og_csr_gmres(
    n: usize, row_ptr: *const i32, col_idx: *const i32, values: *const f64, nnz: usize,
    b: *const f64, x: *mut f64, tol: f64, max_iter: i32, restart: i32, precond: i32, residual_out: *mut f64,
) -> i32 { crate::guard(|| {
    if restart <= 0 { return OG_ERR_ARG; }
    let m = (restart as usize).min(n.max(1));
    run(n, row_ptr, col_idx, values, nnz, b, x, tol, max_iter, precond, residual_out,
        |a, pc, b, x, bnorm| gmres(a, pc, b, x, bnorm, tol, max_iter, m))
})
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{OG_ERR_NULL, OG_OK};

    /// 1D convection-diffusion-reaction, central differences: -(1 + pe/2) x_{i-1} + 2.5 x_i - (1 - pe/2) x_{i+1} = f_i.
    fn conv_diff_1d(n: usize, pe: f64) -> (Vec<i32>, Vec<i32>, Vec<f64>, Vec<f64>) {
        let (mut rp, mut ci, mut va) = (vec![0i32], vec![], vec![]);
        for i in 0..n {
            if i > 0 { ci.push((i - 1) as i32); va.push(-1.0 - pe / 2.0); }
            ci.push(i as i32); va.push(2.5);
            if i + 1 < n { ci.push((i + 1) as i32); va.push(-1.0 + pe / 2.0); }
            rp.push(ci.len() as i32);
        }
        let b: Vec<f64> = (0..n).map(|i| 1.0 + (i % 7) as f64 * 0.1).collect();
        (rp, ci, va, b)
    }

    /// 2D 5-point convection-diffusion on an nx x ny grid (nonsymmetric, diagonally dominant).
    fn conv_diff_2d(nx: usize, ny: usize, vx: f64, vy: f64) -> (Vec<i32>, Vec<i32>, Vec<f64>, Vec<f64>) {
        let (mut rp, mut ci, mut va) = (vec![0i32], vec![], vec![]);
        for j in 0..ny {
            for i in 0..nx {
                let c = j * nx + i;
                if j > 0 { ci.push((c - nx) as i32); va.push(-1.0 - vy); }
                if i > 0 { ci.push((c - 1) as i32); va.push(-1.0 - vx); }
                ci.push(c as i32); va.push(4.0 + vx + vy);
                if i + 1 < nx { ci.push((c + 1) as i32); va.push(-1.0); }
                if j + 1 < ny { ci.push((c + nx) as i32); va.push(-1.0); }
                rp.push(ci.len() as i32);
            }
        }
        let b = (0..nx * ny).map(|k| ((k * 37 % 11) as f64) - 3.0).collect();
        (rp, ci, va, b)
    }

    fn check_residual(rp: &[i32], ci: &[i32], va: &[f64], b: &[f64], x: &[f64]) -> f64 {
        let n = b.len();
        let mut rn = 0.0;
        for i in 0..n {
            let mut s = 0.0;
            for k in rp[i] as usize..rp[i + 1] as usize { s += va[k] * x[ci[k] as usize]; }
            rn += (b[i] - s) * (b[i] - s);
        }
        rn.sqrt() / norm(b)
    }

    fn bicg(sys: &(Vec<i32>, Vec<i32>, Vec<f64>, Vec<f64>), pc: i32, tol: f64, max_iter: i32) -> (i32, f64, Vec<f64>) {
        let (rp, ci, va, b) = sys;
        let mut x = vec![0.0; b.len()];
        let mut res = -1.0;
        let it = unsafe { og_csr_bicgstab(b.len(), rp.as_ptr(), ci.as_ptr(), va.as_ptr(), va.len(), b.as_ptr(), x.as_mut_ptr(), tol, max_iter, pc, &mut res) };
        (it, res, x)
    }

    fn gm(sys: &(Vec<i32>, Vec<i32>, Vec<f64>, Vec<f64>), pc: i32, tol: f64, max_iter: i32, restart: i32) -> (i32, f64, Vec<f64>) {
        let (rp, ci, va, b) = sys;
        let mut x = vec![0.0; b.len()];
        let mut res = -1.0;
        let it = unsafe { og_csr_gmres(b.len(), rp.as_ptr(), ci.as_ptr(), va.as_ptr(), va.len(), b.as_ptr(), x.as_mut_ptr(), tol, max_iter, restart, pc, &mut res) };
        (it, res, x)
    }

    #[test]
    fn bicgstab_tridiagonal_convection_diffusion_all_preconditioners() {
        let sys = conv_diff_1d(200, 0.8);
        for pc in [OG_PRECOND_NONE, OG_PRECOND_JACOBI, OG_PRECOND_ILU0] {
            let (it, res, x) = bicg(&sys, pc, 1e-10, 2000);
            assert!(it >= 0, "pc {pc}: code {it}");
            assert!(res < 1e-10, "pc {pc}: residual {res}");
            assert!((check_residual(&sys.0, &sys.1, &sys.2, &sys.3, &x) - res).abs() < 1e-12);
        }
        // ILU(0) of a tridiagonal matrix is the exact LU: one iteration.
        let (it, _, _) = bicg(&sys, OG_PRECOND_ILU0, 1e-10, 2000);
        assert_eq!(it, 1);
    }

    #[test]
    fn ilu0_needs_far_fewer_iterations_than_none() {
        let sys = conv_diff_2d(40, 40, 0.7, 0.3);
        let (it_none, res_none, _) = bicg(&sys, OG_PRECOND_NONE, 1e-10, 5000);
        let (it_ilu, res_ilu, _) = bicg(&sys, OG_PRECOND_ILU0, 1e-10, 5000);
        assert!(res_none < 1e-10 && res_ilu < 1e-10);
        assert!(it_ilu * 2 < it_none, "ilu {it_ilu} vs none {it_none}");
        let (g_none, gr_none, _) = gm(&sys, OG_PRECOND_NONE, 1e-10, 20000, 30);
        let (g_ilu, gr_ilu, _) = gm(&sys, OG_PRECOND_ILU0, 1e-10, 20000, 30);
        assert!(gr_none < 1e-10 && gr_ilu < 1e-10);
        assert!(g_ilu * 2 < g_none, "gmres ilu {g_ilu} vs none {g_none}");
    }

    #[test]
    fn gmres_agrees_with_bicgstab() {
        let sys = conv_diff_2d(30, 25, 1.5, -0.4);
        for pc in [OG_PRECOND_NONE, OG_PRECOND_JACOBI, OG_PRECOND_ILU0] {
            let (_, r1, x1) = bicg(&sys, pc, 1e-11, 5000);
            let (_, r2, x2) = gm(&sys, pc, 1e-11, 20000, 20);
            assert!(r1 < 1e-11 && r2 < 1e-11, "pc {pc}: {r1} {r2}");
            let xn = norm(&x1);
            let diff: f64 = x1.iter().zip(&x2).map(|(a, b)| (a - b) * (a - b)).sum::<f64>().sqrt();
            assert!(diff / xn < 1e-8, "pc {pc}: rel diff {}", diff / xn);
        }
        // restart larger than n is clamped; full GMRES converges in <= n steps on a small system.
        let small = conv_diff_1d(12, 0.5);
        let (it, res, _) = gm(&small, OG_PRECOND_NONE, 1e-12, 100, 1000);
        assert!(res < 1e-12 && it <= 13, "it {it} res {res}");
    }

    #[test]
    fn zero_rhs_and_initial_guess() {
        let (rp, ci, va, _) = conv_diff_1d(10, 0.3);
        let b = vec![0.0; 10];
        let mut x = vec![5.0; 10];
        let mut res = -1.0;
        let it = unsafe { og_csr_bicgstab(10, rp.as_ptr(), ci.as_ptr(), va.as_ptr(), va.len(), b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 2, &mut res) };
        assert_eq!(it, OG_OK);
        assert_eq!(res, 0.0);
        assert!(x.iter().all(|v| *v == 0.0));
        // exact initial guess: zero iterations
        let sys = conv_diff_1d(50, 0.3);
        let (_, _, xs) = bicg(&sys, 2, 1e-12, 100);
        let mut x0 = xs.clone();
        let it = unsafe { og_csr_gmres(50, sys.0.as_ptr(), sys.1.as_ptr(), sys.2.as_ptr(), sys.2.len(), sys.3.as_ptr(), x0.as_mut_ptr(), 1e-10, 100, 10, 2, &mut res) };
        assert_eq!(it, 0);
        assert!(res < 1e-10);
    }

    #[test]
    fn bad_input_is_rejected() {
        // missing diagonal in row 1 → ILU(0) rejects; Jacobi/None accept the structure.
        let rp = [0i32, 2, 3, 5];
        let ci = [0i32, 1, 0, 1, 2];
        let va = [4.0, -1.0, -1.0, -1.0, 4.0];
        let b = [1.0, 2.0, 3.0];
        let mut x = [0.0; 3];
        let mut res = 0.0;
        let code = unsafe { og_csr_bicgstab(3, rp.as_ptr(), ci.as_ptr(), va.as_ptr(), 5, b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 2, &mut res) };
        assert_eq!(code, OG_ERR_ARG);
        let code = unsafe { og_csr_gmres(3, rp.as_ptr(), ci.as_ptr(), va.as_ptr(), 5, b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 5, 2, &mut res) };
        assert_eq!(code, OG_ERR_ARG);
        let code = unsafe { og_csr_bicgstab(3, rp.as_ptr(), ci.as_ptr(), va.as_ptr(), 5, b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 1, &mut res) };
        assert!(code >= 0);
        // unsorted columns → ILU(0) rejects
        let rp2 = [0i32, 2, 4];
        let ci2 = [1i32, 0, 0, 1];
        let va2 = [1.0, 3.0, 1.0, 3.0];
        let code = unsafe { og_csr_bicgstab(2, rp2.as_ptr(), ci2.as_ptr(), va2.as_ptr(), 4, b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 2, &mut res) };
        assert_eq!(code, OG_ERR_ARG);
        // out-of-range column / non-monotone row_ptr → rejected for every preconditioner
        let ci_bad = [0i32, 7, 0, 1, 2];
        let code = unsafe { og_csr_bicgstab(3, rp.as_ptr(), ci_bad.as_ptr(), va.as_ptr(), 5, b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 0, &mut res) };
        assert_eq!(code, OG_ERR_ARG);
        let rp_bad = [0i32, 3, 2, 5];
        let code = unsafe { og_csr_gmres(3, rp_bad.as_ptr(), ci.as_ptr(), va.as_ptr(), 5, b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 5, 0, &mut res) };
        assert_eq!(code, OG_ERR_ARG);
        // null pointers
        let code = unsafe { og_csr_bicgstab(3, std::ptr::null(), ci.as_ptr(), va.as_ptr(), 5, b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 2, &mut res) };
        assert_eq!(code, OG_ERR_NULL);
        let code = unsafe { og_csr_gmres(3, rp.as_ptr(), ci.as_ptr(), va.as_ptr(), 5, b.as_ptr(), std::ptr::null_mut(), 1e-10, 100, 5, 2, &mut res) };
        assert_eq!(code, OG_ERR_NULL);
        // bad scalar arguments
        let code = unsafe { og_csr_gmres(3, rp.as_ptr(), ci.as_ptr(), va.as_ptr(), 5, b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 0, 1, &mut res) };
        assert_eq!(code, OG_ERR_ARG);
        let code = unsafe { og_csr_bicgstab(3, rp.as_ptr(), ci.as_ptr(), va.as_ptr(), 5, b.as_ptr(), x.as_mut_ptr(), 1e-10, 100, 3, &mut res) };
        assert_eq!(code, OG_ERR_ARG);
    }

    #[test]
    #[ignore]
    fn bench_100k() {
        let sys = conv_diff_2d(316, 316, 0.7, 0.3);
        for pc in [1, 2] {
            let t = std::time::Instant::now();
            let (it, res, _) = bicg(&sys, pc, 1e-8, 5000);
            println!("bicgstab pc {pc}: {it} it {res:e} {:?}", t.elapsed());
            let t = std::time::Instant::now();
            let (it, res, _) = gm(&sys, pc, 1e-8, 5000, 30);
            println!("gmres pc {pc}: {it} it {res:e} {:?}", t.elapsed());
        }
    }

    #[test]
    fn not_converged_returns_max_iter_with_true_residual() {
        let sys = conv_diff_2d(30, 30, 0.5, 0.5);
        let (it, res, x) = bicg(&sys, OG_PRECOND_NONE, 1e-14, 3);
        assert_eq!(it, 3);
        assert!(res > 1e-14);
        assert!((check_residual(&sys.0, &sys.1, &sys.2, &sys.3, &x) - res).abs() < 1e-12);
        let (it, res, _) = gm(&sys, OG_PRECOND_NONE, 1e-14, 7, 5);
        assert_eq!(it, 7);
        assert!(res > 1e-14);
    }
}
