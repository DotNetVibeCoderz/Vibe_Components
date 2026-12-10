namespace OilGas.WellLog;

/// <summary>Shale-volume transform from the gamma-ray index.</summary>
public enum VshMethod { Linear, LarionovTertiary, LarionovOlder, Clavier, Steiber }

/// <summary>Shale volume (Vsh) from gamma ray. All results are fractions clamped to [0, 1].</summary>
public static class ShaleVolume
{
    /// <summary>Gamma-ray index IGR = (GR − GRclean)/(GRshale − GRclean), clamped to [0, 1].</summary>
    public static double GammaRayIndex(double grApi, double grCleanApi, double grShaleApi)
    {
        if (double.IsNaN(grApi)) return double.NaN;
        return System.Math.Clamp((grApi - grCleanApi) / (grShaleApi - grCleanApi), 0, 1);
    }

    /// <summary>Larionov (1969) for Tertiary (unconsolidated) rocks: Vsh = 0.083 (2^(3.7 IGR) − 1).</summary>
    public static double LarionovTertiary(double igr) => System.Math.Clamp(0.083 * (System.Math.Pow(2, 3.7 * igr) - 1), 0, 1);

    /// <summary>Larionov (1969) for older (consolidated) rocks: Vsh = 0.33 (2^(2 IGR) − 1).</summary>
    public static double LarionovOlder(double igr) => System.Math.Clamp(0.33 * (System.Math.Pow(2, 2 * igr) - 1), 0, 1);

    /// <summary>Clavier et al. (1971): Vsh = 1.7 − √(3.38 − (IGR + 0.7)²).</summary>
    public static double Clavier(double igr) => System.Math.Clamp(1.7 - System.Math.Sqrt(3.38 - (igr + 0.7) * (igr + 0.7)), 0, 1);

    /// <summary>Steiber (1970): Vsh = IGR / (3 − 2 IGR).</summary>
    public static double Steiber(double igr) => System.Math.Clamp(igr / (3 - 2 * igr), 0, 1);

    /// <summary>Vsh from gamma ray using the selected transform.</summary>
    public static double FromGammaRay(double grApi, double grCleanApi, double grShaleApi, VshMethod method = VshMethod.Linear)
    {
        double igr = GammaRayIndex(grApi, grCleanApi, grShaleApi);
        if (double.IsNaN(igr)) return double.NaN;
        return method switch
        {
            VshMethod.LarionovTertiary => LarionovTertiary(igr),
            VshMethod.LarionovOlder => LarionovOlder(igr),
            VshMethod.Clavier => Clavier(igr),
            VshMethod.Steiber => Steiber(igr),
            _ => igr,
        };
    }

    /// <summary>Vectorized Vsh curve.</summary>
    public static double[] FromGammaRay(ReadOnlySpan<double> grApi, double grCleanApi, double grShaleApi, VshMethod method = VshMethod.Linear)
    {
        var r = new double[grApi.Length];
        for (int i = 0; i < r.Length; i++) r[i] = FromGammaRay(grApi[i], grCleanApi, grShaleApi, method);
        return r;
    }
}

/// <summary>Porosity transforms (results as v/v fractions).</summary>
public static class Porosity
{
    /// <summary>Density porosity φD = (ρma − ρb)/(ρma − ρf). Defaults: sandstone 2.65, fresh mud filtrate 1.0 g/cc.</summary>
    public static double Density(double rhobGcc, double rhoMatrixGcc = 2.65, double rhoFluidGcc = 1.0) =>
        (rhoMatrixGcc - rhobGcc) / (rhoMatrixGcc - rhoFluidGcc);

    /// <summary>Shale-corrected neutron porosity: φN,corr = φN − Vsh·φN,sh.</summary>
    public static double Neutron(double nphiFrac, double vsh = 0, double nphiShaleFrac = 0) => nphiFrac - vsh * nphiShaleFrac;

    /// <summary>Wyllie time-average sonic porosity φS = (Δt − Δtma)/(Δtf − Δtma), optional compaction factor Cp.</summary>
    public static double SonicWyllie(double dtUsPerFt, double dtMatrixUsPerFt = 55.5, double dtFluidUsPerFt = 189, double compactionFactor = 1) =>
        (dtUsPerFt - dtMatrixUsPerFt) / (dtFluidUsPerFt - dtMatrixUsPerFt) / compactionFactor;

