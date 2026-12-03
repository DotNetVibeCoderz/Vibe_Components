//! Optional GPU compute kernels (wgpu / WGSL), enabled with the `gpu` cargo feature.
//!
//! * [`SpdGpuSolver`]: sparse SPD solve with a single-precision Jacobi-preconditioned conjugate
//!   gradient on the GPU inside a double-precision iterative-refinement loop on the CPU, so the
//!   final residual is measured (and driven down) in f64.
//! * [`LbmGpu`]: one D2Q9 BGK + Smagorinsky lattice-Boltzmann step per dispatch pair, the same
//!   scheme as the managed solver in `CivilEngineering.Environment`.
//!
//! The device is created once per process and shared. No adapter, a software (CPU) adapter, a
//! build without the feature, or `CENET_DISABLE_GPU=1` all make [`probe`] fail with a reason, and
//! callers fall back to their CPU paths.

pub mod csr;

#[cfg(feature = "gpu")]
mod context;
#[cfg(feature = "gpu")]
mod lbm;
#[cfg(feature = "gpu")]
mod pcg;

#[cfg(feature = "gpu")]
pub use lbm::LbmGpu;
#[cfg(feature = "gpu")]
pub use pcg::SpdGpuSolver;

/// Description of a GPU adapter.
#[derive(Debug, Clone, Default)]
pub struct AdapterDescription {
    pub name: String,
    /// 0 none, 1 Vulkan, 2 Metal, 3 DX12, 4 OpenGL, 5 browser WebGPU.
    pub backend: i32,
    /// 0 other, 1 integrated, 2 discrete, 3 virtual, 4 CPU (software).
    pub device_type: i32,
    pub vendor: u32,
    pub device: u32,
    pub max_buffer_size: u64,
    pub max_storage_binding: u64,
    /// True for the adapter the kernels use.
    pub selected: bool,
}

/// Statistics of one GPU solve (summed over right-hand sides).
#[derive(Debug, Clone, Copy, Default)]
pub struct SolveStats {
    pub outer_iterations: i32,
    pub inner_iterations: i32,
    /// Largest final ||b - A x||₂ / ||b||₂ over the right-hand sides, computed in f64.
    pub relative_residual: f64,
}

/// GPU failure.
#[derive(Debug, Clone)]
pub enum GpuError {
    /// No usable adapter, disabled, or built without the feature.
    Unavailable(String),
    /// Input not acceptable (size limits, invalid CSR, ...).
    Invalid(String),
    /// Device or validation error while running.
    Device(String),
    /// Iterative refinement stalled before reaching the tolerance.
    NotConverged(SolveStats),
}

impl std::fmt::Display for GpuError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            GpuError::Unavailable(m) => write!(f, "GPU unavailable: {m}"),
            GpuError::Invalid(m) => write!(f, "invalid input: {m}"),
            GpuError::Device(m) => write!(f, "GPU error: {m}"),
            GpuError::NotConverged(s) => write!(f, "not converged (relative residual {:.3e})", s.relative_residual),
        }
    }
}

pub(crate) fn env_flag(name: &str) -> bool {
    matches!(std::env::var(name).as_deref(), Ok("1") | Ok("true") | Ok("TRUE") | Ok("True") | Ok("yes"))
}

/// Initialises the shared device on first use. `Ok` means the GPU kernels can run.
pub fn probe() -> Result<(), String> {
    if env_flag("CENET_DISABLE_GPU") {
        return Err("disabled by CENET_DISABLE_GPU".into());
    }
    #[cfg(feature = "gpu")]
    {
        context::get().map(|_| ())
    }
    #[cfg(not(feature = "gpu"))]
    {
        Err("cenet_native was built without the 'gpu' cargo feature".into())
    }
}

/// Adapter used by the kernels.
pub fn selected_adapter() -> Result<AdapterDescription, String> {
    probe()?;
    #[cfg(feature = "gpu")]
    {
        Ok(context::get()?.description.clone())
    }
    #[cfg(not(feature = "gpu"))]
    {
        unreachable!()
    }
}

/// Every adapter the instance can see (including software adapters), without creating a device.
/// Works even when `CENET_DISABLE_GPU` is set, so tools can still list hardware.
pub fn enumerate_adapters() -> Vec<AdapterDescription> {
    #[cfg(feature = "gpu")]
    {
        context::enumerate()
    }
    #[cfg(not(feature = "gpu"))]
    {
        Vec::new()
    }
}
