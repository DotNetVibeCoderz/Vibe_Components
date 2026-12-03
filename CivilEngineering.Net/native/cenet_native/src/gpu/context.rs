//! Process-wide wgpu device: adapter discovery, selection and error capture.

use std::sync::{Arc, Mutex, OnceLock};

use super::{env_flag, AdapterDescription};

pub(crate) struct GpuContext {
    pub device: wgpu::Device,
    pub queue: wgpu::Queue,
    pub limits: wgpu::Limits,
    pub description: AdapterDescription,
    /// Last uncaptured device error (validation, out of memory, device lost).
    pub error: Arc<Mutex<Option<String>>>,
    /// Serialises submissions from different solver handles (keeps error attribution simple).
    pub lock: Mutex<()>,
}

static CONTEXT: OnceLock<Result<GpuContext, String>> = OnceLock::new();

pub(crate) fn get() -> Result<&'static GpuContext, String> {
    match CONTEXT.get_or_init(create) {
        Ok(c) => Ok(c),
        Err(e) => Err(e.clone()),
    }
}

fn backend_code(b: wgpu::Backend) -> i32 {
    match b {
        wgpu::Backend::Vulkan => 1,
        wgpu::Backend::Metal => 2,
        wgpu::Backend::Dx12 => 3,
        wgpu::Backend::Gl => 4,
        wgpu::Backend::BrowserWebGpu => 5,
        _ => 0,
    }
}

fn device_type_code(t: wgpu::DeviceType) -> i32 {
    match t {
        wgpu::DeviceType::IntegratedGpu => 1,
        wgpu::DeviceType::DiscreteGpu => 2,
        wgpu::DeviceType::VirtualGpu => 3,
        wgpu::DeviceType::Cpu => 4,
        _ => 0,
    }
}

fn describe(a: &wgpu::Adapter) -> AdapterDescription {
    let info = a.get_info();
    let limits = a.limits();
    AdapterDescription {
        name: info.name.clone(),
        backend: backend_code(info.backend),
        device_type: device_type_code(info.device_type),
        vendor: info.vendor,
        device: info.device,
        max_buffer_size: limits.max_buffer_size,
        max_storage_binding: limits.max_storage_buffer_binding_size as u64,
        selected: false,
    }
}

fn requested_backend() -> Option<i32> {
    match std::env::var("CENET_GPU_BACKEND").ok().map(|s| s.to_lowercase()).as_deref() {
        Some("vulkan") => Some(1),
        Some("metal") => Some(2),
        Some("dx12") | Some("d3d12") => Some(3),
        _ => None,
    }
}

/// The platform's native compute API only: DX12 on Windows, Metal on Apple, Vulkan elsewhere.
/// Vulkan on Windows is opt-in (`CENET_GPU_BACKEND=vulkan`) because some Windows Vulkan drivers
/// crash inside device creation, which no error handling can catch.
fn backends() -> wgpu::Backends {
    match requested_backend() {
        Some(1) => wgpu::Backends::VULKAN,
        Some(2) => wgpu::Backends::METAL,
        Some(3) => wgpu::Backends::DX12,
        _ if cfg!(windows) => wgpu::Backends::DX12,
        _ if cfg!(target_vendor = "apple") => wgpu::Backends::METAL,
        _ => wgpu::Backends::VULKAN,
    }
}

fn instance() -> wgpu::Instance {
    wgpu::Instance::new(wgpu::InstanceDescriptor { backends: backends(), ..wgpu::InstanceDescriptor::new_without_display_handle() })
}

pub(crate) fn enumerate() -> Vec<AdapterDescription> {
    let inst = instance();
    let adapters = pollster::block_on(inst.enumerate_adapters(wgpu::Backends::all()));
    let selected = get().ok().map(|c| (c.description.name.clone(), c.description.backend));
    adapters
        .iter()
        .map(|a| {
            let mut d = describe(a);
            d.selected = selected.as_ref().is_some_and(|(n, b)| *n == d.name && *b == d.backend);
            d
        })
        .collect()
}

