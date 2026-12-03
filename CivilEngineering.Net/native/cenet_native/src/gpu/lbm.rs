//! D2Q9 lattice Boltzmann on the GPU (single precision). See `lbm.wgsl` for the scheme.

use std::sync::{Mutex, OnceLock};

use super::context::{self, GpuContext};
use super::pcg::{pipeline, uniform_entry};
use super::GpuError;

struct Pipelines {
    layout: wgpu::BindGroupLayout,
    collide_stream: wgpu::ComputePipeline,
    inlet_outlet: wgpu::ComputePipeline,
    macroscopic: wgpu::ComputePipeline,
}

static PIPELINES: OnceLock<Pipelines> = OnceLock::new();

fn storage(binding: u32, read_only: bool) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::COMPUTE,
        ty: wgpu::BindingType::Buffer { ty: wgpu::BufferBindingType::Storage { read_only }, has_dynamic_offset: false, min_binding_size: None },
        count: None,
    }
}

fn pipelines(ctx: &GpuContext) -> &'static Pipelines {
    PIPELINES.get_or_init(|| {
        let module = ctx.device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("lbm.wgsl"),
            source: wgpu::ShaderSource::Wgsl(include_str!("lbm.wgsl").into()),
        });
        let layout = ctx.device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("lbm"),
            entries: &[storage(0, true), storage(1, true), storage(2, false), storage(3, false), uniform_entry(4)],
        });
        let pl = ctx.device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("lbm"),
            bind_group_layouts: &[Some(&layout)],
            immediate_size: 0,
        });
        Pipelines {
            collide_stream: pipeline(ctx, &pl, &module, "collide_stream"),
            inlet_outlet: pipeline(ctx, &pl, &module, "inlet_outlet"),
            macroscopic: pipeline(ctx, &pl, &module, "macroscopic"),
            layout,
        }
    })
}

struct State {
    /// bind_groups[k]: reads buffer k, writes buffer 1 - k.
    bind_groups: [wgpu::BindGroup; 2],
    current: usize,
    macro_buf: wgpu::Buffer,
    readback: wgpu::Buffer,
}

/// A D2Q9 lattice living on the GPU.
pub struct LbmGpu {
    ctx: &'static GpuContext,
    nx: u32,
    ny: u32,
    state: Mutex<State>,
}

fn equilibrium(q: usize, rho: f64, ux: f64, uy: f64) -> f64 {
    const CX: [f64; 9] = [0.0, 1.0, 0.0, -1.0, 0.0, 1.0, -1.0, -1.0, 1.0];
    const CY: [f64; 9] = [0.0, 0.0, 1.0, 0.0, -1.0, 1.0, 1.0, -1.0, -1.0];
    const W: [f64; 9] = [4.0 / 9.0, 1.0 / 9.0, 1.0 / 9.0, 1.0 / 9.0, 1.0 / 9.0, 1.0 / 36.0, 1.0 / 36.0, 1.0 / 36.0, 1.0 / 36.0];
    let cu = 3.0 * (CX[q] * ux + CY[q] * uy);
    let usq = 1.5 * (ux * ux + uy * uy);
    W[q] * rho * (1.0 + cu + 0.5 * cu * cu - usq)
}

