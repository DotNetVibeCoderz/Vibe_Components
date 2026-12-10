using OilGas.Numerics;

namespace OilGas.Pipeline;

/// <summary>
/// Swappable numerical kernel for pipeline transients (managed default; a native Rust implementation can be plugged in via
/// <see cref="TransientKernels.Default"/>). All methods operate on spans and must not allocate.
/// </summary>
public interface ITransientKernel
{
    /// <summary>
    /// Method-of-characteristics interior update for nodes 1..N−1:
    /// Cp = H[i−1] + B·Q[i−1] − R·Q[i−1]|Q[i−1]|, Cm = H[i+1] − B·Q[i+1] + R·Q[i+1]|Q[i+1]|, Hp = (Cp+Cm)/2, Qp = (Cp−Cm)/(2B).
    /// </summary>
    void MocInterior(ReadOnlySpan<double> h, ReadOnlySpan<double> q, Span<double> hNew, Span<double> qNew, double b, double r);

    /// <summary>Solve a tridiagonal system (sub-diagonal a, diagonal b, super-diagonal c, rhs d) into x.</summary>
    void Tridiagonal(ReadOnlySpan<double> a, ReadOnlySpan<double> b, ReadOnlySpan<double> c, ReadOnlySpan<double> d, Span<double> x);
}

/// <summary>Managed (C#) implementation of <see cref="ITransientKernel"/>.</summary>
public sealed class ManagedTransientKernel : ITransientKernel
{
    /// <inheritdoc />
    public void MocInterior(ReadOnlySpan<double> h, ReadOnlySpan<double> q, Span<double> hNew, Span<double> qNew, double b, double r)
    {
        int n = h.Length - 1;
        for (int i = 1; i < n; i++)
        {
            double qa = q[i - 1], qb = q[i + 1];
            double cp = h[i - 1] + b * qa - r * qa * System.Math.Abs(qa);
            double cm = h[i + 1] - b * qb + r * qb * System.Math.Abs(qb);
            hNew[i] = 0.5 * (cp + cm);
            qNew[i] = (cp - cm) / (2 * b);
        }
    }

    /// <inheritdoc />
    public void Tridiagonal(ReadOnlySpan<double> a, ReadOnlySpan<double> b, ReadOnlySpan<double> c, ReadOnlySpan<double> d, Span<double> x) =>
        Solvers.Tridiagonal(a, b, c, d, x);
}

/// <summary>Global kernel selection for pipeline transients.</summary>
public static class TransientKernels
{
    /// <summary>Kernel used by <see cref="WaterHammerMoc"/> and <see cref="GasTransientPipeline"/> (default: managed).</summary>
    public static ITransientKernel Default { get; set; } = new ManagedTransientKernel();
}

/// <summary>Water-hammer simulation result. Head history is stored row-major [record, node].</summary>
public sealed record WaterHammerResult(
    double[] TimeS, double[] ChainageM, double[] ValveHeadM, double[] ValveFlowM3PerS, double[] UpstreamFlowM3PerS,
    double[] MaxHeadEnvelopeM, double[] MinHeadEnvelopeM, double MaxHeadM, double MinHeadM, double JoukowskyRiseM,
    double[] HeadHistoryM, int Nodes, int Records, double TimeStepS);

/// <summary>
/// One-dimensional liquid water-hammer by the method of characteristics (Wylie &amp; Streeter, <i>Fluid Transients in Systems</i>, Ch. 3),
/// with quasi-steady Darcy friction. Scenarios: downstream valve closure (reservoir upstream) and upstream pump trip
/// (flow run-down to zero against a check valve, reservoir downstream). Δt = Δx/a (Courant number 1).
/// </summary>
public sealed class WaterHammerMoc
{
    private const double G = 9.80665;

    /// <summary>Create a single-pipe MOC model.</summary>
    /// <param name="lengthM">Pipe length, m.</param>
    /// <param name="diameterM">Inner diameter, m.</param>
    /// <param name="waveSpeedMps">Pressure wave speed, m/s.</param>
    /// <param name="frictionFactor">Darcy friction factor.</param>
    /// <param name="reaches">Number of reaches N (N+1 nodes).</param>
    public WaterHammerMoc(double lengthM, double diameterM, double waveSpeedMps, double frictionFactor, int reaches = 20)
    {
        LengthM = lengthM; DiameterM = diameterM; WaveSpeedMps = waveSpeedMps; FrictionFactor = frictionFactor; Reaches = reaches;
    }