/// Ranking: hardware before software, discrete before integrated, then the platform's native API.
fn score(d: &AdapterDescription) -> i32 {
    let ty = match d.device_type {
        2 => 400,
        1 => 300,
        3 => 200,
        0 => 100,
        _ => 0,
    };
    let preferred_backend = if cfg!(target_os = "macos") {
        2
    } else if cfg!(windows) {
        3
    } else {
        1
    };
    let backend = if d.backend == preferred_backend { 10 } else { 0 };
    ty + backend
}

fn create() -> Result<GpuContext, String> {
    let inst = instance();
    let adapters = pollster::block_on(inst.enumerate_adapters(wgpu::Backends::all()));
    if adapters.is_empty() {
        return Err(format!("no {:?} adapter found", backends()));
    }
    let allow_software = env_flag("CENET_GPU_ALLOW_SOFTWARE");
    let wanted_name = std::env::var("CENET_GPU_ADAPTER").ok().map(|s| s.to_lowercase()).filter(|s| !s.is_empty());
    let wanted_backend = requested_backend();
    let mut best: Option<(i32, wgpu::Adapter, AdapterDescription)> = None;
    for a in adapters {
        let d = describe(&a);
        if d.device_type == 4 && !allow_software {
            continue;
        }
        if let Some(n) = &wanted_name {
            if !d.name.to_lowercase().contains(n.as_str()) {
                continue;
            }
        }
        if let Some(b) = wanted_backend {
            if d.backend != b {
                continue;
            }
        }
        let s = score(&d);
        if best.as_ref().map_or(true, |(bs, _, _)| s > *bs) {
            best = Some((s, a, d));
        }
    }
    let Some((_, adapter, mut description)) = best else {
        return Err("no hardware GPU adapter matched (software adapters need CENET_GPU_ALLOW_SOFTWARE=1)".into());
    };
    description.selected = true;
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
        label: Some("cenet_native"),
        required_features: wgpu::Features::empty(),
        required_limits: limits.clone(),
        ..Default::default()
    }))
    .map_err(|e| format!("request_device failed on '{}': {e}", description.name))?;
    let error = Arc::new(Mutex::new(None::<String>));
    let sink = error.clone();
    device.on_uncaptured_error(Arc::new(move |e: wgpu::Error| {
        if let Ok(mut g) = sink.lock() {
            *g = Some(e.to_string());
        }
    }));
    Ok(GpuContext { device, queue, limits, description, error, lock: Mutex::new(()) })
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

    pub fn readback_buffer(&self, label: &str, size: u64) -> wgpu::Buffer {
        self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some(label),
            size: size.max(4),
            usage: wgpu::BufferUsages::MAP_READ | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        })
    }

    /// Maps a MAP_READ buffer, copies its first `len` f32 values out and unmaps it.
    pub fn read_f32(&self, buffer: &wgpu::Buffer, len: usize) -> Result<Vec<f32>, String> {
        let bytes = (len * 4) as u64;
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
        let out = match slice.get_mapped_range() {
            Ok(view) => {
                let data: &[f32] = bytemuck::cast_slice(&view[..]);
                Ok(data[..len].to_vec())
            }
            Err(e) => Err(format!("buffer view failed: {e}")),
        };
        buffer.unmap();
        self.take_error()?;
        out
    }

    pub fn check_binding(&self, bytes: u64, what: &str) -> Result<(), super::GpuError> {
        if bytes > self.limits.max_storage_buffer_binding_size as u64 || bytes > self.limits.max_buffer_size {
            return Err(super::GpuError::Invalid(format!(
                "{what} needs {bytes} bytes, more than the adapter's storage binding limit ({} bytes)",
                self.limits.max_storage_buffer_binding_size
            )));
        }
        Ok(())
    }
}
