//! Process-wide wgpu device: adapter discovery, selection and error capture.

use std::sync::{Arc, Mutex, OnceLock};

use super::{env_flag, GpuError};

pub(crate) struct GpuContext {
    pub device: wgpu::Device,
    pub queue: wgpu::Queue,
    pub limits: wgpu::Limits,
    /// "<adapter name> (<backend>)".
    pub name: String,
    /// Last uncaptured device error (validation, out of memory, device lost).
    pub error: Arc<Mutex<Option<String>>>,
    /// Serialises submissions from different callers (keeps error attribution simple).
    pub lock: Mutex<()>,
}

static CONTEXT: OnceLock<Result<GpuContext, String>> = OnceLock::new();

pub(crate) fn get() -> Result<&'static GpuContext, String> {
    match CONTEXT.get_or_init(create) {
        Ok(c) => Ok(c),
        Err(e) => Err(e.clone()),
    }
}

fn requested_backend() -> Option<wgpu::Backend> {
    match std::env::var("OILGAS_GPU_BACKEND").ok().map(|s| s.to_lowercase()).as_deref() {
        Some("vulkan") => Some(wgpu::Backend::Vulkan),
        Some("metal") => Some(wgpu::Backend::Metal),
        Some("dx12") | Some("d3d12") => Some(wgpu::Backend::Dx12),
        _ => None,
    }
}

/// The platform's native compute API only: DX12 on Windows, Metal on Apple, Vulkan elsewhere.
/// Vulkan on Windows is opt-in (`OILGAS_GPU_BACKEND=vulkan`) because some Windows Vulkan drivers
/// crash inside device creation, which no error handling can catch.
fn backends() -> wgpu::Backends {
    match requested_backend() {
        Some(wgpu::Backend::Vulkan) => wgpu::Backends::VULKAN,
        Some(wgpu::Backend::Metal) => wgpu::Backends::METAL,
        Some(wgpu::Backend::Dx12) => wgpu::Backends::DX12,
        _ if cfg!(windows) => wgpu::Backends::DX12,
        _ if cfg!(target_vendor = "apple") => wgpu::Backends::METAL,
        _ => wgpu::Backends::VULKAN,
    }
}

/// Ranking: discrete before integrated before virtual/other; software adapters are skipped.
fn score(t: wgpu::DeviceType) -> i32 {
    match t {
        wgpu::DeviceType::DiscreteGpu => 400,
        wgpu::DeviceType::IntegratedGpu => 300,
        wgpu::DeviceType::VirtualGpu => 200,
        wgpu::DeviceType::Cpu => 0,
        _ => 100,
    }
}

fn create() -> Result<GpuContext, String> {
    let inst = wgpu::Instance::new(wgpu::InstanceDescriptor { backends: backends(), ..wgpu::InstanceDescriptor::new_without_display_handle() });
    let adapters = pollster::block_on(inst.enumerate_adapters(backends()));
    if adapters.is_empty() {
        return Err(format!("no {:?} adapter found", backends()));
    }
    let allow_software = env_flag("OILGAS_GPU_ALLOW_SOFTWARE");
    let wanted_name = std::env::var("OILGAS_GPU_ADAPTER").ok().map(|s| s.to_lowercase()).filter(|s| !s.is_empty());
    let mut best: Option<(i32, wgpu::Adapter)> = None;
    for a in adapters {
        let info = a.get_info();
        if info.device_type == wgpu::DeviceType::Cpu && !allow_software {
            continue;
        }
        if let Some(n) = &wanted_name {
            if !info.name.to_lowercase().contains(n.as_str()) {
                continue;
            }
        }
        let s = score(info.device_type);
        if best.as_ref().map_or(true, |(bs, _)| s > *bs) {
            best = Some((s, a));
        }
    }
    let Some((_, adapter)) = best else {
        return Err("no hardware GPU adapter matched (software adapters need OILGAS_GPU_ALLOW_SOFTWARE=1)".into());
    };
    let info = adapter.get_info();
    let name = format!("{} ({:?})", info.name, info.backend);
    // Ask only for what the kernels need beyond the defaults; requesting every adapter limit
    // trips some drivers.
    let supported = adapter.limits();
    let limits = wgpu::Limits {
        max_storage_buffer_binding_size: supported.max_storage_buffer_binding_size,
        max_buffer_size: supported.max_buffer_size,
        max_compute_workgroups_per_dimension: supported.max_compute_workgroups_per_dimension,
        ..wgpu::Limits::default()
    };
    let (device, queue) = pollster::block_on(adapter.request_device(&wgpu::DeviceDescriptor {
        label: Some("oilgas_native"),
        required_features: wgpu::Features::empty(),
        required_limits: limits.clone(),
        ..Default::default()
    }))
    .map_err(|e| format!("request_device failed on '{name}': {e}"))?;
    let error = Arc::new(Mutex::new(None::<String>));
    let sink = error.clone();
    device.on_uncaptured_error(Arc::new(move |e: wgpu::Error| {
        if let Ok(mut g) = sink.lock() {
            *g = Some(e.to_string());
        }
    }));
    Ok(GpuContext { device, queue, limits, name, error, lock: Mutex::new(()) })
}

