//! OilGas.Native.Seismic — SEG-Y sample conversion and trace kernels.

use crate::{slice, slice_mut, OG_ERR_ARG, OG_ERR_NULL, OG_OK};

/// Convert one big-endian IBM System/360 float (as u32) to IEEE f32.
#[inline]
pub fn ibm_to_ieee(word: u32) -> f32 {
    let sign = if word >> 31 != 0 { -1.0f64 } else { 1.0 };
    let exp = ((word >> 24) & 0x7f) as i32;
    let frac = (word & 0x00ff_ffff) as f64;
    if frac == 0.0 { return 0.0; }
    (sign * frac / 16_777_216.0 * 16f64.powi(exp - 64)) as f32
}

/// Convert IEEE f32 to IBM float word (big-endian bit layout in a u32).
#[inline]
pub fn ieee_to_ibm(value: f32) -> u32 {
    if value == 0.0 || !value.is_finite() { return 0; }
    let sign: u32 = if value < 0.0 { 0x8000_0000 } else { 0 };
    let mut v = value.abs() as f64;
    let mut exp: i32 = 64;
    while v >= 1.0 { v /= 16.0; exp += 1; }
    while v < 0.0625 { v *= 16.0; exp -= 1; }
    if exp <= 0 { return 0; }
    if exp > 127 { return sign | 0x7fff_ffff; }
    let frac = (v * 16_777_216.0).round() as u32 & 0x00ff_ffff;
    sign | ((exp as u32) << 24) | frac
}

/// Decode n big-endian IBM floats from `src` (4*n bytes) into `dst`.
///
/// # Safety
/// `src` must hold 4*n bytes, `dst` n f32 values.
#[no_mangle]
pub unsafe extern "C" fn og_ibm_to_ieee(src: *const u8, dst: *mut f32, n: usize) -> i32 { crate::guard(|| {
    let (Some(s), Some(d)) = (slice(src, n * 4), slice_mut(dst, n)) else { return OG_ERR_NULL };
    for (i, out) in d.iter_mut().enumerate() {
        let w = u32::from_be_bytes([s[4 * i], s[4 * i + 1], s[4 * i + 2], s[4 * i + 3]]);
        *out = ibm_to_ieee(w);
    }
    OG_OK
})
}

/// Encode n f32 values as big-endian IBM floats into `dst` (4*n bytes).
///
/// # Safety
/// `src` must hold n f32 values, `dst` 4*n bytes.
#[no_mangle]
pub unsafe extern "C" fn og_ieee_to_ibm(src: *const f32, dst: *mut u8, n: usize) -> i32 { crate::guard(|| {
    let (Some(s), Some(d)) = (slice(src, n), slice_mut(dst, n * 4)) else { return OG_ERR_NULL };
    for i in 0..n {
        d[4 * i..4 * i + 4].copy_from_slice(&ieee_to_ibm(s[i]).to_be_bytes());
    }
    OG_OK
})
}

/// Full linear convolution: out has length nx + nh - 1.
///
/// # Safety
/// Pointers must be valid for the given lengths.
#[no_mangle]
pub unsafe extern "C" fn og_convolve(x: *const f64, nx: usize, h: *const f64, nh: usize, out: *mut f64) -> i32 { crate::guard(|| {
    if nx == 0 || nh == 0 { return OG_ERR_ARG; }
    let (Some(x), Some(h), Some(o)) = (slice(x, nx), slice(h, nh), slice_mut(out, nx + nh - 1)) else { return OG_ERR_NULL };
    o.fill(0.0);
    for i in 0..nx {
        let xi = x[i];
        if xi == 0.0 { continue; }
        let row = &mut o[i..i + nh];
        for (r, hv) in row.iter_mut().zip(h.iter()) { *r += xi * hv; }
    }
    OG_OK
})
}

/// Automatic gain control with a centered RMS window of `window` samples, applied to `ntraces`
/// traces of `ns` samples each stored contiguously (trace-major). Traces run in parallel.
///
/// # Safety
/// `data` and `out` must hold ntraces*ns f32 values.
#[no_mangle]
pub unsafe extern "C" fn og_agc(data: *const f32, out: *mut f32, ntraces: usize, ns: usize, window: usize) -> i32 { crate::guard(|| {
    if ns == 0 || window == 0 { return OG_ERR_ARG; }
    let total = ntraces * ns;
    let (Some(d), Some(o)) = (slice(data, total), slice_mut(out, total)) else { return OG_ERR_NULL };
    let threads = std::thread::available_parallelism().map(|n| n.get()).unwrap_or(1).max(1);
    let per = ntraces.div_ceil(threads).max(1);
    std::thread::scope(|sc| {
        for (src, dst) in d.chunks(per * ns).zip(o.chunks_mut(per * ns)) {
            sc.spawn(move || {
                for (t, tr) in src.chunks(ns).enumerate() {
                    agc_trace(tr, &mut dst[t * ns..(t + 1) * ns], window);
                }
            });
        }
    });
    OG_OK
})
}

fn agc_trace(tr: &[f32], out: &mut [f32], window: usize) {
    let n = tr.len();
    let half = window / 2;
    // prefix sum of squares for O(n) windowed RMS
    let mut ps = vec![0f64; n + 1];
    for i in 0..n { ps[i + 1] = ps[i] + (tr[i] as f64) * (tr[i] as f64); }
    for i in 0..n {
        let a = i.saturating_sub(half);
        let b = (i + half + 1).min(n);
        let rms = ((ps[b] - ps[a]) / (b - a) as f64).sqrt();
        out[i] = if rms > 1e-30 { (tr[i] as f64 / rms) as f32 } else { 0.0 };
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ibm_roundtrip() {
        for v in [1.0f32, -118.625, 0.15625, 3.14159, 1e-5, 123456.0] {
            let back = ibm_to_ieee(ieee_to_ibm(v));
            assert!(((back - v) / v).abs() < 1e-6, "{v} -> {back}");
        }
        // Classic example: -118.625 = 0xC276A000
        assert_eq!(ieee_to_ibm(-118.625), 0xC276_A000);
    }
}
