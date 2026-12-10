//! GPU sparse SPD solve: f32 Jacobi-PCG on the GPU, f64 iterative refinement on the CPU.
//!
//! Outer loop (f64, CPU): `r = b − A·x`; solve `A·d ≈ r` on the GPU; `x += d`; until
//! `‖r‖₂ ≤ tol·‖b‖₂` or the inner-iteration budget is spent. Jacobi preconditioning is applied as
//! the symmetric scaling `Â = D^-½·A·D^-½` (unit diagonal), the form that loses least in single
//! precision; each inner solve starts from zero with the scaled residual normalised to unit length,
//! which keeps every f32 quantity in range. Because the residual is recomputed in double
//! precision, the final accuracy is that of an f64 solver even though the GPU works in f32.

use std::sync::OnceLock;

use super::context::{self, pipeline, storage_entry, uniform_entry, GpuContext};
use super::GpuError;

const WG: u32 = 256;

struct Pipelines {
    layout: wgpu::BindGroupLayout,
    init: wgpu::ComputePipeline,
    finalize_init: wgpu::ComputePipeline,
    spmv: wgpu::ComputePipeline,
    finalize_alpha: wgpu::ComputePipeline,
    update_xr: wgpu::ComputePipeline,
    finalize_beta: wgpu::ComputePipeline,
    update_p: wgpu::ComputePipeline,
}

static PIPELINES: OnceLock<Pipelines> = OnceLock::new();

fn pipelines(ctx: &GpuContext) -> &'static Pipelines {
    PIPELINES.get_or_init(|| {
        let module = ctx.device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("pcg.wgsl"),
            source: wgpu::ShaderSource::Wgsl(include_str!("pcg.wgsl").into()),
        });
        let layout = ctx.device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("pcg"),
            entries: &[storage_entry(0, true), storage_entry(1, true), storage_entry(2, false), storage_entry(3, false), storage_entry(4, false), uniform_entry(5)],
        });
        let pl = ctx.device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor { label: Some("pcg"), bind_group_layouts: &[Some(&layout)], immediate_size: 0 });
        Pipelines {
            init: pipeline(ctx, &pl, &module, "init"),
            finalize_init: pipeline(ctx, &pl, &module, "finalize_init"),
            spmv: pipeline(ctx, &pl, &module, "spmv"),
            finalize_alpha: pipeline(ctx, &pl, &module, "finalize_alpha"),
            update_xr: pipeline(ctx, &pl, &module, "update_xr"),
            finalize_beta: pipeline(ctx, &pl, &module, "finalize_beta"),
            update_p: pipeline(ctx, &pl, &module, "update_p"),
            layout,
        }
    })
}

/// Checks CSR structure: monotone row pointers starting at 0 and ending at nnz, columns in range.
pub(crate) fn validate_csr(n: usize, rp: &[i32], ci: &[i32], nnz: usize) -> Result<(), GpuError> {
    if rp.len() != n + 1 || rp[0] != 0 || rp[n] as usize != nnz || ci.len() != nnz {
        return Err(GpuError::Invalid("row pointers do not match nnz".into()));
    }
    if rp.windows(2).any(|w| w[1] < w[0]) {
        return Err(GpuError::Invalid("row pointers are not monotone".into()));
    }
    if ci.iter().any(|&c| c < 0 || c as usize >= n) {
        return Err(GpuError::Invalid("column index out of range".into()));
    }
    Ok(())
}

fn residual(n: usize, rp: &[i32], ci: &[i32], va: &[f64], b: &[f64], x: &[f64], r: &mut [f64]) -> f64 {
    let mut ss = 0.0;
    for i in 0..n {
        let mut s = 0.0;
        for k in rp[i] as usize..rp[i + 1] as usize {
            s += va[k] * x[ci[k] as usize];
        }
        r[i] = b[i] - s;
        ss += r[i] * r[i];
    }
    ss.sqrt()
}

