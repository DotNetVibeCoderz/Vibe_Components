//! GPU sparse SPD solver: f32 Jacobi-PCG on the GPU, f64 iterative refinement on the CPU.
//!
//! Outer loop (f64, CPU):  r = b − A·x;  solve A·d ≈ r on the GPU;  x += d;  until
//! ‖r‖₂ ≤ tol·‖b‖₂. The Jacobi preconditioner is applied as a symmetric diagonal scaling
//! Â = D^-½·A·D^-½ (unit diagonal), the form that loses least in single precision; each inner
//! solve starts from zero with the scaled right-hand side normalised to unit length, which keeps
//! every f32 quantity in range. Because
//! the residual is recomputed in double precision, the final accuracy is that of an f64 solver
//! even though the GPU works in single precision (classic mixed-precision refinement).

use std::sync::{Mutex, OnceLock};

use super::context::{self, GpuContext};
use super::csr::{norm2, SymmetricCsr};
use super::{GpuError, SolveStats};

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

fn storage_entry(binding: u32, read_only: bool) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::COMPUTE,
        ty: wgpu::BindingType::Buffer { ty: wgpu::BufferBindingType::Storage { read_only }, has_dynamic_offset: false, min_binding_size: None },
        count: None,
    }
}

pub(crate) fn uniform_entry(binding: u32) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::COMPUTE,
        ty: wgpu::BindingType::Buffer { ty: wgpu::BufferBindingType::Uniform, has_dynamic_offset: false, min_binding_size: None },
        count: None,
    }
}

pub(crate) fn pipeline(ctx: &GpuContext, layout: &wgpu::PipelineLayout, module: &wgpu::ShaderModule, entry: &str) -> wgpu::ComputePipeline {
    ctx.device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
        label: Some(entry),
        layout: Some(layout),
        module,
        entry_point: Some(entry),
        compilation_options: Default::default(),
        cache: None,
    })
}

fn pipelines(ctx: &GpuContext) -> &'static Pipelines {
    PIPELINES.get_or_init(|| {
        let module = ctx.device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("pcg.wgsl"),
            source: wgpu::ShaderSource::Wgsl(include_str!("pcg.wgsl").into()),
        });
        let layout = ctx.device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("pcg"),
            entries: &[
                storage_entry(0, true),
                storage_entry(1, true),
                storage_entry(2, false),
                storage_entry(3, false),
                storage_entry(4, false),
                uniform_entry(5),
            ],
        });
        let pl = ctx.device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("pcg"),
            bind_group_layouts: &[Some(&layout)],
            immediate_size: 0,
        });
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

struct GpuState {
    vecs: wgpu::Buffer,
    scalars: wgpu::Buffer,
    readback_s: wgpu::Buffer,
    readback_x: wgpu::Buffer,
    bind_group: wgpu::BindGroup,
}

/// A symmetric positive-definite matrix uploaded to the GPU, ready for any number of solves.
pub struct SpdGpuSolver {
    ctx: &'static GpuContext,
    a: SymmetricCsr,
    /// D^-½ of the symmetric Jacobi scaling.
    dinv_sqrt: Vec<f64>,
    nwg: u32,
    state: Mutex<GpuState>,
    pub max_inner_per_outer: usize,
    pub inner_tolerance: f32,
}