    /// <summary>Length, m.</summary>
    public double LengthM { get; }
    /// <summary>Diameter, m.</summary>
    public double DiameterM { get; }
    /// <summary>Wave speed, m/s.</summary>
    public double WaveSpeedMps { get; }
    /// <summary>Darcy friction factor.</summary>
    public double FrictionFactor { get; }
    /// <summary>Number of reaches.</summary>
    public int Reaches { get; }
    /// <summary>Head history is recorded every this many steps.</summary>
    public int RecordEvery { get; set; } = 1;
    /// <summary>Kernel (defaults to <see cref="TransientKernels.Default"/>).</summary>
    public ITransientKernel? Kernel { get; set; }

    /// <summary>Joukowsky head rise ΔH = a·ΔV/g, m.</summary>
    public static double Joukowsky(double waveSpeedMps, double velocityChangeMps) => waveSpeedMps * velocityChangeMps / G;

    /// <summary>Korteweg wave speed a = √((K/ρ)/(1 + c₁·K·D/(E·e))), m/s.</summary>
    /// <param name="bulkModulusPa">Liquid bulk modulus (water 2.2e9 Pa).</param>
    /// <param name="densityKgPerM3">Liquid density.</param>
    /// <param name="diameterM">Pipe diameter.</param>
    /// <param name="wallThicknessM">Wall thickness.</param>
    /// <param name="youngModulusPa">Pipe Young's modulus (steel 2.07e11 Pa).</param>
    /// <param name="c1">Anchoring factor (1 for expansion joints; 1 − ν² for anchored against axial movement).</param>
    public static double WaveSpeed(double bulkModulusPa, double densityKgPerM3, double diameterM, double wallThicknessM, double youngModulusPa, double c1 = 1.0) =>
        System.Math.Sqrt(bulkModulusPa / densityKgPerM3 / (1 + c1 * bulkModulusPa * diameterM / (youngModulusPa * wallThicknessM)));

    private (double B, double R, double Dt) Coeffs()
    {
        double area = System.Math.PI * DiameterM * DiameterM / 4;
        double dx = LengthM / Reaches;
        return (WaveSpeedMps / (G * area), FrictionFactor * dx / (2 * G * DiameterM * area * area), dx / WaveSpeedMps);
    }

    /// <summary>Downstream valve closure with τ(t) = (1 − t/tc)^Em; upstream constant-head reservoir.</summary>
    /// <param name="reservoirHeadM">Upstream reservoir head, m.</param>
    /// <param name="initialFlowM3PerS">Initial steady flow, m³/s.</param>
    /// <param name="closureTimeS">Closure time (0 = instantaneous).</param>
    /// <param name="durationS">Simulated time.</param>
    /// <param name="closureExponent">Em (1 = linear).</param>
    public WaterHammerResult SimulateValveClosure(double reservoirHeadM, double initialFlowM3PerS, double closureTimeS, double durationS, double closureExponent = 1.0)
    {
        var (b, r, dt) = Coeffs();
        int n = Reaches;
        var h = new double[n + 1]; var q = new double[n + 1];
        for (int i = 0; i <= n; i++) { q[i] = initialFlowM3PerS; h[i] = reservoirHeadM - i * r * initialFlowM3PerS * initialFlowM3PerS; }
        double h0 = h[n];
        if (h0 <= 0) throw new InvalidOperationException("Steady valve head must be positive.");
        double q0 = initialFlowM3PerS;
        return Run(h, q, dt, b, r, durationS, Joukowsky(WaveSpeedMps, q0 / (System.Math.PI * DiameterM * DiameterM / 4)),
            (t, hh, qq, hn, qn) =>
            {
                // upstream reservoir
                double cm = hh[1] - b * qq[1] + r * qq[1] * System.Math.Abs(qq[1]);
                hn[0] = reservoirHeadM; qn[0] = (reservoirHeadM - cm) / b;
                // downstream valve
                double tau = closureTimeS <= 0 ? 0 : System.Math.Pow(System.Math.Max(0, 1 - t / closureTimeS), closureExponent);
                double qa = qq[n - 1];
                double cp = hh[n - 1] + b * qa - r * qa * System.Math.Abs(qa);
                double cv = (tau * q0) * (tau * q0) / (2 * h0);
                double qp = cv > 0 ? -b * cv + System.Math.Sqrt(b * b * cv * cv + 2 * cv * cp) : 0;
                qn[n] = qp; hn[n] = cp - b * qp;
            });
    }

