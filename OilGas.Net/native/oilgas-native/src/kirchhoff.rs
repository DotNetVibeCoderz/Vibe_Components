//! OilGas.Native.Seismic — post-stack 2D Kirchhoff time migration (CPU reference, multi-threaded).
//!
//! Exploding-reflector model on a zero-offset (stacked) section. For every output sample at trace
//! `ix`, two-way time `t0 = it0·Δt`, the image is the weighted sum along the diffraction hyperbola
//!
//! ```text
//! t(ia) = sqrt(t0² + (2·h / v)²),   h = |ia − ix|·Δx,   |ia − ix| ≤ aperture
//! I(ix, t0) = Σ_ia  w · D(ia, t),   w = Δx · (t0 / t) / sqrt(v · t)
//! ```
//!
//! where `v` is the RMS velocity at `t0` (constant, or one value per output sample),
//! `t0/t = cos θ` is the obliquity factor and `1/sqrt(v t)` the 2D cylindrical spreading
//! correction. `D(ia, t)` is linearly interpolated; samples beyond the trace end are skipped.
//! The ρ (half-derivative) filter of the full Kirchhoff integral is not applied: the image has the
//! phase of the input wavelet shifted by 45°, which is the usual convention for a "simple"
//! summation migration (apply a √(iω) filter beforehand for true-phase output).
//!
//! The same formula, evaluated in f64, is implemented by the managed fallback in
//! `OilGas.Interop.Rust.NativeSeismic.ManagedKirchhoffTime2D` and in f32 by the GPU kernel
//! (`gpu/kirchhoff.wgsl`).

use crate::{slice, slice_mut, OG_ERR_ARG, OG_ERR_NULL, OG_OK};

/// Migration geometry shared by the CPU and GPU paths.
#[derive(Debug, Clone, Copy)]
pub struct KirchhoffParams {
    pub ntraces: usize,
    pub ns: usize,
    /// Trace spacing in metres.
    pub dx: f64,
    /// Sample interval in seconds.
    pub dt: f64,
    /// Half-aperture in traces.
    pub aperture: usize,
}

/// Validates the arguments shared by `og_kirchhoff2d` and `og_gpu_kirchhoff2d`.
pub(crate) fn validate(ntraces: usize, ns: usize, dx_m: f64, dt_ms: f64, velocity_mps: f64, has_vrms: bool, aperture: i32) -> Option<KirchhoffParams> {
    if ntraces == 0 || ns == 0 || !(dx_m > 0.0) || !dx_m.is_finite() || !(dt_ms > 0.0) || !dt_ms.is_finite() || aperture < 0 {
        return None;
    }
    if !has_vrms && (!(velocity_mps > 0.0) || !velocity_mps.is_finite()) {
        return None;
    }
    ntraces.checked_mul(ns)?;
    Some(KirchhoffParams { ntraces, ns, dx: dx_m, dt: dt_ms * 1e-3, aperture: aperture as usize })
}

/// Migrates one output trace `ix` into `out` (length ns). `vel` holds ns RMS velocities.
pub fn migrate_trace(section: &[f32], vel: &[f64], p: &KirchhoffParams, ix: usize, out: &mut [f32]) {
    let ns = p.ns;
    let a0 = ix.saturating_sub(p.aperture);
    let a1 = (ix + p.aperture).min(p.ntraces - 1);
    let inv_dt = 1.0 / p.dt;
    let tmax = (ns - 1) as f64;
    for (it0, o) in out.iter_mut().enumerate() {
        let t0 = it0 as f64 * p.dt;
        let v = vel[it0];
        if !(v > 0.0) {
            *o = 0.0;
            continue;
        }
        let k = 2.0 / v;
        let mut acc = 0.0f64;
        for ia in a0..=a1 {
            let h = (ia as f64 - ix as f64) * p.dx;
            let th = k * h;
            let t = (t0 * t0 + th * th).sqrt();
            let s = t * inv_dt;
            if s > tmax {
                continue;
            }
            let i0 = s as usize;
            let frac = s - i0 as f64;
            let tr = &section[ia * ns..(ia + 1) * ns];
            let d = if i0 + 1 < ns { tr[i0] as f64 * (1.0 - frac) + tr[i0 + 1] as f64 * frac } else { tr[i0] as f64 };
            let tw = t.max(0.5 * p.dt);
            let cos = if t > 0.0 { t0 / t } else { 1.0 };
            acc += p.dx * cos / (v * tw).sqrt() * d;
        }
        *o = acc as f32;
    }
}

/// Multi-threaded migration of a whole section (trace-major `section` and `image`).
pub fn migrate(section: &[f32], vel: &[f64], p: &KirchhoffParams, image: &mut [f32]) {
    let ns = p.ns;
    let threads = std::thread::available_parallelism().map(|n| n.get()).unwrap_or(1).max(1);
    let per = p.ntraces.div_ceil(threads).max(1);
    std::thread::scope(|sc| {
        for (c, chunk) in image.chunks_mut(per * ns).enumerate() {
            sc.spawn(move || {
                for (k, out) in chunk.chunks_mut(ns).enumerate() {
                    migrate_trace(section, vel, p, c * per + k, out);
                }
            });
        }
    });
}