impl LbmGpu {
    /// Creates the lattice at rest-plus-inlet-velocity equilibrium (the managed solver's initial
    /// state). `solid` holds one flag per cell (`y * nx + x`); flags on the domain edges are
    /// cleared because the edges carry boundary conditions.
    pub fn new(nx: usize, ny: usize, solid: &[u8], u0: f64, tau0: f64, smagorinsky: f64) -> Result<LbmGpu, GpuError> {
        super::probe().map_err(GpuError::Unavailable)?;
        if nx < 3 || ny < 3 {
            return Err(GpuError::Invalid("lattice must be at least 3 x 3".into()));
        }
        if !(tau0 > 0.5) || !(u0 > 0.0) || !(smagorinsky >= 0.0) {
            return Err(GpuError::Invalid("invalid relaxation time, inlet velocity or Smagorinsky constant".into()));
        }
        let n = nx.checked_mul(ny).ok_or_else(|| GpuError::Invalid("lattice too large".into()))?;
        if solid.len() != n {
            return Err(GpuError::Invalid("solid mask length must be nx * ny".into()));
        }
        let ctx = context::get().map_err(GpuError::Unavailable)?;
        ctx.check_binding((9 * n * 4) as u64, "lattice distributions")?;
        let max_dim = ctx.limits.max_compute_workgroups_per_dimension as usize;
        if (nx + 15) / 16 > max_dim || (ny + 15) / 16 > max_dim || (ny + 63) / 64 > max_dim {
            return Err(GpuError::Invalid("lattice exceeds the dispatch limits".into()));
        }

        let mut mask: Vec<u32> = solid.iter().map(|&s| (s != 0) as u32).collect();
        for x in 0..nx {
            mask[x] = 0;
            mask[(ny - 1) * nx + x] = 0;
        }
        for y in 0..ny {
            mask[y * nx] = 0;
            mask[y * nx + nx - 1] = 0;
        }
        let mut f0 = vec![0.0f32; 9 * n];
        for i in 0..n {
            let ux = if mask[i] != 0 { 0.0 } else { u0 };
            for q in 0..9 {
                f0[q * n + i] = equilibrium(q, 1.0, ux, 0.0) as f32;
            }
        }
        let params: [u32; 8] = [
            nx as u32,
            ny as u32,
            n as u32,
            0,
            (tau0 as f32).to_bits(),
            ((smagorinsky * smagorinsky) as f32).to_bits(),
            (u0 as f32).to_bits(),
            0,
        ];

        let _guard = ctx.lock.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
        let pl = pipelines(ctx);
        let solid_buf = ctx.storage_buffer("lbm solid", (n * 4) as u64, false);
        let a = ctx.storage_buffer("lbm f0", (9 * n * 4) as u64, true);
        let b = ctx.storage_buffer("lbm f1", (9 * n * 4) as u64, true);
        let macro_buf = ctx.storage_buffer("lbm macro", (3 * n * 4) as u64, true);
        let uniform = ctx.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("lbm params"),
            size: 32,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        ctx.queue.write_buffer(&solid_buf, 0, bytemuck::cast_slice(&mask));
        ctx.queue.write_buffer(&a, 0, bytemuck::cast_slice(&f0));
        ctx.queue.write_buffer(&b, 0, bytemuck::cast_slice(&vec![0.0f32; 9 * n]));
        ctx.queue.write_buffer(&uniform, 0, bytemuck::cast_slice(&params));
        let make = |src: &wgpu::Buffer, dst: &wgpu::Buffer| {
            ctx.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("lbm"),
                layout: &pl.layout,
                entries: &[
                    wgpu::BindGroupEntry { binding: 0, resource: solid_buf.as_entire_binding() },
                    wgpu::BindGroupEntry { binding: 1, resource: src.as_entire_binding() },
                    wgpu::BindGroupEntry { binding: 2, resource: dst.as_entire_binding() },
                    wgpu::BindGroupEntry { binding: 3, resource: macro_buf.as_entire_binding() },
                    wgpu::BindGroupEntry { binding: 4, resource: uniform.as_entire_binding() },
                ],
            })
        };
        let bind_groups = [make(&a, &b), make(&b, &a)];
        let readback = ctx.readback_buffer("lbm readback", (3 * n * 4) as u64);
        ctx.wait().map_err(GpuError::Device)?;
        Ok(LbmGpu { ctx, nx: nx as u32, ny: ny as u32, state: Mutex::new(State { bind_groups, current: 0, macro_buf, readback }) })
    }

    /// Advances `steps` time steps.
    pub fn step(&self, steps: usize) -> Result<(), GpuError> {
        let ctx = self.ctx;
        let mut st = self.state.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
        let _guard = ctx.lock.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
        let pl = pipelines(ctx);
        let (gx, gy) = ((self.nx + 15) / 16, (self.ny + 15) / 16);
        let rows = (self.ny + 63) / 64;
        let mut done = 0usize;
        while done < steps {
            let k = (steps - done).min(256);
            let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("lbm steps") });
            {
                let mut pass = enc.begin_compute_pass(&wgpu::ComputePassDescriptor { label: None, timestamp_writes: None });
                for _ in 0..k {
                    pass.set_bind_group(0, &st.bind_groups[st.current], &[]);
                    pass.set_pipeline(&pl.collide_stream);
                    pass.dispatch_workgroups(gx, gy, 1);
                    pass.set_pipeline(&pl.inlet_outlet);
                    pass.dispatch_workgroups(rows, 1, 1);
                    st.current = 1 - st.current;
                }
            }
            ctx.queue.submit([enc.finish()]);
            ctx.wait().map_err(GpuError::Device)?;
            done += k;
        }
        Ok(())
    }

    /// Density and velocity (lattice units) of the current state, as f32 [rho | ux | uy].
    pub fn macroscopic(&self) -> Result<Vec<f32>, GpuError> {
        let ctx = self.ctx;
        let st = self.state.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
        let _guard = ctx.lock.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
        let pl = pipelines(ctx);
        let n = (self.nx * self.ny) as usize;
        let groups = ((n as u32) + 255) / 256;
        let max_dim = ctx.limits.max_compute_workgroups_per_dimension;
        let (wx, wy) = if groups <= max_dim { (groups, 1) } else { (max_dim, (groups + max_dim - 1) / max_dim) };
        let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("lbm macro") });
        {
            let mut pass = enc.begin_compute_pass(&wgpu::ComputePassDescriptor { label: None, timestamp_writes: None });
            pass.set_bind_group(0, &st.bind_groups[st.current], &[]);
            pass.set_pipeline(&pl.macroscopic);
            pass.dispatch_workgroups(wx, wy, 1);
        }
        enc.copy_buffer_to_buffer(&st.macro_buf, 0, &st.readback, 0, (3 * n * 4) as u64);
        ctx.queue.submit([enc.finish()]);
        ctx.read_f32(&st.readback, 3 * n).map_err(GpuError::Device)
    }

    pub fn size(&self) -> (usize, usize) {
        (self.nx as usize, self.ny as usize)
    }
}
