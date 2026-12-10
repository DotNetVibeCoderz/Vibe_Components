using OilGas.Thermo;

namespace OilGas.Simulation;

/// <summary>
/// Live-oil (dissolved-gas) black-oil PVT for the <see cref="ThreePhaseBlackOilSimulator"/>: a saturated table
/// Rs(p), Bo(p), μo(p), Bg(p), μg(p) plus undersaturated-oil extrapolation from the bubble point,
/// Bo(p, Rs) = Bo,sat(pb)·exp(−co·(p − pb)) and μo(p, Rs) = μo,sat(pb)·(1 + cμ·(p − pb)), where pb = Pb(Rs) is the inverse of the
/// saturated Rs curve (variable bubble point). Water has constant compressibility. Units: psia, scf/STB, rb/STB, rb/Mscf, cP,
/// lbm/ft³ at stock-tank / standard conditions. Rs and Bo are interpolated linearly in p, gas through 1/Bg (as in ECLIPSE).
/// Values outside the table are extrapolated linearly from the end segments.
/// </summary>
public sealed class LiveOilPvt
{
    private readonly double[] _p, _rs, _bo, _muo, _bgInv, _mug;

    /// <summary>Create from a saturated table (user data, e.g. PVTO/PVDG).</summary>
    /// <param name="pressurePsia">Table pressures (strictly increasing), psia.</param>
    /// <param name="solutionGorScfStb">Saturated solution GOR Rs(p) (strictly increasing), scf/STB.</param>
    /// <param name="oilFvfRbStb">Saturated oil FVF Bo(p), rb/STB.</param>
    /// <param name="oilViscosityCp">Saturated oil viscosity μo(p), cP.</param>
    /// <param name="gasFvfRbPerMscf">Gas FVF Bg(p), rb/Mscf.</param>
    /// <param name="gasViscosityCp">Gas viscosity μg(p), cP.</param>
    /// <param name="undersaturatedOilCompressibilityPerPsi">Undersaturated oil compressibility co, 1/psi.</param>
    /// <param name="undersaturatedViscosibilityPerPsi">Undersaturated oil viscosibility cμ = (1/μo)·dμo/dp above pb, 1/psi.</param>
    /// <param name="waterFvfRbStb">Water FVF at <paramref name="waterReferencePressurePsia"/>, rb/STB.</param>
    /// <param name="waterCompressibilityPerPsi">Water compressibility, 1/psi.</param>
    /// <param name="waterViscosityCp">Water viscosity, cP.</param>
    /// <param name="waterReferencePressurePsia">Reference pressure of the water FVF, psia.</param>
    /// <param name="oilDensityLbmFt3">Stock-tank oil density, lbm/ft³.</param>
    /// <param name="waterDensityLbmFt3">Stock-tank water density, lbm/ft³.</param>
    /// <param name="gasDensityLbmFt3">Gas density at standard conditions, lbm/ft³ (≈ 0.0764·γg).</param>
    public LiveOilPvt(double[] pressurePsia, double[] solutionGorScfStb, double[] oilFvfRbStb, double[] oilViscosityCp,
        double[] gasFvfRbPerMscf, double[] gasViscosityCp, double undersaturatedOilCompressibilityPerPsi = 1.5e-5,
        double undersaturatedViscosibilityPerPsi = 5e-5, double waterFvfRbStb = 1.01, double waterCompressibilityPerPsi = 3e-6,
        double waterViscosityCp = 0.5, double waterReferencePressurePsia = 14.7, double oilDensityLbmFt3 = 53.0,
        double waterDensityLbmFt3 = 62.4, double gasDensityLbmFt3 = 0.0535)
    {
        int n = pressurePsia.Length;
        if (n < 2) throw new ArgumentException("At least two PVT rows are required.", nameof(pressurePsia));
        foreach (var a in new[] { solutionGorScfStb, oilFvfRbStb, oilViscosityCp, gasFvfRbPerMscf, gasViscosityCp })
            if (a.Length != n) throw new ArgumentException("All PVT columns must have the same length.");
        for (int i = 1; i < n; i++)
        {
            if (!(pressurePsia[i] > pressurePsia[i - 1])) throw new ArgumentException("Pressures must be strictly increasing.", nameof(pressurePsia));
            if (!(solutionGorScfStb[i] > solutionGorScfStb[i - 1]))
                throw new ArgumentException("The saturated Rs must be strictly increasing (it defines the bubble-point curve).", nameof(solutionGorScfStb));
        }
        for (int i = 0; i < n; i++)
            if (!(oilFvfRbStb[i] > 0 && oilViscosityCp[i] > 0 && gasFvfRbPerMscf[i] > 0 && gasViscosityCp[i] > 0))
                throw new ArgumentException("FVFs and viscosities must be positive.");
        _p = (double[])pressurePsia.Clone(); _rs = (double[])solutionGorScfStb.Clone(); _bo = (double[])oilFvfRbStb.Clone();
        _muo = (double[])oilViscosityCp.Clone(); _mug = (double[])gasViscosityCp.Clone();
        _bgInv = gasFvfRbPerMscf.Select(b => 1.0 / b).ToArray();
        Co = undersaturatedOilCompressibilityPerPsi; CMu = undersaturatedViscosibilityPerPsi;
        BwRef = waterFvfRbStb; Cw = waterCompressibilityPerPsi; MuW = waterViscosityCp; WaterReferencePressurePsia = waterReferencePressurePsia;
        OilDensitySc = oilDensityLbmFt3; WaterDensitySc = waterDensityLbmFt3; GasDensitySc = gasDensityLbmFt3;
    }

