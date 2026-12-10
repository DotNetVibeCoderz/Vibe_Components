//! Optional GPU compute kernels (wgpu / WGSL), enabled with the `gpu` cargo feature.
//!
//! * [`csr_pcg`]: sparse SPD solve with single-precision Jacobi-preconditioned CG on the GPU
//!   inside a double-precision iterative-refinement loop on the CPU, so the reported residual is
//!   `‖b − A·x‖₂ / ‖b‖₂` computed in f64 and can reach f64-level tolerances.
//! * [`kirchhoff2d`]: post-stack 2D Kirchhoff time migration, one invocation per output sample
//!   (f32 arithmetic, same formula as [`crate::kirchhoff`]).
//!
//! The device is created once per process and shared. No adapter, a software (CPU) adapter
//! (unless `OILGAS_GPU_ALLOW_SOFTWARE=1`), a build without the feature, or `OILGAS_DISABLE_GPU=1`
//! all make [`probe`] fail with a reason, and callers fall back to their CPU paths.
//! `OILGAS_GPU_BACKEND=vulkan|dx12|metal` and `OILGAS_GPU_ADAPTER=<name substring>` select the adapter.

#[cfg(feature = "gpu")]
mod context;
#[cfg(feature = "gpu")]
mod kirchhoff;
#[cfg(feature = "gpu")]
mod pcg;

#[cfg(feature = "gpu")]
pub use kirchhoff::kirchhoff2d;
#[cfg(feature = "gpu")]
pub use pcg::csr_pcg;

/// GPU failure.
#[derive(Debug, Clone)]
pub enum GpuError {
    /// No usable adapter, disabled, or built without the feature.
    Unavailable(String),
    /// Input not acceptable (size limits, non-positive diagonal, ...).
    Invalid(String),
    /// Device or validation error while running.
    Device(String),
}

impl std::fmt::Display for GpuError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            GpuError::Unavailable(m) => write!(f, "GPU unavailable: {m}"),
            GpuError::Invalid(m) => write!(f, "invalid input: {m}"),
            GpuError::Device(m) => write!(f, "GPU error: {m}"),
        }
    }
}

#[allow(dead_code)]
pub(crate) fn env_flag(name: &str) -> bool {
    matches!(std::env::var(name).as_deref(), Ok("1") | Ok("true") | Ok("TRUE") | Ok("True") | Ok("yes"))
}

/// Initialises the shared device on first use. `Ok` means the GPU kernels can run.
pub fn probe() -> Result<(), String> {
    if env_flag("OILGAS_DISABLE_GPU") {
        return Err("disabled by OILGAS_DISABLE_GPU".into());
    }
    #[cfg(feature = "gpu")]
    {
        context::get().map(|_| ())
    }
    #[cfg(not(feature = "gpu"))]
    {
        Err("oilgas-native was built without the 'gpu' cargo feature".into())
    }
}

/// Name of the adapter the kernels use (for example "NVIDIA GeForce RTX 4070 (Dx12)").
pub fn adapter_name() -> Result<String, String> {
    probe()?;
    #[cfg(feature = "gpu")]
    {
        let c = context::get()?;
        Ok(c.name.clone())
    }
    #[cfg(not(feature = "gpu"))]
    {
        unreachable!()
    }
}