    /// <summary>Upstream pump trip: pump flow runs down linearly to zero over <paramref name="rundownTimeS"/> (check valve then holds Q = 0); downstream reservoir.</summary>
    public WaterHammerResult SimulatePumpTrip(double downstreamHeadM, double initialFlowM3PerS, double rundownTimeS, double durationS)
    {
        var (b, r, dt) = Coeffs();
        int n = Reaches;
        var h = new double[n + 1]; var q = new double[n + 1];
        double q0 = initialFlowM3PerS;
        for (int i = 0; i <= n; i++) { q[i] = q0; h[i] = downstreamHeadM + (n - i) * r * q0 * q0; }
        return Run(h, q, dt, b, r, durationS, Joukowsky(WaveSpeedMps, q0 / (System.Math.PI * DiameterM * DiameterM / 4)),
            (t, hh, qq, hn, qn) =>
            {
                double qp = rundownTimeS <= 0 ? 0 : q0 * System.Math.Max(0, 1 - t / rundownTimeS);
                double cm = hh[1] - b * qq[1] + r * qq[1] * System.Math.Abs(qq[1]);
                qn[0] = qp; hn[0] = cm + b * qp;
                double qa = qq[n - 1];
                double cp = hh[n - 1] + b * qa - r * qa * System.Math.Abs(qa);
                hn[n] = downstreamHeadM; qn[n] = (cp - downstreamHeadM) / b;
            });
    }

    private delegate void Boundary(double t, double[] h, double[] q, double[] hNew, double[] qNew);

    private WaterHammerResult Run(double[] h, double[] q, double dt, double b, double r, double duration, double jouk, Boundary bc)
    {
        var k = Kernel ?? TransientKernels.Default;
        int n = Reaches, steps = (int)System.Math.Ceiling(duration / dt);
        var hn = new double[n + 1]; var qn = new double[n + 1];
        var hmax = (double[])h.Clone(); var hmin = (double[])h.Clone();
        int every = System.Math.Max(1, RecordEvery);
        int records = steps / every + 1;
        var time = new double[records]; var hv = new double[records]; var qv = new double[records]; var qu = new double[records];
        var hist = new double[records * (n + 1)];
        void Rec(int idx, double t) { time[idx] = t; hv[idx] = h[n]; qv[idx] = q[n]; qu[idx] = q[0]; Array.Copy(h, 0, hist, idx * (n + 1), n + 1); }
        Rec(0, 0);
        int rec = 1;
        for (int s = 1; s <= steps; s++)
        {
            double t = s * dt;
            k.MocInterior(h, q, hn, qn, b, r);
            bc(t, h, q, hn, qn);
            (h, hn) = (hn, h); (q, qn) = (qn, q);
            for (int i = 0; i <= n; i++) { if (h[i] > hmax[i]) hmax[i] = h[i]; if (h[i] < hmin[i]) hmin[i] = h[i]; }
            if (s % every == 0 && rec < records) Rec(rec++, t);
        }
        var x = new double[n + 1];
        for (int i = 0; i <= n; i++) x[i] = i * LengthM / n;
        double mx = double.MinValue, mn = double.MaxValue;
        for (int i = 0; i <= n; i++) { mx = System.Math.Max(mx, hmax[i]); mn = System.Math.Min(mn, hmin[i]); }
        if (rec < records) { Array.Resize(ref time, rec); Array.Resize(ref hv, rec); Array.Resize(ref qv, rec); Array.Resize(ref qu, rec); Array.Resize(ref hist, rec * (n + 1)); }
        return new WaterHammerResult(time, x, hv, qv, qu, hmax, hmin, mx, mn, jouk, hist, n + 1, rec, dt);
    }
}