    /// <summary>
    /// Raymer-Hunt-Gardner (1980) sonic porosity solving 1/Δt = (1−φ)²/Δtma + φ/Δtf exactly for φ.
    /// </summary>
    public static double SonicRaymerHuntGardner(double dtUsPerFt, double dtMatrixUsPerFt = 55.5, double dtFluidUsPerFt = 189)
    {
        double a = 1 / dtMatrixUsPerFt, b = 1 / dtFluidUsPerFt, y = 1 / dtUsPerFt;
        double disc = (b - 2 * a) * (b - 2 * a) - 4 * a * (a - y);
        if (disc < 0) disc = 0;
        return ((2 * a - b) - System.Math.Sqrt(disc)) / (2 * a);
    }

    /// <summary>Raymer-Hunt-Gardner field approximation φ = C (Δt − Δtma)/Δt with C ≈ 0.625–0.7.</summary>
    public static double SonicRhgApprox(double dtUsPerFt, double dtMatrixUsPerFt = 55.5, double c = 0.625) =>
        c * (dtUsPerFt - dtMatrixUsPerFt) / dtUsPerFt;

    /// <summary>
    /// Neutron-density combination. Liquid-filled: arithmetic mean. Gas-bearing (φD − φN &gt; gasThreshold, the
    /// classic crossover): root-mean-square φ = √((φN² + φD²)/2) (Gaymard-Poupon gas correction).
    /// </summary>
    public static double NeutronDensity(double phiNeutron, double phiDensity, out bool gasFlag, double gasThreshold = 0.03)
    {
        gasFlag = phiDensity - phiNeutron > gasThreshold;
        if (double.IsNaN(phiNeutron)) return phiDensity;
        if (double.IsNaN(phiDensity)) return phiNeutron;
        return gasFlag ? System.Math.Sqrt((phiNeutron * phiNeutron + phiDensity * phiDensity) / 2) : (phiNeutron + phiDensity) / 2;
    }

    public static double NeutronDensity(double phiNeutron, double phiDensity, double gasThreshold = 0.03) =>
        NeutronDensity(phiNeutron, phiDensity, out _, gasThreshold);

    /// <summary>Effective porosity from total porosity: φe = φt − Vsh·φt,sh (clamped ≥ 0).</summary>
    public static double Effective(double phiTotal, double vsh, double phiShale = 0) => System.Math.Max(0, phiTotal - vsh * phiShale);
}

/// <summary>Water saturation model.</summary>
public enum SaturationModel { Archie, Simandoux, Indonesia, WaxmanSmits }

/// <summary>Water saturation equations. Inputs: resistivities in ohm·m, porosity/Vsh in v/v. Results clamped to [0, 1].</summary>
public static class Saturation
{
    /// <summary>Archie (1942): Sw = (a Rw / (φ^m Rt))^(1/n).</summary>
    public static double Archie(double rtOhmM, double phi, double rwOhmM, double a = 1, double m = 2, double n = 2)
    {
        if (!(phi > 0) || !(rtOhmM > 0)) return double.NaN;
        return Clamp(System.Math.Pow(a * rwOhmM / (System.Math.Pow(phi, m) * rtOhmM), 1 / n));
    }

    /// <summary>
    /// Simandoux (1963): 1/Rt = φ^m Sw^n /(a Rw) + Vsh Sw / Rsh. Closed form for n = 2, otherwise solved by bisection.
    /// </summary>
    public static double Simandoux(double rtOhmM, double phi, double vsh, double rwOhmM, double rshOhmM, double a = 1, double m = 2, double n = 2)
    {
        if (!(phi > 0) || !(rtOhmM > 0)) return double.NaN;
        double c = System.Math.Pow(phi, m) / (a * rwOhmM), d = vsh / rshOhmM, ct = 1 / rtOhmM;
        if (System.Math.Abs(n - 2) < 1e-12)
            return Clamp((-d + System.Math.Sqrt(d * d + 4 * c * ct)) / (2 * c));
        return Clamp(Bisect(sw => c * System.Math.Pow(sw, n) + d * sw - ct));
    }

