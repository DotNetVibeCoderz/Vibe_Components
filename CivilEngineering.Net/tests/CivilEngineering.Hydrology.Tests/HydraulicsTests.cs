using CivilEngineering.Hydrology.Hydraulics;

namespace CivilEngineering.Hydrology.Tests;

public class HydraulicsTests
{
    [Fact]
    public void Manning_RectangularHandCalculation()
    {
        // b = 3 m, y = 1.5 m, n = 0.013, S = 0.001: A = 4.5, P = 6, R = 0.75 -> Q = (1/0.013)·4.5·0.75^(2/3)·√0.001 = 9.036 m³/s.
        var sec = new RectangularSection(3);
        double q = OpenChannel.ManningDischarge(sec, 1.5, 0.013, 0.001);
        Assert.Equal(9.036, q, 1e-3);
        Assert.Equal(1.5, OpenChannel.NormalDepth(sec, q, 0.013, 0.001), 1e-9);
    }

    [Fact]
    public void CriticalDepth_RectangularClosedForm()
    {
        // y_c = (q²/g)^(1/3) with q = Q/b; Fr = 1 at y_c.
        var sec = new RectangularSection(3);
        double yc = OpenChannel.CriticalDepth(sec, 9.035);
        Assert.Equal(Math.Cbrt(Math.Pow(9.035 / 3, 2) / OpenChannel.Gravity), yc, 1e-9);
        var f = OpenChannel.Analyze(sec, 9.035, yc);
        Assert.Equal(1, f.Froude, 1e-9);
        Assert.Equal(FlowRegime.Critical, f.Regime);
        Assert.Equal(1.5 * yc, f.SpecificEnergy, 1e-9); // E_min = 1.5·y_c for rectangles
        Assert.Equal(FlowRegime.Subcritical, OpenChannel.Analyze(sec, 9.035, 1.5).Regime);
    }

    [Fact]
    public void Trapezoidal_ChowExample()
    {
        // Trapezoid b = 6 m, z = 2, n = 0.025, S = 0.001, y = 2 m (hand calc): A = 20, P = 6 + 2·2·√5 = 14.944,
        // R = 1.3383, Q = (1/0.025)·20·1.3383^(2/3)·0.031623 = 30.72 m³/s.
        var sec = new TrapezoidalSection(6, 2);
        Assert.Equal(20, sec.Area(2), 1e-12);
        Assert.Equal(6 + 4 * Math.Sqrt(5), sec.WettedPerimeter(2), 1e-12);
        double q = OpenChannel.ManningDischarge(sec, 2, 0.025, 0.001);
        Assert.Equal(30.72, q, 0.01);
        Assert.Equal(2, OpenChannel.UniformFlow(sec, q, 0.025, 0.001).Depth, 1e-9);
        // Critical depth satisfies Q²T/(gA³) = 1.
        double yc = OpenChannel.CriticalDepth(sec, q);
        Assert.Equal(1, q * q * sec.TopWidth(yc) / (OpenChannel.Gravity * Math.Pow(sec.Area(yc), 3)), 1e-9);
        double sc = OpenChannel.CriticalSlope(sec, q, 0.025);
        Assert.Equal(yc, OpenChannel.NormalDepth(sec, q, 0.025, sc), 1e-6);
    }

    [Fact]
    public void Circular_PartFullProperties()
    {
        var sec = new CircularSection(1.0);
        Assert.Equal(Math.PI / 8, sec.Area(0.5), 1e-12);
        Assert.Equal(Math.PI / 2, sec.WettedPerimeter(0.5), 1e-12);
        Assert.Equal(1.0, sec.TopWidth(0.5), 1e-12);
        double qFull = OpenChannel.ManningDischarge(sec, 1.0, 0.013, 0.005);
        // Full: (1/n)(πD²/4)(D/4)^(2/3)√S
        Assert.Equal(1 / 0.013 * Math.PI / 4 * Math.Pow(0.25, 2.0 / 3) * Math.Sqrt(0.005), qFull, 1e-9);
        Assert.Equal(qFull / 2, OpenChannel.ManningDischarge(sec, 0.5, 0.013, 0.005), 1e-9); // half full = half of full flow
        double yMax = OpenChannel.DepthOfMaxDischarge(sec, 0.013, 0.005);
        Assert.Equal(0.938, yMax, 2e-3);
        Assert.Equal(1.076, OpenChannel.ManningDischarge(sec, yMax, 0.013, 0.005) / qFull, 2e-3);
        Assert.Equal(0.5, OpenChannel.NormalDepth(sec, qFull / 2, 0.013, 0.005), 1e-9);
        Assert.Throws<InvalidOperationException>(() => OpenChannel.NormalDepth(sec, 1.1 * qFull, 0.013, 0.005));
    }