/// <summary>Isothermal gas transient result. Pressure history is row-major [record, node].</summary>
public sealed record GasTransientResult(double[] TimeS, double[] ChainageKm, double[] InletFlowKgPerS, double[] OutletFlowKgPerS,
    double[] OutletPressureKPa, double[] LinePackKg, double[] FinalPressureKPa, double[] PressureHistoryKPa, int Nodes);

/// <summary>
/// Isothermal gas pipeline transient for pack/unpack studies. Continuity (A/c²)∂p/∂t + ∂ṁ/∂x = 0 and quasi-steady friction
/// momentum ∂(p²)/∂x = −f·c²·ṁ|ṁ|/(D·A²) are discretised fully implicitly in ψ = p² on a node-centred grid; the
/// nonlinear friction conductance and storage term are Picard-linearised and each linear system is tridiagonal (Thomas algorithm).
/// Boundary conditions: fixed inlet pressure, prescribed outlet mass flow ṁ_out(t). c² = Z·R·T/M.
/// </summary>
public sealed class GasTransientPipeline
{
    /// <summary>Create a model.</summary>
    /// <param name="lengthKm">Length, km.</param>
    /// <param name="diameterMm">Inner diameter, mm.</param>
    /// <param name="frictionFactor">Darcy friction factor.</param>
    /// <param name="segments">Number of segments.</param>
    /// <param name="specificGravity">Gas gravity.</param>
    /// <param name="temperatureK">Isothermal temperature, K.</param>
    /// <param name="compressibility">Constant Z.</param>
    public GasTransientPipeline(double lengthKm, double diameterMm, double frictionFactor = 0.01, int segments = 50,
        double specificGravity = 0.6, double temperatureK = 288.15, double compressibility = 0.9)
    {
        LengthKm = lengthKm; DiameterMm = diameterMm; FrictionFactor = frictionFactor; Segments = segments;
        SoundSpeedSquared = compressibility * GasCorrelations.R * temperatureK / (specificGravity * GasCorrelations.AirMolarMass / 1000);
    }

    /// <summary>Length, km.</summary>
    public double LengthKm { get; }
    /// <summary>Diameter, mm.</summary>
    public double DiameterMm { get; }
    /// <summary>Darcy friction factor.</summary>
    public double FrictionFactor { get; }
    /// <summary>Segments.</summary>
    public int Segments { get; }
    /// <summary>Isothermal sound speed squared c² = ZRT/M, m²/s².</summary>
    public double SoundSpeedSquared { get; }
    /// <summary>Kernel (defaults to <see cref="TransientKernels.Default"/>).</summary>
    public ITransientKernel? Kernel { get; set; }

    private double Area => System.Math.PI * System.Math.Pow(DiameterMm / 1000, 2) / 4;

    /// <summary>Steady pressure profile p(x) = √(p₁² − f c² ṁ|ṁ| x/(D A²)), kPa.</summary>
    public double[] SteadyPressureKPa(double inletPressureKPa, double massFlowKgPerS)
    {
        int n = Segments;
        var p = new double[n + 1];
        double d = DiameterMm / 1000, a = Area, dx = LengthKm * 1000 / n, p1 = inletPressureKPa * 1000;
        for (int i = 0; i <= n; i++)
        {
            double v = p1 * p1 - FrictionFactor * SoundSpeedSquared * massFlowKgPerS * System.Math.Abs(massFlowKgPerS) * i * dx / (d * a * a);
            p[i] = v > 0 ? System.Math.Sqrt(v) / 1000 : double.NaN;
        }
        return p;
    }

    /// <summary>Line pack (kg) of a pressure profile (kPa).</summary>
    public double LinePackKg(ReadOnlySpan<double> pressureKPa)
    {
        int n = Segments; double dx = LengthKm * 1000 / n, s = 0;
        for (int i = 0; i <= n; i++) s += pressureKPa[i] * 1000 * (i == 0 || i == n ? 0.5 : 1);
        return s * dx * Area / SoundSpeedSquared;
    }