    /// <summary>
    /// Indonesia equation (Poupon &amp; Leveaux, 1971), developed for fresh formation waters and high shale content in
    /// Indonesian basins: 1/√Rt = [Vsh^(1 − Vsh/2)/√Rsh + φ^(m/2)/√(a Rw)] · Sw^(n/2).
    /// </summary>
    public static double Indonesia(double rtOhmM, double phi, double vsh, double rwOhmM, double rshOhmM, double a = 1, double m = 2, double n = 2)
    {
        if (!(phi > 0) || !(rtOhmM > 0)) return double.NaN;
        vsh = System.Math.Clamp(vsh, 0, 1);
        double term = System.Math.Pow(vsh, 1 - vsh / 2) / System.Math.Sqrt(rshOhmM) + System.Math.Pow(phi, m / 2) / System.Math.Sqrt(a * rwOhmM);
        return Clamp(System.Math.Pow(1 / (System.Math.Sqrt(rtOhmM) * term), 2 / n));
    }

    /// <summary>
    /// Waxman-Smits (1968): 1/Rt = (φ^m* Sw^n / a)(1/Rw + B·Qv/Sw), solved by bisection.
    /// B in (S/m)/(meq/cc), Qv in meq/cc. Use <see cref="WaxmanSmitsB"/> to estimate B.
    /// </summary>
    public static double WaxmanSmits(double rtOhmM, double phi, double rwOhmM, double qvMeqPerCc, double b, double a = 1, double mStar = 2, double nStar = 2)
    {
        if (!(phi > 0) || !(rtOhmM > 0)) return double.NaN;
        double f = System.Math.Pow(phi, mStar) / a, ct = 1 / rtOhmM, cw = 1 / rwOhmM;
        return Clamp(Bisect(sw => f * System.Math.Pow(sw, nStar) * (cw + b * qvMeqPerCc / System.Math.Max(sw, 1e-12)) - ct));
    }

    /// <summary>Equivalent counter-ion conductance B at 25 °C (Waxman-Thomas): B = 4.6 (1 − 0.6 e^(−0.77/Rw)).</summary>
    public static double WaxmanSmitsB(double rwOhmM) => 4.6 * (1 - 0.6 * System.Math.Exp(-0.77 / rwOhmM));

    /// <summary>Bulk volume water BVW = φ·Sw.</summary>
    public static double BulkVolumeWater(double phi, double sw) => phi * sw;

    /// <summary>Evaluate the selected model.</summary>
    public static double Compute(SaturationModel model, double rt, double phi, double vsh, double rw, double rsh, double a = 1, double m = 2, double n = 2, double qv = 0, double b = 0) =>
        model switch
        {
            SaturationModel.Simandoux => Simandoux(rt, phi, vsh, rw, rsh, a, m, n),
            SaturationModel.Indonesia => Indonesia(rt, phi, vsh, rw, rsh, a, m, n),
            SaturationModel.WaxmanSmits => WaxmanSmits(rt, phi, rw, qv, b > 0 ? b : WaxmanSmitsB(rw), a, m, n),
            _ => Archie(rt, phi, rw, a, m, n),
        };

    private static double Clamp(double sw) => double.IsNaN(sw) ? sw : System.Math.Clamp(sw, 0, 1);

    // f is monotonically increasing in Sw on (0, 1]; return 1 if f(1) < 0 (Sw would exceed 1).
    private static double Bisect(Func<double, double> f)
    {
        double lo = 1e-9, hi = 1;
        if (f(hi) <= 0) return 1;
        if (f(lo) >= 0) return 0;
        for (int i = 0; i < 80; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (f(mid) > 0) hi = mid; else lo = mid;
        }
        return 0.5 * (lo + hi);
    }
}

/// <summary>Formation water resistivity (Rw) estimation and temperature correction.</summary>
public static class WaterResistivity
{
    /// <summary>Arps (1953) temperature correction in °F: R2 = R1 (T1 + 6.77)/(T2 + 6.77).</summary>
    public static double ArpsFahrenheit(double r1OhmM, double t1F, double t2F) => r1OhmM * (t1F + 6.77) / (t2F + 6.77);

    /// <summary>Arps temperature correction in °C: R2 = R1 (T1 + 21.5)/(T2 + 21.5).</summary>
    public static double ArpsCelsius(double r1OhmM, double t1C, double t2C) => r1OhmM * (t1C + 21.5) / (t2C + 21.5);