    /// <summary>
    /// Build the table from an OilGas.Thermo <see cref="BlackOilFluid"/> (Standing / Vasquez-Beggs / Glasø correlations). The
    /// saturated curve is extended above the fluid's own bubble point (to <paramref name="maxPressurePsia"/>) with the same
    /// correlations, so injected gas can re-dissolve and raise the bubble point. co and cμ are taken from the fluid just above
    /// its bubble point.
    /// </summary>
    /// <param name="fluid">Black-oil fluid (its temperature is the reservoir temperature).</param>
    /// <param name="maxPressurePsia">Highest table pressure, psia (above the highest pressure expected in the run).</param>
    /// <param name="points">Number of table rows (the fluid bubble point is always added).</param>
    public static LiveOilPvt FromFluid(BlackOilFluid fluid, double maxPressurePsia = 8000, int points = 40)
    {
        ArgumentNullException.ThrowIfNull(fluid);
        if (points < 4) throw new ArgumentOutOfRangeException(nameof(points));
        double pb = fluid.BubblePointPsia;
        // A companion fluid with a larger Rsb whose bubble point is above maxP provides the saturated curve above pb.
        double rsHigh = Math.Max(fluid.SolutionGorScfStb, 50);
        BlackOilFluid High(double rs) => new(fluid.ApiGravity, fluid.GasSpecificGravity, rs, fluid.TemperatureF, fluid.WaterSalinityWtPct,
            fluid.Co2MoleFraction, fluid.H2sMoleFraction)
        {
            BubblePointMethod = fluid.BubblePointMethod, OilFvfMethod = fluid.OilFvfMethod, ZFactorMethod = fluid.ZFactorMethod,
            SeparatorPressurePsia = fluid.SeparatorPressurePsia, SeparatorTemperatureF = fluid.SeparatorTemperatureF,
        };
        var high = High(rsHigh);
        for (int guard = 0; guard < 60 && high.BubblePointPsia < maxPressurePsia * 1.02; guard++) high = High(rsHigh *= 1.25);

        var ps = new List<double>();
        for (int i = 0; i < points; i++) ps.Add(14.696 + (maxPressurePsia - 14.696) * i / (points - 1));
        if (pb > 14.696 && pb < maxPressurePsia && ps.All(p => Math.Abs(p - pb) > 1)) { ps.Add(pb); ps.Sort(); }
        int n = ps.Count;
        double[] rs = new double[n], bo = new double[n], muo = new double[n], bg = new double[n], mug = new double[n];
        for (int i = 0; i < n; i++)
        {
            var row = ps[i] <= pb ? fluid.At(ps[i]) : high.At(ps[i]);
            rs[i] = row.SolutionGorScfStb; bo[i] = row.OilFvfRbStb; muo[i] = row.OilViscosityCp;
            bg[i] = row.GasFvfRbPerMscf; mug[i] = row.GasViscosityCp;
        }
        // enforce strict monotonicity of Rs (the correlation can flatten at very low pressure)
        for (int i = 1; i < n; i++) if (rs[i] <= rs[i - 1]) rs[i] = rs[i - 1] + 1e-3;
        var atPb = fluid.At(pb);
        var above = fluid.At(pb + 1000);
        double co = Math.Max(1e-7, Math.Log(atPb.OilFvfRbStb / above.OilFvfRbStb) / 1000);
        double cmu = Math.Max(0, (above.OilViscosityCp / atPb.OilViscosityCp - 1) / 1000);
        var w0 = fluid.At(pb); var w1 = fluid.At(pb + 1000);
        double cw = Math.Max(1e-7, Math.Log(w0.WaterFvfRbStb / w1.WaterFvfRbStb) / 1000);
        double rhoO = OilPvt.SpecificGravityFromApi(fluid.ApiGravity) * 62.428;
        double rhoW = WaterPvt.StandardDensityLbmFt3(fluid.WaterSalinityWtPct);
        double rhoG = 0.076362 * fluid.GasSpecificGravity;
        return new LiveOilPvt(ps.ToArray(), rs, bo, muo, bg, mug, co, cmu, w0.WaterFvfRbStb, cw, w0.WaterViscosityCp, pb, rhoO, rhoW, rhoG);
    }