/// Solves `A·x = b` (SPD, full CSR) starting from the initial guess in `x`. Stops when
/// `‖b − A·x‖₂ ≤ tol·‖b‖₂` (f64) or after `max_iter` GPU CG iterations in total.
/// Returns (GPU iterations, final relative residual).
pub fn csr_pcg(n: usize, rp: &[i32], ci: &[i32], va: &[f64], b: &[f64], x: &mut [f64], tol: f64, max_iter: usize) -> Result<(usize, f64), GpuError> {
    super::probe().map_err(GpuError::Unavailable)?;
    validate_csr(n, rp, ci, va.len())?;
    let ctx = context::get().map_err(GpuError::Unavailable)?;
    let nnz = va.len();
    let mut diag = vec![0.0f64; n];
    for i in 0..n {
        for k in rp[i] as usize..rp[i + 1] as usize {
            if ci[k] as usize == i {
                diag[i] += va[k];
            }
        }
        if !(diag[i] > 0.0) || !diag[i].is_finite() {
            return Err(GpuError::Invalid(format!("diagonal entry {i} is not positive")));
        }
    }
    let bnorm = b.iter().map(|v| v * v).sum::<f64>().sqrt();
    if !bnorm.is_finite() {
        return Err(GpuError::Invalid("right-hand side is not finite".into()));
    }
    if bnorm == 0.0 {
        x.iter_mut().for_each(|v| *v = 0.0);
        return Ok((0, 0.0));
    }
    let mut r = vec![0.0f64; n];
    let mut rnorm = residual(n, rp, ci, va, b, x, &mut r);
    if rnorm <= tol * bnorm {
        return Ok((0, rnorm / bnorm));
    }

    let nwg = (n as u32).div_ceil(WG);
    if nwg > ctx.limits.max_compute_workgroups_per_dimension {
        return Err(GpuError::Invalid("system too large for one dispatch dimension".into()));
    }
    ctx.check_binding(((n + 1 + nnz) * 4) as u64, "CSR indices")?;
    ctx.check_binding((nnz * 4) as u64, "CSR values")?;
    ctx.check_binding((5 * n * 4) as u64, "PCG vectors")?;

    let dinv_sqrt: Vec<f64> = diag.iter().map(|&d| 1.0 / d.sqrt()).collect();
    let mut idx: Vec<u32> = Vec::with_capacity(n + 1 + nnz);
    idx.extend(rp.iter().map(|&p| p as u32));
    idx.extend(ci.iter().map(|&c| c as u32));
    let mut vals: Vec<f32> = Vec::with_capacity(nnz);
    for i in 0..n {
        for k in rp[i] as usize..rp[i + 1] as usize {
            vals.push((va[k] * dinv_sqrt[i] * dinv_sqrt[ci[k] as usize]) as f32);
        }
    }
    // v = [minv | x | r | p | q]; the scaled matrix has a unit diagonal, so minv = 1.
    let mut init = vec![0.0f32; 5 * n];
    init[..n].iter_mut().for_each(|v| *v = 1.0);
    let params: [u32; 4] = [n as u32, nwg, (n + 1) as u32, 0];

    let _guard = ctx.lock.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
    let pl = pipelines(ctx);
    let idx_buf = ctx.storage_buffer("pcg idx", (idx.len() * 4) as u64, false);
    let val_buf = ctx.storage_buffer("pcg vals", (vals.len() * 4) as u64, false);
    let vecs = ctx.storage_buffer("pcg vecs", (init.len() * 4) as u64, true);
    let partials = ctx.storage_buffer("pcg partials", (2 * nwg as u64) * 4, false);
    let scalars = ctx.storage_buffer("pcg scalars", 16 * 4, true);
    let uniform = ctx.uniform_buffer("pcg params", 16);
    ctx.queue.write_buffer(&idx_buf, 0, bytemuck::cast_slice(&idx));
    if !vals.is_empty() {
        ctx.queue.write_buffer(&val_buf, 0, bytemuck::cast_slice(&vals));
    }
    ctx.queue.write_buffer(&vecs, 0, bytemuck::cast_slice(&init));
    ctx.queue.write_buffer(&uniform, 0, bytemuck::cast_slice(&params));
    let bind_group = ctx.device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("pcg"),
        layout: &pl.layout,
        entries: &[
            wgpu::BindGroupEntry { binding: 0, resource: idx_buf.as_entire_binding() },
            wgpu::BindGroupEntry { binding: 1, resource: val_buf.as_entire_binding() },
            wgpu::BindGroupEntry { binding: 2, resource: vecs.as_entire_binding() },
            wgpu::BindGroupEntry { binding: 3, resource: partials.as_entire_binding() },
            wgpu::BindGroupEntry { binding: 4, resource: scalars.as_entire_binding() },
            wgpu::BindGroupEntry { binding: 5, resource: uniform.as_entire_binding() },
        ],
    });
    let readback_s = ctx.readback_buffer("pcg s readback", 16 * 4);
    let readback_x = ctx.readback_buffer("pcg x readback", (n * 4) as u64);
    let nb = (n * 4) as u64;
    let zeros = vec![0.0f32; n];
    let mut y = vec![0.0f32; n];
    let mut r_new = vec![0.0f64; n];
    let mut total = 0usize;

    while rnorm > tol * bnorm && total < max_iter {
        // Â·(D^½ d) = D^-½ r, normalised to unit length.
        let mut sr: Vec<f64> = r.iter().zip(&dinv_sqrt).map(|(&v, &s)| v * s).collect();
        let snorm = sr.iter().map(|v| v * v).sum::<f64>().sqrt();
        if !(snorm > 0.0) || !snorm.is_finite() {
            break;
        }
        sr.iter_mut().for_each(|v| *v /= snorm);
        let rhat: Vec<f32> = sr.iter().map(|&v| v as f32).collect();
        // Inner tolerance: what the outer loop still needs (with margin), but no tighter than f32 allows.
        let inner_tol = (0.5 * tol * bnorm / rnorm).clamp(2e-6, 0.1);
        let tol2 = inner_tol * inner_tol;

        ctx.queue.write_buffer(&vecs, nb, bytemuck::cast_slice(&zeros));
        ctx.queue.write_buffer(&vecs, 2 * nb, bytemuck::cast_slice(&rhat));
        let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("pcg init") });
        {
            let mut pass = enc.begin_compute_pass(&wgpu::ComputePassDescriptor { label: None, timestamp_writes: None });
            pass.set_bind_group(0, &bind_group, &[]);
            pass.set_pipeline(&pl.init);
            pass.dispatch_workgroups(nwg, 1, 1);
            pass.set_pipeline(&pl.finalize_init);
            pass.dispatch_workgroups(1, 1, 1);
        }
        ctx.queue.submit([enc.finish()]);

        let mut inner = 0usize;
        let mut batch = 8usize;
        let mut best = f64::INFINITY;
        let mut since_best = 0usize;
        while total + inner < max_iter {
            let k = batch.min(max_iter - total - inner);
            let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("pcg iterations") });
            {
                let mut pass = enc.begin_compute_pass(&wgpu::ComputePassDescriptor { label: None, timestamp_writes: None });
                pass.set_bind_group(0, &bind_group, &[]);
                for _ in 0..k {
                    pass.set_pipeline(&pl.spmv);
                    pass.dispatch_workgroups(nwg, 1, 1);
                    pass.set_pipeline(&pl.finalize_alpha);
                    pass.dispatch_workgroups(1, 1, 1);
                    pass.set_pipeline(&pl.update_xr);
                    pass.dispatch_workgroups(nwg, 1, 1);
                    pass.set_pipeline(&pl.finalize_beta);
                    pass.dispatch_workgroups(1, 1, 1);
                    pass.set_pipeline(&pl.update_p);
                    pass.dispatch_workgroups(nwg, 1, 1);
                }
            }
            enc.copy_buffer_to_buffer(&scalars, 0, &readback_s, 0, 64);
            ctx.queue.submit([enc.finish()]);
            inner += k;
            let s = ctx.read_f32(&readback_s, 16).map_err(GpuError::Device)?;
            let rr = s[4] as f64;
            if !rr.is_finite() {
                return Err(GpuError::Device("PCG produced a non-finite residual".into()));
            }
            if rr <= tol2 || s[5] != 0.0 {
                break;
            }
            if rr < 0.5 * best {
                best = rr;
                since_best = 0;
            } else {
                since_best += k;
                if since_best >= 400 {
                    break; // single-precision stagnation; the outer loop takes over
                }
            }
            batch = (batch * 2).min(64);
        }
        total += inner;
        let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("pcg read x") });
        enc.copy_buffer_to_buffer(&vecs, nb, &readback_x, 0, nb);
        ctx.queue.submit([enc.finish()]);
        ctx.read_f32_into(&readback_x, &mut y).map_err(GpuError::Device)?;

        for i in 0..n {
            x[i] += snorm * dinv_sqrt[i] * y[i] as f64;
        }
        let new_norm = residual(n, rp, ci, va, b, x, &mut r_new);
        if !(new_norm < rnorm) {
            // No progress: undo the correction and stop.
            for i in 0..n {
                x[i] -= snorm * dinv_sqrt[i] * y[i] as f64;
            }
            break;
        }
        std::mem::swap(&mut r, &mut r_new);
        rnorm = new_norm;
    }
    Ok((total, rnorm / bnorm))
}