    [Fact]
    public void HazenWilliams_AgreesWithVelocityForm()
    {
        // Independent SI velocity form V = 0.849·C·R^0.63·S^0.54 (R = D/4).
        double d = 0.3, c = 120, l = 1000, q = 0.1;
        double hf = PipeFlow.HazenWilliamsHeadLoss(q, d, l, c);
        double v = 0.849 * c * Math.Pow(d / 4, 0.63) * Math.Pow(hf / l, 0.54);
        Assert.Equal(q, v * Math.PI * d * d / 4, q * 5e-3);
        Assert.Equal(q, PipeFlow.HazenWilliamsDischarge(hf, d, l, c), 1e-12);
    }

    [Fact]
    public void FrictionFactors_MoodyValues()
    {
        // Colebrook at Re = 1e5, ε/D = 1e-4: f = 0.01851 (Moody chart / White, Fluid Mechanics).
        Assert.Equal(0.0185, PipeFlow.Colebrook(1e5, 1e-4), 2e-4);
        Assert.Equal(PipeFlow.Colebrook(1e5, 1e-4), PipeFlow.SwameeJain(1e5, 1e-4), 0.01 * 0.0185);
        Assert.Equal(PipeFlow.Colebrook(1e7, 1e-3), PipeFlow.SwameeJain(1e7, 1e-3), 0.01 * 0.02);
        Assert.Equal(0.064, PipeFlow.SwameeJain(1000, 0.001), 1e-12);
        var r = PipeFlow.DarcyWeisbach(0.05, 0.2, 500, 0.045e-3);
        Assert.False(r.IsLaminar);
        Assert.Equal(r.FrictionFactor * 500 / 0.2 * r.Velocity * r.Velocity / (2 * OpenChannel.Gravity), r.HeadLoss, 1e-12);
    }

    [Fact]
    public void Sizing_PipeAndChannels()
    {
        var pipe = ChannelDesign.SizeCircularPipe(0.5, 0.005, 0.013, 0.8);
        Assert.True(pipe.DepthRatio <= 0.8);
        // The next smaller standard size must be insufficient.
        var diameters = ChannelDesign.StandardDiameters;
        double d = ((CircularSection)pipe.Section).Diameter;
        double smaller = diameters[diameters.ToList().IndexOf(d) - 1];
        Assert.True(OpenChannel.ManningDischarge(new CircularSection(smaller), 0.8 * smaller, 0.013, 0.005) < 0.5);

        var rect = ChannelDesign.SizeRectangularChannel(5, 0.002, 0.015);
        var rs = (RectangularSection)rect.Section;
        Assert.Equal(2 * rect.Flow.Depth, rs.Width, 1e-9);
        Assert.Equal(5, OpenChannel.ManningDischarge(rs, rect.Flow.Depth, 0.015, 0.002), 1e-6);
        Assert.Equal(rect.Flow.Depth + Math.Max(0.3, 0.2 * rect.Flow.Depth), rect.TotalHeight, 1e-12);

        var trap = ChannelDesign.SizeTrapezoidalChannel(10, 0.001, 0.025, 1.5);
        var ts = (TrapezoidalSection)trap.Section;
        // Best hydraulic section: R = y/2.
        Assert.Equal(trap.Flow.Depth / 2, ts.HydraulicRadius(trap.Flow.Depth), 1e-9);

        var (dp, flow) = ChannelDesign.SizePressurePipe(0.05, 1000, 10, 0.045e-3);
        Assert.True(flow.HeadLoss <= 10);
        Assert.True(PipeFlow.DarcyWeisbach(0.05, diameters[diameters.ToList().IndexOf(dp) - 1], 1000, 0.045e-3).HeadLoss > 10);
    }
}
