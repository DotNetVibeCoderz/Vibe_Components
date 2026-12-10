//! OilGas.Native.Thermo — cubic EOS compressibility factor and Rachford-Rice flash kernels.

use crate::{slice, slice_mut, OG_ERR_ARG, OG_ERR_NOCONV, OG_ERR_NULL, OG_OK};

/// Real roots of x^3 + a2 x^2 + a1 x + a0 = 0. Returns (roots, count) sorted ascending.
pub fn cubic_roots(a2: f64, a1: f64, a0: f64) -> ([f64; 3], usize) {
    let q = (3.0 * a1 - a2 * a2) / 9.0;
    let r = (9.0 * a2 * a1 - 27.0 * a0 - 2.0 * a2 * a2 * a2) / 54.0;
    let disc = q * q * q + r * r;
    let shift = a2 / 3.0;
    if disc > 0.0 {
        let sq = disc.sqrt();
        let s = (r + sq).cbrt();
        let t = (r - sq).cbrt();
        return ([s + t - shift, 0.0, 0.0], 1);
    }
    if q == 0.0 {
        return ([-shift, 0.0, 0.0], 1);
    }
    let theta = (r / (-q * q * q).sqrt()).clamp(-1.0, 1.0).acos();
    let m = 2.0 * (-q).sqrt();
    let mut roots = [
        m * (theta / 3.0).cos() - shift,
        m * ((theta + 2.0 * std::f64::consts::PI) / 3.0).cos() - shift,
        m * ((theta + 4.0 * std::f64::consts::PI) / 3.0).cos() - shift,
    ];
    roots.sort_by(|a, b| a.partial_cmp(b).unwrap());
    (roots, 3)
}

/// Peng-Robinson Z-factor: Z^3 - (1-B) Z^2 + (A - 3B^2 - 2B) Z - (AB - B^2 - B^3) = 0.
/// phase: 0 = liquid (smallest root > B), 1 = vapor (largest root).
pub fn pr_z(a: f64, b: f64, phase: i32) -> f64 {
    let (roots, n) = cubic_roots(-(1.0 - b), a - 3.0 * b * b - 2.0 * b, -(a * b - b * b - b * b * b));
    select_root(&roots[..n], b, phase)
}

/// Soave-Redlich-Kwong Z-factor: Z^3 - Z^2 + (A - B - B^2) Z - AB = 0.
pub fn srk_z(a: f64, b: f64, phase: i32) -> f64 {
    let (roots, n) = cubic_roots(-1.0, a - b - b * b, -a * b);
    select_root(&roots[..n], b, phase)
}

fn select_root(roots: &[f64], b: f64, phase: i32) -> f64 {
    let valid: Vec<f64> = roots.iter().copied().filter(|z| *z > b).collect();
    let pool = if valid.is_empty() { roots } else { &valid[..] };
    if phase == 0 { pool[0] } else { pool[pool.len() - 1] }
}

/// Batch Peng-Robinson (eos = 0) or SRK (eos = 1) Z-factor for n (A, B) pairs.
///
/// # Safety
/// `a`, `b`, `z_out` must point to `n` valid f64 values.
#[no_mangle]
pub unsafe extern "C" fn og_eos_z_batch(a: *const f64, b: *const f64, n: usize, eos: i32, phase: i32, z_out: *mut f64) -> i32 { crate::guard(|| {
    let (Some(a), Some(b), Some(z)) = (slice(a, n), slice(b, n), slice_mut(z_out, n)) else { return OG_ERR_NULL };
    for i in 0..n {
        z[i] = if eos == 1 { srk_z(a[i], b[i], phase) } else { pr_z(a[i], b[i], phase) };
    }
    OG_OK
})
}

/// Rachford-Rice objective: sum z_i (K_i - 1) / (1 + V (K_i - 1)).
fn rr(z: &[f64], k: &[f64], v: f64) -> f64 {
    let mut s = 0.0;
    for i in 0..z.len() {
        let km1 = k[i] - 1.0;
        s += z[i] * km1 / (1.0 + v * km1);
    }
    s
}

/// Solve the Rachford-Rice equation for vapor fraction V with safeguarded Newton/bisection
/// inside the physical window (1/(1-Kmax), 1/(1-Kmin)). Result clamped to [0, 1]
/// (single-phase outcomes return 0 or 1).
pub fn rachford_rice(z: &[f64], k: &[f64]) -> Result<f64, i32> {
    if z.len() != k.len() || z.is_empty() { return Err(OG_ERR_ARG); }
    let kmax = k.iter().cloned().fold(f64::MIN, f64::max);
    let kmin = k.iter().cloned().fold(f64::MAX, f64::min);
    if rr(z, k, 0.0) <= 0.0 { return Ok(0.0); }
    if rr(z, k, 1.0) >= 0.0 { return Ok(1.0); }
    if kmax <= 1.0 || kmin >= 1.0 { return Err(OG_ERR_ARG); }
    let mut lo = (1.0 / (1.0 - kmax)).max(0.0);
    let mut hi = (1.0 / (1.0 - kmin)).min(1.0);
    let mut v = 0.5 * (lo + hi);
    for _ in 0..200 {
        let f = rr(z, k, v);
        if f.abs() < 1e-14 { return Ok(v); }
        if f > 0.0 { lo = v } else { hi = v }
        let mut df = 0.0;
        for i in 0..z.len() {
            let km1 = k[i] - 1.0;
            let d = 1.0 + v * km1;
            df -= z[i] * km1 * km1 / (d * d);
        }
        let mut vn = v - f / df;
        if !(vn > lo && vn < hi) || !vn.is_finite() { vn = 0.5 * (lo + hi); }
        if (vn - v).abs() < 1e-15 { return Ok(vn); }
        v = vn;
    }
    Err(OG_ERR_NOCONV)
}

/// # Safety
/// `z`, `k` must point to `n` f64 values; `v_out` to one f64.
#[no_mangle]
pub unsafe extern "C" fn og_rachford_rice(z: *const f64, k: *const f64, n: usize, v_out: *mut f64) -> i32 { crate::guard(|| {
    let (Some(z), Some(k)) = (slice(z, n), slice(k, n)) else { return OG_ERR_NULL };
    if v_out.is_null() { return OG_ERR_NULL; }
    match rachford_rice(z, k) {
        Ok(v) => { *v_out = v; OG_OK }
        Err(e) => e,
    }
})
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cubic_three_roots() {
        // (x-1)(x-2)(x-3) = x^3 - 6x^2 + 11x - 6
        let (r, n) = cubic_roots(-6.0, 11.0, -6.0);
        assert_eq!(n, 3);
        assert!((r[0] - 1.0).abs() < 1e-9 && (r[2] - 3.0).abs() < 1e-9);
    }

    #[test]
    fn rr_two_component() {
        let z = [0.5, 0.5];
        let k = [2.0, 0.5];
        let v = rachford_rice(&z, &k).unwrap();
        assert!((v - 0.5).abs() < 1e-10);
    }

    #[test]
    fn pr_ideal_gas_limit() {
        assert!((pr_z(1e-8, 1e-8, 1) - 1.0).abs() < 1e-6);
    }
}
