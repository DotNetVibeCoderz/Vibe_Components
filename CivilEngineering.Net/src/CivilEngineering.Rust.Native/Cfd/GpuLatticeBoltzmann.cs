using CivilEngineering.Rust.Native.Interop;

namespace CivilEngineering.Rust.Native.Cfd;

/// <summary>
/// Two-dimensional D2Q9 lattice-Boltzmann lattice on the GPU, single precision. It implements the
/// scheme of <c>CivilEngineering.Environment.Wind.LatticeBoltzmann2D</c> exactly (BGK collision,
/// Smagorinsky sub-grid viscosity, equilibrium velocity inlet at x = 0, zero-gradient outlet,
/// free-slip side walls, half-way bounce-back at solids, cells indexed <c>y · width + x</c>), so the
/// two agree to single-precision round-off. Environment's urban-wind solver uses it through
/// its backend option; call it directly only for custom lattices.
/// </summary>
public sealed class GpuLatticeBoltzmann : IDisposable
{
    private nint _handle;

    private GpuLatticeBoltzmann(int width, int height, nint handle)
    {
        Width = width;
        Height = height;
        _handle = handle;
    }

    /// <summary>Lattice width (cells along the flow, x).</summary>
    public int Width { get; }

    /// <summary>Lattice height (cells across the flow, y).</summary>
    public int Height { get; }

    /// <summary>
    /// Creates a lattice at the inlet-velocity equilibrium. Throws <see cref="NativeKernelException"/>
    /// when no GPU is available or the lattice exceeds the adapter limits; check
    /// <see cref="GpuKernels.IsAvailable"/> first or use <see cref="TryCreate"/>.
    /// </summary>
    /// <param name="width">Cells along x (≥ 3).</param>
    /// <param name="height">Cells along y (≥ 3).</param>
    /// <param name="solid">Obstacle mask, length width × height (null = empty channel); edge cells are cleared.</param>
    /// <param name="inletVelocity">Inlet velocity in lattice units.</param>
    /// <param name="relaxationTime">BGK relaxation time τ (&gt; 0.5).</param>
    /// <param name="smagorinskyConstant">Smagorinsky constant C_s (0 = plain BGK).</param>
    public static unsafe GpuLatticeBoltzmann Create(int width, int height, ReadOnlySpan<bool> solid, double inletVelocity, double relaxationTime, double smagorinskyConstant)
    {
        if (width < 3 || height < 3) throw new ArgumentOutOfRangeException(nameof(width), "Lattice must be at least 3 × 3.");
        long n = (long)width * height;
        if (!solid.IsEmpty && solid.Length != n) throw new ArgumentException("Solid mask length must equal width × height.", nameof(solid));
        GpuKernels.EnsureAvailable();
        var mask = new byte[n];
        for (int i = 0; i < solid.Length; i++) mask[i] = solid[i] ? (byte)1 : (byte)0;
        nint handle = 0;
        int status;
        fixed (byte* m = mask)
            status = NativeMethods.GpuLbmCreate(width, height, m, inletVelocity, relaxationTime, smagorinskyConstant, &handle);
        if (status != NativeMethods.StatusOk) throw GpuKernels.Error(status, "Creating the lattice");
        return new GpuLatticeBoltzmann(width, height, handle);
    }

    /// <summary>Like <see cref="Create"/>, but returns null instead of throwing when the GPU cannot take the lattice.</summary>
    public static GpuLatticeBoltzmann? TryCreate(int width, int height, ReadOnlySpan<bool> solid, double inletVelocity, double relaxationTime, double smagorinskyConstant)
    {
        if (!GpuKernels.IsAvailable) return null;
        try { return Create(width, height, solid, inletVelocity, relaxationTime, smagorinskyConstant); }
        catch (NativeKernelException) { return null; }
    }

    /// <summary>Advances <paramref name="count"/> time steps.</summary>
    public void Step(int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        int status = NativeMethods.GpuLbmStep(_handle, count);
        if (status != NativeMethods.StatusOk) throw GpuKernels.Error(status, "Lattice-Boltzmann step");
    }

    /// <summary>Copies density and velocity (lattice units, zero in solids) of the current state; any span may be empty to skip it.</summary>
    public unsafe void ReadMacroscopic(Span<double> density, Span<double> velocityX, Span<double> velocityY)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        int n = Width * Height;
        if ((!density.IsEmpty && density.Length < n) || (!velocityX.IsEmpty && velocityX.Length < n) || (!velocityY.IsEmpty && velocityY.Length < n))
            throw new ArgumentException($"Outputs must hold {n} values.");
        int status;
        fixed (double* r = density)
        fixed (double* ux = velocityX)
        fixed (double* uy = velocityY)
            status = NativeMethods.GpuLbmMacroscopic(_handle, density.IsEmpty ? null : r, velocityX.IsEmpty ? null : ux, velocityY.IsEmpty ? null : uy);
        if (status != NativeMethods.StatusOk) throw GpuKernels.Error(status, "Reading the lattice");
    }

    /// <summary>Releases the GPU buffers.</summary>
    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _handle, 0);
        if (h != 0) NativeMethods.GpuLbmFree(h);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the GPU buffers if <see cref="Dispose"/> was not called.</summary>
    ~GpuLatticeBoltzmann()
    {
        var h = Interlocked.Exchange(ref _handle, 0);
        if (h != 0) NativeMethods.GpuLbmFree(h);
    }
}