impl SpdGpuSolver {
    /// Builds and uploads the matrix (CSR: full symmetric or lower triangle; entries above the
    /// diagonal are ignored).
    pub fn new(n: usize, row_ptr: &[i32], col_idx: &[i32], values: &[f64]) -> Result<SpdGpuSolver, GpuError> {
        super::probe().map_err(GpuError::Unavailable)?;
        crate::sparse::validate_csr(n, row_ptr, col_idx, values).map_err(|e| GpuError::Invalid(e.to_string()))?;
        if n == 0 {
            return Err(GpuError::Invalid("empty matrix".into()));
        }
        let ctx = context::get().map_err(GpuError::Unavailable)?;
        let a = SymmetricCsr::from_lower(n, row_ptr, col_idx, values);
        let diag = a.diagonal();
        for (i, &d) in diag.iter().enumerate() {
            if !(d > 0.0) || !d.is_finite() {
                return Err(GpuError::Invalid(format!("diagonal entry {i} is not positive")));
            }
        }
        let dinv_sqrt: Vec<f64> = diag.iter().map(|&d| 1.0 / d.sqrt()).collect();
        let nwg = ((n as u32) + WG - 1) / WG;
        if nwg > ctx.limits.max_compute_workgroups_per_dimension {
            return Err(GpuError::Invalid("system too large for one dispatch dimension".into()));
        }
        let nnz = a.nnz();
        let idx_len = n + 1 + nnz;
        ctx.check_binding((idx_len * 4) as u64, "CSR indices")?;
        ctx.check_binding((nnz * 4) as u64, "CSR values")?;
        ctx.check_binding((5 * n * 4) as u64, "PCG vectors")?;

        let mut idx: Vec<u32> = Vec::with_capacity(idx_len);
        idx.extend(a.row_ptr.iter().map(|&p| p as u32));
        idx.extend_from_slice(&a.cols);
        let mut vals: Vec<f32> = Vec::with_capacity(nnz);
        for i in 0..n {
            for k in a.row_ptr[i]..a.row_ptr[i + 1] {
                vals.push((a.vals[k] * dinv_sqrt[i] * dinv_sqrt[a.cols[k] as usize]) as f32);
            }
        }
        // M⁻¹ of the scaled matrix: its diagonal is one, so the kernel's Jacobi step is exact.
        let mut init = vec![0.0f32; 5 * n];
        for (i, v) in init[..n].iter_mut().enumerate() {
            *v = (1.0 / (diag[i] * dinv_sqrt[i] * dinv_sqrt[i])) as f32;
        }
        let params: [u32; 4] = [n as u32, nwg, (n + 1) as u32, 0];

        let _guard = ctx.lock.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
        let pl = pipelines(ctx);
        let idx_buf = ctx.storage_buffer("pcg idx", (idx.len() * 4) as u64, false);
        let val_buf = ctx.storage_buffer("pcg vals", (vals.len() * 4) as u64, false);
        let vecs = ctx.storage_buffer("pcg vecs", (init.len() * 4) as u64, true);
        let partials = ctx.storage_buffer("pcg partials", (2 * nwg as u64) * 4, false);
        let scalars = ctx.storage_buffer("pcg scalars", 16 * 4, true);
        let uniform = ctx.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("pcg params"),
            size: 16,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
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
        ctx.wait().map_err(GpuError::Device)?;
        Ok(SpdGpuSolver {
            ctx,
            a,
            dinv_sqrt,
            nwg,
            state: Mutex::new(GpuState { vecs, scalars, readback_s, readback_x, bind_group }),
            max_inner_per_outer: 20_000,
            inner_tolerance: 1e-5,
        })
    }

    pub fn n(&self) -> usize {
        self.a.n
    }

    /// Solves `nrhs` column-major right-hand sides to `‖b − A·x‖₂ ≤ tol·‖b‖₂` (f64 residual).
    /// On `NotConverged`, `x` still holds the best iterate found.
    pub fn solve(&self, b: &[f64], x: &mut [f64], nrhs: usize, tol: f64, max_outer: usize) -> Result<SolveStats, GpuError> {
        let n = self.a.n;
        let mut total = SolveStats::default();
        let mut failed = false;
        for c in 0..nrhs {
            let s = self.solve_one(&b[c * n..(c + 1) * n], &mut x[c * n..(c + 1) * n], tol, max_outer)?;
            total.outer_iterations += s.outer_iterations;
            total.inner_iterations += s.inner_iterations;
            total.relative_residual = total.relative_residual.max(s.relative_residual);
            if !(s.relative_residual <= tol) {
                failed = true;
            }
        }
        if failed {
            Err(GpuError::NotConverged(total))
        } else {
            Ok(total)
        }
    }

    fn solve_one(&self, b: &[f64], x: &mut [f64], tol: f64, max_outer: usize) -> Result<SolveStats, GpuError> {
        let n = self.a.n;
        let mut stats = SolveStats::default();
        x.iter_mut().for_each(|v| *v = 0.0);
        let bnorm = norm2(b);
        if !bnorm.is_finite() {
            return Err(GpuError::Invalid("right-hand side is not finite".into()));
        }
        if bnorm == 0.0 {
            return Ok(stats);
        }
        let mut r = b.to_vec();
        let mut rnorm = bnorm;
        let mut d = vec![0.0f64; n];
        let mut r_new = vec![0.0f64; n];
        for _ in 0..max_outer.max(1) {
            if rnorm <= tol * bnorm {
                break;
            }
            // Â·(D^½ d) = D^-½ r, normalised.
            let mut sr: Vec<f64> = r.iter().zip(&self.dinv_sqrt).map(|(&v, &s)| v * s).collect();
            let snorm = norm2(&sr);
            if !(snorm > 0.0) || !snorm.is_finite() {
                break;
            }
            sr.iter_mut().for_each(|v| *v /= snorm);
            let rhat: Vec<f32> = sr.iter().map(|&v| v as f32).collect();
            let (y, inner) = self.inner_solve(&rhat)?;
            stats.outer_iterations += 1;
            stats.inner_iterations += inner as i32;
            for i in 0..n {
                d[i] = snorm * self.dinv_sqrt[i] * y[i] as f64;
                x[i] += d[i];
            }
            self.a.residual(b, x, &mut r_new);
            let new_norm = norm2(&r_new);
            if !(new_norm < rnorm) {
                // No progress: undo the correction and stop.
                for i in 0..n {
                    x[i] -= d[i];
                }
                break;
            }
            std::mem::swap(&mut r, &mut r_new);
            rnorm = new_norm;
        }
        stats.relative_residual = rnorm / bnorm;
        Ok(stats)
    }