    /// <summary>
    /// The PVT data of the SPE1 comparative problem (Odeh, JPT 1981): saturated table to 9014.7 psia, co from the undersaturated
    /// Bo at 9014.7 psia (1.579 for pb = 4014.7 psia) and cμ from μo there (0.74 cP).
    /// </summary>
    public static LiveOilPvt Spe1()
    {
        double[] p = [14.7, 264.7, 514.7, 1014.7, 2014.7, 2514.7, 3014.7, 4014.7, 5014.7, 9014.7];
        double[] rs = [1.0, 90.5, 180, 371, 636, 775, 930, 1270, 1618, 2984];
        double[] bo = [1.062, 1.15, 1.207, 1.295, 1.435, 1.5, 1.565, 1.695, 1.827, 2.357];
        double[] mo = [1.04, 0.975, 0.91, 0.83, 0.695, 0.641, 0.594, 0.51, 0.449, 0.203];
        double[] bg = [166.666, 12.093, 6.274, 3.197, 1.614, 1.294, 1.080, 0.811, 0.649, 0.386];
        double[] mg = [0.008, 0.0096, 0.0112, 0.014, 0.0189, 0.0208, 0.0228, 0.0268, 0.0309, 0.047];
        double co = Math.Log(1.695 / 1.579) / 5000.0;
        double cmu = (0.74 / 0.51 - 1) / 5000.0;
        return new LiveOilPvt(p, rs, bo, mo, bg, mg, co, cmu, 1.0, 3e-6, 0.31, 14.7, 46.244, 62.238, 0.0647);
    }

    /// <summary>Table pressures, psia.</summary>
    public IReadOnlyList<double> Pressure => _p;
    /// <summary>Undersaturated oil compressibility, 1/psi.</summary>
    public double Co { get; }
    /// <summary>Undersaturated oil viscosibility, 1/psi.</summary>
    public double CMu { get; }
    /// <summary>Water FVF at the reference pressure, rb/STB.</summary>
    public double BwRef { get; }
    /// <summary>Water compressibility, 1/psi.</summary>
    public double Cw { get; }
    /// <summary>Water viscosity, cP.</summary>
    public double MuW { get; }
    /// <summary>Reference pressure of the water FVF, psia.</summary>
    public double WaterReferencePressurePsia { get; }
    /// <summary>Stock-tank oil density, lbm/ft³.</summary>
    public double OilDensitySc { get; }
    /// <summary>Stock-tank water density, lbm/ft³.</summary>
    public double WaterDensitySc { get; }
    /// <summary>Standard-condition gas density, lbm/ft³.</summary>
    public double GasDensitySc { get; }

    private static double Interp(double[] xs, double[] ys, double x)
    {
        int n = xs.Length;
        int i;
        if (x <= xs[0]) i = 0;
        else if (x >= xs[n - 1]) i = n - 2;
        else { i = Array.BinarySearch(xs, x); if (i < 0) i = ~i - 1; if (i > n - 2) i = n - 2; }
        double t = (x - xs[i]) / (xs[i + 1] - xs[i]);
        return ys[i] + t * (ys[i + 1] - ys[i]);
    }

    /// <summary>Saturated solution GOR at pressure, scf/STB.</summary>
    public double SaturatedRs(double pressurePsia) => Math.Max(0, Interp(_p, _rs, pressurePsia));

    /// <summary>Bubble-point pressure of oil with solution GOR <paramref name="rsScfStb"/>, psia (inverse of <see cref="SaturatedRs"/>).</summary>
    public double BubblePoint(double rsScfStb) => Interp(_rs, _p, rsScfStb);

    /// <summary>Oil FVF at pressure p of oil holding Rs (saturated if Rs ≥ Rs,sat(p)), rb/STB.</summary>
    public double OilFvf(double pressurePsia, double rsScfStb)
    {
        double pb = BubblePoint(rsScfStb);
        return Interp(_p, _bo, pb) * Math.Exp(-Co * (pressurePsia - pb));
    }

    /// <summary>Oil viscosity at pressure p of oil holding Rs, cP.</summary>
    public double OilViscosity(double pressurePsia, double rsScfStb)
    {
        double pb = BubblePoint(rsScfStb);
        return Math.Max(1e-3, Interp(_p, _muo, pb)) * Math.Max(0.1, 1 + CMu * (pressurePsia - pb));
    }

    /// <summary>Saturated oil FVF, rb/STB.</summary>
    public double SaturatedOilFvf(double pressurePsia) => Interp(_p, _bo, pressurePsia);