impl GpuContext {
    /// Blocks until submitted work completes and reports any captured device error.
    pub fn wait(&self) -> Result<(), String> {
        self.device.poll(wgpu::PollType::wait_indefinitely()).map_err(|e| format!("device poll failed: {e}"))?;
        self.take_error()
    }

    pub fn take_error(&self) -> Result<(), String> {
        match self.error.lock() {
            Ok(mut g) => match g.take() {
                Some(e) => Err(e),
                None => Ok(()),
            },
            Err(_) => Err("error state poisoned".into()),
        }
    }

    pub fn storage_buffer(&self, label: &str, size: u64, copy_src: bool) -> wgpu::Buffer {
        let mut usage = wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST;
        if copy_src {
            usage |= wgpu::BufferUsages::COPY_SRC;
        }
        self.device.create_buffer(&wgpu::BufferDescriptor { label: Some(label), size: size.max(4), usage, mapped_at_creation: false })
    }

    pub fn uniform_buffer(&self, label: &str, size: u64) -> wgpu::Buffer {
        self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some(label),
            size,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        })
    }

    pub fn readback_buffer(&self, label: &str, size: u64) -> wgpu::Buffer {
        self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some(label),
            size: size.max(4),
            usage: wgpu::BufferUsages::MAP_READ | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        })
    }

    /// Maps a MAP_READ buffer, copies its first `out.len()` f32 values into `out` and unmaps it.
    pub fn read_f32_into(&self, buffer: &wgpu::Buffer, out: &mut [f32]) -> Result<(), String> {
        let bytes = (out.len() * 4) as u64;
        let slice = buffer.slice(0..bytes.max(4));
        let (tx, rx) = std::sync::mpsc::channel();
        slice.map_async(wgpu::MapMode::Read, move |r| {
            let _ = tx.send(r);
        });
        self.device.poll(wgpu::PollType::wait_indefinitely()).map_err(|e| format!("device poll failed: {e}"))?;
        match rx.recv() {
            Ok(Ok(())) => {}
            Ok(Err(e)) => return Err(format!("buffer map failed: {e}")),
            Err(_) => return Err("buffer map callback dropped".into()),
        }
        let res = match slice.get_mapped_range() {
            Ok(view) => {
                let data: &[f32] = bytemuck::cast_slice(&view[..]);
                out.copy_from_slice(&data[..out.len()]);
                Ok(())
            }
            Err(e) => Err(format!("buffer view failed: {e}")),
        };
        buffer.unmap();
        self.take_error()?;
        res
    }

    /// Maps a MAP_READ buffer and returns its first `len` f32 values.
    pub fn read_f32(&self, buffer: &wgpu::Buffer, len: usize) -> Result<Vec<f32>, String> {
        let mut v = vec![0.0f32; len];
        self.read_f32_into(buffer, &mut v)?;
        Ok(v)
    }

    pub fn check_binding(&self, bytes: u64, what: &str) -> Result<(), GpuError> {
        if bytes > self.limits.max_storage_buffer_binding_size as u64 || bytes > self.limits.max_buffer_size {
            return Err(GpuError::Invalid(format!(
                "{what} needs {bytes} bytes, more than the adapter's storage binding limit ({} bytes)",
                self.limits.max_storage_buffer_binding_size
            )));
        }
        Ok(())
    }
}

pub(crate) fn storage_entry(binding: u32, read_only: bool) -> wgpu::BindGroupLayoutEntry {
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
        // Every kernel writes its workgroup memory before reading it, so the automatic zero-fill (a loop
        // plus barriers injected into each entry point) is unnecessary; on DX12 it costs seconds of
        // shader compilation per pipeline.
        compilation_options: wgpu::PipelineCompilationOptions { zero_initialize_workgroup_memory: false, ..Default::default() },
        cache: None,
    })
}