    /// <summary>Formation temperature from a linear geothermal gradient.</summary>
    public static double FormationTemperature(double surfaceTemp, double gradientPerUnitDepth, double depth) => surfaceTemp + gradientPerUnitDepth * depth;

    /// <summary>
    /// Equivalent water resistivity from the static SP: SSP = −K log10(Rmfe/Rwe), K = 61 + 0.133 T(°F).
    /// </summary>
    public static double RweFromSp(double sspMv, double rmfeOhmM, double temperatureF)
    {
        double k = 61 + 0.133 * temperatureF;
        return rmfeOhmM * System.Math.Pow(10, sspMv / k);
    }

    /// <summary>
    /// Rw from Rwe (Bateman &amp; Konen 1977 fit of chart SP-2), T in °F:
    /// Rw = (Rwe + 0.131·10^(1/log10(T/19.9) − 2)) / (−0.5 Rwe + 10^(0.0426/log10(T/50.8))).
    /// </summary>
    public static double RwFromRwe(double rweOhmM, double temperatureF)
    {
        double num = rweOhmM + 0.131 * System.Math.Pow(10, 1 / System.Math.Log10(temperatureF / 19.9) - 2);
        double den = -0.5 * rweOhmM + System.Math.Pow(10, 0.0426 / System.Math.Log10(temperatureF / 50.8));
        return num / den;
    }

    /// <summary>Rw from SP in one call (static SP, mud-filtrate Rmf at formation temperature, T in °F).</summary>
    public static double RwFromSp(double sspMv, double rmfOhmM, double temperatureF)
    {
        // Rmfe ≈ 0.85 Rmf for Rmf > 0.1 ohm·m (Schlumberger SP-2 convention)
        double rmfe = rmfOhmM > 0.1 ? 0.85 * rmfOhmM : rmfOhmM;
        return RwFromRwe(RweFromSp(sspMv, rmfe, temperatureF), temperatureF);
    }

    /// <summary>Apparent water resistivity Rwa = Rt φ^m / a.</summary>
    public static double Rwa(double rtOhmM, double phi, double a = 1, double m = 2) => rtOhmM * System.Math.Pow(phi, m) / a;

    /// <summary>Rwa curve; the minimum (or a low percentile) in clean water zones approximates Rw.</summary>
    public static double[] RwaCurve(ReadOnlySpan<double> rt, ReadOnlySpan<double> phi, double a = 1, double m = 2)
    {
        var r = new double[rt.Length];
        for (int i = 0; i < r.Length; i++) r[i] = Rwa(rt[i], phi[i], a, m);
        return r;
    }

    /// <summary>Estimate Rw as a low percentile of Rwa over valid (clean, porous) samples.</summary>
    public static double EstimateRwFromRwa(ReadOnlySpan<double> rwa, double percentile = 5)
    {
        var valid = new List<double>(rwa.Length);
        foreach (var v in rwa) if (double.IsFinite(v) && v > 0) valid.Add(v);
        return valid.Count == 0 ? double.NaN : OilGas.Numerics.Stats.Percentile(valid.ToArray(), percentile);
    }
}

/// <summary>Permeability transforms from porosity and irreducible water saturation (fractions) → mD.</summary>
public static class Permeability
{
    /// <summary>Timur (1968): k = 0.136 φ^4.4 / Swi² (φ, Swi in %) ≡ 8581 φ^4.4 / Swi² with fractions.</summary>
    public static double Timur(double phi, double swi) =>
        swi > 0 ? 0.136 * System.Math.Pow(100 * phi, 4.4) / System.Math.Pow(100 * swi, 2) : double.NaN;

    /// <summary>Wyllie-Rose (1950) with Morris-Biggs constants: k = (C φ³/Swi)², C = 250 (oil) or 79 (dry gas).</summary>
    public static double WyllieRose(double phi, double swi, bool gas = false) =>
        swi > 0 ? System.Math.Pow((gas ? 79 : 250) * phi * phi * phi / swi, 2) : double.NaN;

    /// <summary>Coates (1981) free-fluid model: k = (100 φ² (1 − Swi)/Swi)².</summary>
    public static double Coates(double phi, double swi) =>
        swi > 0 ? System.Math.Pow(100 * phi * phi * (1 - swi) / swi, 2) : double.NaN;
}
