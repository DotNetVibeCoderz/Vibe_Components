using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment.Wind;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Rust.Native;

namespace CivilEngineering.Environment.Tests;

/// <summary>Skips a test when no GPU adapter is usable (CI runners, CENET_DISABLE_GPU=1).</summary>
public sealed class GpuFactAttribute : FactAttribute
{
    public GpuFactAttribute()
    {
        if (!GpuKernels.IsAvailable) Skip = $"No GPU: {GpuKernels.UnavailableReason}";
    }
}

public class LbmGpuTests
{
    private static bool[] Obstacles(int nx, int ny)
    {
        var solid = new bool[nx * ny];
        for (int y = 0; y < ny; y++)
            for (int x = 0; x < nx; x++)
            {
                double dx = x - nx * 0.25, dy = y - ny * 0.5;
                bool cylinder = dx * dx + dy * dy < 36;
                bool block = x >= nx / 2 && x < nx / 2 + 8 && y >= ny / 4 && y < ny / 4 + 10;
                solid[y * nx + x] = cylinder || block;
            }
        return solid;
    }

    [Fact]
    public void GpuBackendFallsBackOrMatchesWithoutFailing()
    {
        var settings = new LbmSettings(InletVelocity: 0.05) { Backend = LbmBackend.Gpu };
        using var lbm = new LatticeBoltzmann2D(40, 20, Obstacles(40, 20), settings);
        Assert.Equal(GpuKernels.IsAvailable, lbm.UsesGpu);
        lbm.Step(20);
        Assert.Equal(20, lbm.StepsTaken);
        Assert.All(lbm.Density(), d => Assert.True(double.IsFinite(d)));
    }

    [Fact]
    public void CpuIsTheDefaultBackend()
    {
        using var lbm = new LatticeBoltzmann2D(10, 10);
        Assert.False(lbm.UsesGpu);
        Assert.Equal(LbmBackend.Cpu, new LbmSettings().Backend);
    }

    [GpuFact]
    public void GpuLatticeMatchesCpuLatticeWithinSinglePrecision()
    {
        const int nx = 160, ny = 64;
        var solid = Obstacles(nx, ny);
        var cpuSettings = new LbmSettings(InletVelocity: 0.06, RelaxationTime: 0.56, SmagorinskyConstant: 0.1);
        using var cpu = new LatticeBoltzmann2D(nx, ny, solid, cpuSettings);
        using var gpu = new LatticeBoltzmann2D(nx, ny, solid, cpuSettings with { Backend = LbmBackend.Gpu });
        Assert.True(gpu.UsesGpu);
        cpu.Step(400);
        gpu.Step(400);
        var (cux, cuy) = cpu.Velocity();
        var (gux, guy) = gpu.Velocity();
        var crho = cpu.Density();
        var grho = gpu.Density();
        double maxDu = 0, maxDrho = 0;
        for (int i = 0; i < nx * ny; i++)
        {
            maxDu = Math.Max(maxDu, Math.Max(Math.Abs(cux[i] - gux[i]), Math.Abs(cuy[i] - guy[i])));
            maxDrho = Math.Max(maxDrho, Math.Abs(crho[i] - grho[i]));
        }
        // Stated tolerance: velocity within 1e-3 of the inlet velocity, density within 1e-4.
        Assert.True(maxDu <= 1e-3 * 0.06, $"max velocity difference {maxDu:E2}");
        Assert.True(maxDrho <= 1e-4, $"max density difference {maxDrho:E2}");
    }

    [GpuFact]
    public void UrbanWindGpuBackendMatchesCpu()
    {
        Polygon2[] buildings = [Polygon2.Rectangle(20, 30, new Vec2(60, 50)), Polygon2.Rectangle(16, 16, new Vec2(110, 40))];
        var site = new BoundingBox2(Vec2.Zero, new Vec2(180, 100));
        var s = new LbmSettings(InletVelocity: 0.08);
        var cpu = UrbanWind.Simulate(buildings, site, 2, 5, 270, steps: 300, settings: s);
        var gpu = UrbanWind.Simulate(buildings, site, 2, 5, 270, steps: 300, settings: s with { Backend = LbmBackend.Gpu });
        Assert.Equal(cpu.Speed.Length, gpu.Speed.Length);
        double max = 0;
        for (int i = 0; i < cpu.Speed.Length; i++) max = Math.Max(max, Math.Abs(cpu.SpeedRatio[i] - gpu.SpeedRatio[i]));
        Assert.True(max <= 1e-3, $"max speed-ratio difference {max:E2}");
        Assert.Equal(cpu.MaxSpeedRatio, gpu.MaxSpeedRatio, 1e-3);
    }
}