    /// <summary>Gas FVF, rb/Mscf (interpolated through 1/Bg).</summary>
    public double GasFvf(double pressurePsia) => 1.0 / Math.Max(1e-9, Interp(_p, _bgInv, pressurePsia));

    /// <summary>Gas viscosity, cP.</summary>
    public double GasViscosity(double pressurePsia) => Math.Max(1e-4, Interp(_p, _mug, pressurePsia));

    /// <summary>Water FVF, rb/STB.</summary>
    public double WaterFvf(double pressurePsia) => BwRef * Math.Exp(-Cw * (pressurePsia - WaterReferencePressurePsia));

    /// <summary>Reservoir oil density (stock-tank oil + dissolved gas), lbm/ft³.</summary>
    public double OilDensity(double pressurePsia, double rsScfStb) =>
        (OilDensitySc + rsScfStb * GasDensitySc / 5.614583) / OilFvf(pressurePsia, rsScfStb);

    /// <summary>Reservoir gas density, lbm/ft³.</summary>
    public double GasDensity(double pressurePsia) => GasDensitySc * 1000 / (5.614583 * GasFvf(pressurePsia));

    /// <summary>Reservoir water density, lbm/ft³.</summary>
    public double WaterDensity(double pressurePsia) => WaterDensitySc / WaterFvf(pressurePsia);
}

/// <summary>Three-phase oil relative-permeability model.</summary>
public enum ThreePhaseOilModel
{
    /// <summary>Stone's model II (normalized form of Aziz &amp; Settari).</summary>
    StoneII,
    /// <summary>Baker (1988) saturation-weighted linear interpolation between krow and krog.</summary>
    Baker,
}

/// <summary>
/// Three-phase relative permeability from Corey water-oil (krw, krow vs Sw) and gas-oil (krg, krog vs Sg, at connate water)
/// curves, combined into kro(Sw, Sg) with Stone II or Baker. KroMax is the oil relative permeability at connate water (krocw).
/// </summary>
/// <param name="Swc">Connate (irreducible) water saturation.</param>
/// <param name="Sorw">Residual oil saturation to water.</param>
/// <param name="Sorg">Residual oil saturation to gas.</param>
/// <param name="Sgc">Critical gas saturation.</param>
/// <param name="KrwMax">krw at 1 − Sorw.</param>
/// <param name="KrgMax">krg at 1 − Swc − Sorg.</param>
/// <param name="KroMax">krocw: oil relative permeability at connate water and no gas.</param>
/// <param name="Nw">Corey exponent of krw.</param>
/// <param name="Now">Corey exponent of krow.</param>
/// <param name="Ng">Corey exponent of krg.</param>
/// <param name="Nog">Corey exponent of krog.</param>
/// <param name="Model">Three-phase oil model.</param>
public sealed record ThreePhaseRelPerm(double Swc = 0.2, double Sorw = 0.2, double Sorg = 0.1, double Sgc = 0.05, double KrwMax = 0.3,
    double KrgMax = 0.8, double KroMax = 0.8, double Nw = 2, double Now = 2, double Ng = 2, double Nog = 2,
    ThreePhaseOilModel Model = ThreePhaseOilModel.StoneII)
{
    /// <summary>Water relative permeability.</summary>
    public double Krw(double sw) => KrwMax * Math.Pow(Math.Clamp((sw - Swc) / (1 - Swc - Sorw), 0, 1), Nw);
    /// <summary>Oil relative permeability in the water-oil system.</summary>
    public double Krow(double sw) => KroMax * Math.Pow(Math.Clamp((1 - sw - Sorw) / (1 - Swc - Sorw), 0, 1), Now);
    /// <summary>Gas relative permeability (gas-oil system at connate water).</summary>
    public double Krg(double sg) => KrgMax * Math.Pow(Math.Clamp((sg - Sgc) / (1 - Swc - Sorg - Sgc), 0, 1), Ng);
    /// <summary>Oil relative permeability in the gas-oil system at connate water.</summary>
    public double Krog(double sg) => KroMax * Math.Pow(Math.Clamp((1 - Swc - sg - Sorg) / (1 - Swc - Sorg), 0, 1), Nog);

    /// <summary>Three-phase oil relative permeability kro(Sw, Sg).</summary>
    public double Kro(double sw, double sg)
    {
        double krow = Krow(sw), krog = Krog(sg);
        if (Model == ThreePhaseOilModel.Baker)
        {
            double a = Math.Max(0, sw - Swc), b = Math.Max(0, sg);
            return a + b <= 1e-12 ? krow : (a * krow + b * krog) / (a + b);
        }
        double krw = Krw(sw), krg = Krg(sg);
        double k = KroMax * ((krow / KroMax + krw) * (krog / KroMax + krg) - (krw + krg));
        return Math.Clamp(k, 0, KroMax);
    }
}