    /// Runs PCG on the GPU for A·y = rhat (‖rhat‖ = 1) and returns y with the iteration count.
    fn inner_solve(&self, rhat: &[f32]) -> Result<(Vec<f32>, usize), GpuError> {
        let n = self.a.n;
        let ctx = self.ctx;
        let st = self.state.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
        let _guard = ctx.lock.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
        let pl = pipelines(ctx);
        let nb = (n * 4) as u64;
        // x = 0, r = rhat
        ctx.queue.write_buffer(&st.vecs, nb, bytemuck::cast_slice(&vec![0.0f32; n]));
        ctx.queue.write_buffer(&st.vecs, 2 * nb, bytemuck::cast_slice(rhat));
        {
            let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("pcg init") });
            {
                let mut pass = enc.begin_compute_pass(&wgpu::ComputePassDescriptor { label: None, timestamp_writes: None });
                pass.set_bind_group(0, &st.bind_group, &[]);
                pass.set_pipeline(&pl.init);
                pass.dispatch_workgroups(self.nwg, 1, 1);
                pass.set_pipeline(&pl.finalize_init);
                pass.dispatch_workgroups(1, 1, 1);
            }
            ctx.queue.submit([enc.finish()]);
        }
        let tol2 = (self.inner_tolerance as f64).powi(2);
        let mut iterations = 0usize;
        let mut batch = 16usize;
        let mut best = f64::INFINITY;
        let mut since_best = 0usize;
        while iterations < self.max_inner_per_outer {
            let k = batch.min(self.max_inner_per_outer - iterations);
            let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("pcg iterations") });
            {
                let mut pass = enc.begin_compute_pass(&wgpu::ComputePassDescriptor { label: None, timestamp_writes: None });
                pass.set_bind_group(0, &st.bind_group, &[]);
                for _ in 0..k {
                    pass.set_pipeline(&pl.spmv);
                    pass.dispatch_workgroups(self.nwg, 1, 1);
                    pass.set_pipeline(&pl.finalize_alpha);
                    pass.dispatch_workgroups(1, 1, 1);
                    pass.set_pipeline(&pl.update_xr);
                    pass.dispatch_workgroups(self.nwg, 1, 1);
                    pass.set_pipeline(&pl.finalize_beta);
                    pass.dispatch_workgroups(1, 1, 1);
                    pass.set_pipeline(&pl.update_p);
                    pass.dispatch_workgroups(self.nwg, 1, 1);
                }
            }
            enc.copy_buffer_to_buffer(&st.scalars, 0, &st.readback_s, 0, 64);
            ctx.queue.submit([enc.finish()]);
            iterations += k;
            let s = ctx.read_f32(&st.readback_s, 16).map_err(GpuError::Device)?;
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
            batch = (batch * 2).min(128);
        }
        let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("pcg read x") });
        enc.copy_buffer_to_buffer(&st.vecs, nb, &st.readback_x, 0, nb);
        ctx.queue.submit([enc.finish()]);
        let y = ctx.read_f32(&st.readback_x, n).map_err(GpuError::Device)?;
        Ok((y, iterations))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn laplacian_2d(m: usize) -> (usize, Vec<i32>, Vec<i32>, Vec<f64>) {
        let n = m * m;
        let mut rp = vec![0i32];
        let mut ci = Vec::new();
        let mut v = Vec::new();
        for j in 0..m {
            for i in 0..m {
                let k = j * m + i;
                if j > 0 {
                    ci.push((k - m) as i32);
                    v.push(-1.0);
                }
                if i > 0 {
                    ci.push((k - 1) as i32);
                    v.push(-1.0);
                }
                ci.push(k as i32);
                v.push(4.0 + 1e-3);
                rp.push(ci.len() as i32);
            }
        }
        (n, rp, ci, v)
    }

    #[test]
    fn gpu_pcg_matches_direct_solver() {
        if let Err(e) = super::super::probe() {
            eprintln!("skipping GPU test: {e}");
            return;
        }
        let (n, rp, ci, v) = laplacian_2d(40);
        let b: Vec<f64> = (0..n).map(|i| ((i * 7) % 13) as f64 - 6.0).collect();
        let direct = crate::sparse::SkylineFactor::factor(n, &rp, &ci, &v, true).unwrap();
        let mut x_ref = vec![0.0; n];
        direct.solve(&b, &mut x_ref);
        let gpu = SpdGpuSolver::new(n, &rp, &ci, &v).unwrap();
        let mut x = vec![0.0; n];
        let stats = gpu.solve(&b, &mut x, 1, 1e-10, 30).unwrap();
        assert!(stats.relative_residual <= 1e-10, "{stats:?}");
        let err = x.iter().zip(&x_ref).map(|(a, b)| (a - b).abs()).fold(0.0, f64::max);
        let scale = x_ref.iter().map(|a| a.abs()).fold(0.0, f64::max);
        assert!(err <= 1e-8 * scale, "max error {err} vs scale {scale}");
    }
}