#[cfg(test)]
mod tests {
    use super::*;

    /// 2D 5-point Laplacian (full CSR) with a small shift so it is strictly SPD.
    pub(crate) fn laplacian_2d(m: usize) -> (usize, Vec<i32>, Vec<i32>, Vec<f64>) {
        let n = m * m;
        let (mut rp, mut ci, mut v) = (vec![0i32], Vec::new(), Vec::new());
        for j in 0..m {
            for i in 0..m {
                let k = j * m + i;
                let mut push = |c: usize, val: f64| {
                    ci.push(c as i32);
                    v.push(val);
                };
                if j > 0 { push(k - m, -1.0); }
                if i > 0 { push(k - 1, -1.0); }
                push(k, 4.0 + 1e-3);
                if i + 1 < m { push(k + 1, -1.0); }
                if j + 1 < m { push(k + m, -1.0); }
                rp.push(ci.len() as i32);
            }
        }
        (n, rp, ci, v)
    }

    #[test]
    fn gpu_pcg_matches_cpu_pcg() {
        if let Err(e) = super::super::probe() {
            eprintln!("skipping GPU test: {e}");
            return;
        }
        let (n, rp, ci, v) = laplacian_2d(40);
        let b: Vec<f64> = (0..n).map(|i| ((i * 7) % 13) as f64 - 6.0).collect();
        let mut x_ref = vec![0.0; n];
        let mut res_ref = 0.0;
        let it = unsafe { crate::reservoir::og_csr_pcg(n, rp.as_ptr(), ci.as_ptr(), v.as_ptr(), v.len(), b.as_ptr(), x_ref.as_mut_ptr(), 1e-12, 10_000, &mut res_ref) };
        assert!(it > 0);
        let mut x = vec![0.0; n];
        let (iters, rel) = csr_pcg(n, &rp, &ci, &v, &b, &mut x, 1e-10, 10_000).unwrap();
        assert!(iters > 0 && rel <= 1e-10, "iters {iters}, residual {rel}");
        let err = x.iter().zip(&x_ref).map(|(a, b)| (a - b).abs()).fold(0.0, f64::max);
        let scale = x_ref.iter().map(|a| a.abs()).fold(0.0, f64::max);
        assert!(err <= 1e-8 * scale, "max error {err} vs scale {scale}");
    }

    /// `cargo test --release --features gpu -- --ignored --nocapture bench`
    #[test]
    #[ignore]
    fn gpu_pcg_bench_100k() {
        if super::super::probe().is_err() { return; }
        let (n, rp, ci, v) = laplacian_2d(316);
        let b: Vec<f64> = (0..n).map(|i| (i as f64 * 0.01).sin()).collect();
        for _ in 0..2 {
            let mut x = vec![0.0; n];
            let t = std::time::Instant::now();
            let (it, rel) = csr_pcg(n, &rp, &ci, &v, &b, &mut x, 1e-8, 20_000).unwrap();
            eprintln!("gpu pcg n={n}: {it} iterations, residual {rel:.2e}, {:?}", t.elapsed());
        }
    }
}