    /// <summary>Simulate from the steady state at ṁ_out(0).</summary>
    /// <param name="inletPressureKPa">Fixed inlet pressure, kPa abs.</param>
    /// <param name="outletMassFlowKgPerS">Outlet mass flow schedule.</param>
    /// <param name="durationS">Duration, s.</param>
    /// <param name="timeStepS">Time step, s (implicit scheme; large steps are stable).</param>
    /// <param name="recordEvery">Record every n steps.</param>
    public GasTransientResult Simulate(double inletPressureKPa, Func<double, double> outletMassFlowKgPerS, double durationS, double timeStepS, int recordEvery = 1)
    {
        var k = Kernel ?? TransientKernels.Default;
        int n = Segments, nn = n + 1;
        double d = DiameterMm / 1000, a = Area, dx = LengthKm * 1000 / n, c2 = SoundSpeedSquared;
        double m0 = outletMassFlowKgPerS(0);
        var p = SteadyPressureKPa(inletPressureKPa, m0);
        for (int i = 0; i < nn; i++) { if (double.IsNaN(p[i])) throw new InvalidOperationException("Initial flow not feasible for the inlet pressure."); p[i] *= 1000; }
        var pOld = new double[nn]; var psi = new double[nn];
        var lo = new double[nn]; var di = new double[nn]; var up = new double[nn]; var rhs = new double[nn];
        var kap = new double[n]; var mEdge = new double[n];
        for (int e = 0; e < n; e++) mEdge[e] = m0;
        double mRef = System.Math.Max(System.Math.Abs(m0), 1e-3);
        int steps = (int)System.Math.Ceiling(durationS / timeStepS);
        int every = System.Math.Max(1, recordEvery), records = steps / every + 1;
        var time = new double[records]; var mIn = new double[records]; var mOut = new double[records]; var pOut = new double[records]; var pack = new double[records];
        var hist = new double[records * nn];
        var tmpK = new double[nn];
        void Rec(int r, double t, double mo)
        {
            time[r] = t; mIn[r] = mEdge[0]; mOut[r] = mo; pOut[r] = p[n] / 1000;
            for (int i = 0; i < nn; i++) { tmpK[i] = p[i] / 1000; hist[r * nn + i] = tmpK[i]; }
            pack[r] = LinePackKg(tmpK);
        }
        Rec(0, 0, m0);
        int rec = 1;
        double pin = inletPressureKPa * 1000;
        for (int s = 1; s <= steps; s++)
        {
            double t = s * timeStepS, mo = outletMassFlowKgPerS(t);
            Array.Copy(p, pOld, nn);
            for (int pic = 0; pic < 30; pic++)
            {
                for (int e = 0; e < n; e++) kap[e] = d * a * a / (FrictionFactor * c2 * System.Math.Max(System.Math.Abs(mEdge[e]), 1e-3 * mRef)) / dx;
                lo[0] = 0; di[0] = 1; up[0] = 0; rhs[0] = pin * pin;
                for (int i = 1; i < nn; i++)
                {
                    double vol = (i == n ? 0.5 : 1) * dx;
                    double alpha = a * vol / c2 / ((p[i] + pOld[i]) * timeStepS);
                    double kl = kap[i - 1], kr = i < n ? kap[i] : 0;
                    lo[i] = -kl; up[i] = -kr; di[i] = alpha + kl + kr;
                    rhs[i] = alpha * pOld[i] * pOld[i] - (i == n ? mo : 0);
                }
                k.Tridiagonal(lo, di, up, rhs, psi);
                double change = 0;
                for (int i = 0; i < nn; i++)
                {
                    double pn = System.Math.Sqrt(System.Math.Max(psi[i], 1.0));
                    change = System.Math.Max(change, System.Math.Abs(pn - p[i]) / pn);
                    p[i] = pn;
                }
                for (int e = 0; e < n; e++) mEdge[e] = -kap[e] * (psi[e + 1] - psi[e]);
                if (change < 1e-10) break;
            }
            if (s % every == 0 && rec < records) Rec(rec++, t, mo);
        }
        var x = new double[nn];
        for (int i = 0; i < nn; i++) x[i] = i * LengthKm / n;
        var fin = new double[nn];
        for (int i = 0; i < nn; i++) fin[i] = p[i] / 1000;
        if (rec < records)
        {
            Array.Resize(ref time, rec); Array.Resize(ref mIn, rec); Array.Resize(ref mOut, rec); Array.Resize(ref pOut, rec);
            Array.Resize(ref pack, rec); Array.Resize(ref hist, rec * nn);
        }
        return new GasTransientResult(time, x, mIn, mOut, pOut, pack, fin, hist, nn);
    }
}