/// Post-stack 2D Kirchhoff time migration on the CPU (all hardware threads).
///
/// `section` and `image` hold `ntraces · ns` f32 values, trace-major (`[trace][sample]`).
/// `vrms` (nullable) holds `ns` RMS velocities in m/s, one per output two-way time; when null the
/// constant `velocity_mps` is used. `aperture_traces` is the half-aperture in traces.
///
/// # Safety
/// Pointers must be valid for the stated lengths; `image` must not alias `section`.
#[no_mangle]
pub unsafe extern "C" fn og_kirchhoff2d(
    section: *const f32, image: *mut f32, ntraces: usize, ns: usize, dx_m: f64, dt_ms: f64,
    vrms: *const f64, velocity_mps: f64, aperture_traces: i32,
) -> i32 {
    crate::guard(|| {
        let Some(p) = validate(ntraces, ns, dx_m, dt_ms, velocity_mps, !vrms.is_null(), aperture_traces) else { return OG_ERR_ARG };
        let total = ntraces * ns;
        let (Some(sec), Some(img)) = (slice(section, total), slice_mut(image, total)) else { return OG_ERR_NULL };
        let vel: Vec<f64> = match slice(vrms, ns) {
            Some(v) => v.to_vec(),
            None => vec![velocity_mps; ns],
        };
        migrate(sec, &vel, &p, img);
        OG_OK
    })
}

/// Builds a zero-offset section containing the diffraction hyperbola of a point scatterer at
/// trace `ix0`, two-way time `t0` (s), constant velocity `v`: a unit spike (split linearly
/// between the two nearest samples) on every trace. Used by tests in this crate.
#[cfg(test)]
pub(crate) fn point_diffractor(ntraces: usize, ns: usize, dx: f64, dt: f64, v: f64, ix0: usize, t0: f64) -> Vec<f32> {
    let mut d = vec![0.0f32; ntraces * ns];
    for ia in 0..ntraces {
        let h = (ia as f64 - ix0 as f64) * dx;
        let t = (t0 * t0 + (2.0 * h / v).powi(2)).sqrt();
        let s = t / dt;
        let i0 = s as usize;
        if i0 + 1 >= ns {
            continue;
        }
        let f = (s - i0 as f64) as f32;
        d[ia * ns + i0] += 1.0 - f;
        d[ia * ns + i0 + 1] += f;
    }
    d
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn point_diffractor_collapses_to_a_point() {
        let (nt, ns, dx, dt_ms, v) = (121usize, 400usize, 12.5, 4.0, 2500.0);
        let (ix0, it0) = (60usize, 150usize);
        let sec = point_diffractor(nt, ns, dx, dt_ms * 1e-3, v, ix0, it0 as f64 * dt_ms * 1e-3);
        let mut img = vec![0.0f32; nt * ns];
        let code = unsafe { og_kirchhoff2d(sec.as_ptr(), img.as_mut_ptr(), nt, ns, dx, dt_ms, std::ptr::null(), v, 60) };
        assert_eq!(code, OG_OK);
        // Peak of |image| sits on the scatterer.
        let (imax, vmax) = img.iter().enumerate().fold((0, 0.0f32), |b, (i, &x)| if x.abs() > b.1 { (i, x.abs()) } else { b });
        let (px, pt) = (imax / ns, imax % ns);
        assert!(px.abs_diff(ix0) <= 1 && pt.abs_diff(it0) <= 2, "peak at ({px}, {pt}), expected ({ix0}, {it0})");
        // Energy is focused: far from the scatterer the image is small compared with the peak.
        let far = img[(ix0 + 20) * ns + it0].abs().max(img[ix0 * ns + it0 - 40].abs());
        assert!(far < 0.2 * vmax, "far {far} vs peak {vmax}");
        // Per-sample vrms equal to the constant gives the same image.
        let vel = vec![v; ns];
        let mut img2 = vec![0.0f32; nt * ns];
        let code = unsafe { og_kirchhoff2d(sec.as_ptr(), img2.as_mut_ptr(), nt, ns, dx, dt_ms, vel.as_ptr(), 0.0, 60) };
        assert_eq!(code, OG_OK);
        assert_eq!(img, img2);
    }

    #[test]
    fn invalid_arguments_are_rejected() {
        let sec = vec![0.0f32; 4];
        let mut img = vec![0.0f32; 4];
        let bad = unsafe { og_kirchhoff2d(sec.as_ptr(), img.as_mut_ptr(), 2, 2, 10.0, 4.0, std::ptr::null(), -1.0, 5) };
        assert_eq!(bad, OG_ERR_ARG);
        let null = unsafe { og_kirchhoff2d(std::ptr::null(), img.as_mut_ptr(), 2, 2, 10.0, 4.0, std::ptr::null(), 2000.0, 5) };
        assert_eq!(null, OG_ERR_NULL);
    }
}
