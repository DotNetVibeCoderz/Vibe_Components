//! GPU post-stack 2D Kirchhoff time migration (one invocation per output sample, f32).

use std::sync::OnceLock;

use super::context::{self, pipeline, storage_entry, uniform_entry, GpuContext};
use super::GpuError;
use crate::kirchhoff::KirchhoffParams;

const WG: u64 = 64;
/// Interpolation-and-sum operations per submission; keeps each submission far below the
/// Windows GPU watchdog (TDR, 2 s) even on small integrated GPUs.
const OPS_PER_SUBMIT: u64 = 400_000_000;

struct Pipelines {
    layout: wgpu::BindGroupLayout,
    migrate: wgpu::ComputePipeline,
}

static PIPELINES: OnceLock<Pipelines> = OnceLock::new();

fn pipelines(ctx: &GpuContext) -> &'static Pipelines {
    PIPELINES.get_or_init(|| {
        let module = ctx.device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("kirchhoff.wgsl"),
            source: wgpu::ShaderSource::Wgsl(include_str!("kirchhoff.wgsl").into()),
        });
        let layout = ctx.device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("kirchhoff"),
            entries: &[storage_entry(0, true), storage_entry(1, true), storage_entry(2, false), uniform_entry(3)],
        });
        let pl = ctx.device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor { label: Some("kirchhoff"), bind_group_layouts: &[Some(&layout)], immediate_size: 0 });
        Pipelines { migrate: pipeline(ctx, &pl, &module, "migrate"), layout }
    })
}

/// Migrates a trace-major section on the GPU. `vel` holds one RMS velocity (m/s) per sample.
pub fn kirchhoff2d(section: &[f32], vel: &[f64], p: &KirchhoffParams, image: &mut [f32]) -> Result<(), GpuError> {
    super::probe().map_err(GpuError::Unavailable)?;
    let ctx = context::get().map_err(GpuError::Unavailable)?;
    let (nt, ns) = (p.ntraces, p.ns);
    let total = nt * ns;
    if total > u32::MAX as usize {
        return Err(GpuError::Invalid("section too large for 32-bit GPU indexing".into()));
    }
    let bytes = (total * 4) as u64;
    ctx.check_binding(bytes, "seismic section")?;
    let aperture = p.aperture.min(nt) as u64;
    let vel32: Vec<f32> = vel.iter().map(|&v| v as f32).collect();
    let maxd = ctx.limits.max_compute_workgroups_per_dimension as u64;
    let per_trace_ops = ns as u64 * (2 * aperture + 1);
    let traces_per_submit = (OPS_PER_SUBMIT / per_trace_ops.max(1)).clamp(1, nt as u64) as usize;

    let _guard = ctx.lock.lock().map_err(|_| GpuError::Device("lock poisoned".into()))?;
    let pl = pipelines(ctx);
    let sec_buf = ctx.storage_buffer("kirchhoff section", bytes, false);
    let vel_buf = ctx.storage_buffer("kirchhoff vrms", (ns * 4) as u64, false);
    let img_buf = ctx.storage_buffer("kirchhoff image", bytes, true);
    let uniform = ctx.uniform_buffer("kirchhoff params", 32);
    let readback = ctx.readback_buffer("kirchhoff readback", bytes);
    ctx.queue.write_buffer(&sec_buf, 0, bytemuck::cast_slice(section));
    ctx.queue.write_buffer(&vel_buf, 0, bytemuck::cast_slice(&vel32));
    let bind_group = ctx.device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("kirchhoff"),
        layout: &pl.layout,
        entries: &[
            wgpu::BindGroupEntry { binding: 0, resource: sec_buf.as_entire_binding() },
            wgpu::BindGroupEntry { binding: 1, resource: vel_buf.as_entire_binding() },
            wgpu::BindGroupEntry { binding: 2, resource: img_buf.as_entire_binding() },
            wgpu::BindGroupEntry { binding: 3, resource: uniform.as_entire_binding() },
        ],
    });

    let mut trace0 = 0usize;
    while trace0 < nt {
        let ntr = traces_per_submit.min(nt - trace0);
        let count = (ntr * ns) as u64;
        let nwg = count.div_ceil(WG);
        let gx = nwg.min(maxd);
        let gy = nwg.div_ceil(gx);
        if gy > maxd {
            return Err(GpuError::Invalid("too many output samples for one dispatch".into()));
        }
        let params: [u32; 8] = [
            nt as u32,
            ns as u32,
            aperture as u32,
            trace0 as u32,
            (p.dx as f32).to_bits(),
            (p.dt as f32).to_bits(),
            (gx * WG) as u32,
            count as u32,
        ];
        ctx.queue.write_buffer(&uniform, 0, bytemuck::cast_slice(&params));
        let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("kirchhoff") });
        {
            let mut pass = enc.begin_compute_pass(&wgpu::ComputePassDescriptor { label: None, timestamp_writes: None });
            pass.set_bind_group(0, &bind_group, &[]);
            pass.set_pipeline(&pl.migrate);
            pass.dispatch_workgroups(gx as u32, gy as u32, 1);
        }
        ctx.queue.submit([enc.finish()]);
        // Wait per submission so the uniform rewrite of the next chunk cannot race, and so long
        // migrations never queue more than one watchdog-sized chunk.
        ctx.wait().map_err(GpuError::Device)?;
        trace0 += ntr;
    }
    let mut enc = ctx.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some("kirchhoff read") });
    enc.copy_buffer_to_buffer(&img_buf, 0, &readback, 0, bytes);
    ctx.queue.submit([enc.finish()]);
    ctx.read_f32_into(&readback, image).map_err(GpuError::Device)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn gpu_kirchhoff_matches_cpu() {
        if let Err(e) = super::super::probe() {
            eprintln!("skipping GPU test: {e}");
            return;
        }
        let (nt, ns, dx, dt_ms, v) = (101usize, 300usize, 12.5, 4.0, 2400.0);
        let sec = crate::kirchhoff::point_diffractor(nt, ns, dx, dt_ms * 1e-3, v, 50, 0.5);
        let p = crate::kirchhoff::validate(nt, ns, dx, dt_ms, v, false, 40).unwrap();
        // Velocity increasing with time exercises the per-sample path.
        let vel: Vec<f64> = (0..ns).map(|i| v + 0.5 * i as f64).collect();
        let mut cpu = vec![0.0f32; nt * ns];
        crate::kirchhoff::migrate(&sec, &vel, &p, &mut cpu);
        let mut gpu = vec![0.0f32; nt * ns];
        kirchhoff2d(&sec, &vel, &p, &mut gpu).unwrap();
        let peak = cpu.iter().fold(0.0f32, |m, &x| m.max(x.abs()));
        let err = cpu.iter().zip(&gpu).fold(0.0f32, |m, (a, b)| m.max((a - b).abs()));
        assert!(err <= 2e-3 * peak, "max |cpu - gpu| = {err}, peak {peak}");
    }
}
