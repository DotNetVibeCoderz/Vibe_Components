namespace OilGas.Reservoir;

/// <summary>Lithology for EOR screening.</summary>
public enum Lithology
{
    /// <summary>Sandstone.</summary>
    Sandstone,
    /// <summary>Carbonate.</summary>
    Carbonate,
}

/// <summary>Reservoir properties used for EOR screening (field units).</summary>
public sealed record EorReservoirProperties(double OilGravityApi, double OilViscosityCp, double OilSaturationFraction, Lithology Lithology,
    double NetThicknessFt, double PermeabilityMd, double DepthFt, double TemperatureF);

/// <summary>Screening criteria for one EOR method (null bound = not critical).</summary>
public sealed record EorCriteria(string Method, string Category, double? MinApi, double? MaxApi, double? MaxViscosityCp, double? MinViscosityCp,
    double? MinOilSaturation, bool SandstonePreferred, double? MinThicknessFt, double? MinPermeabilityMd, double? MinDepthFt, double? MaxDepthFt,
    double? MinTemperatureF, double? MaxTemperatureF);

/// <summary>Screening outcome for one method.</summary>
public sealed record EorCandidate(string Method, string Category, int CriteriaPassed, int CriteriaChecked, double Score, IReadOnlyList<string> Failures)
{
    /// <summary>True when all criteria pass.</summary>
    public bool IsCandidate => Failures.Count == 0;
}

/// <summary>
/// EOR screening using the Taber, Martin &amp; Seright (1997, SPE 35385) criteria table.
/// </summary>
public static class EorScreening
{
    /// <summary>The Taber et al. (1997) criteria table.</summary>
    public static IReadOnlyList<EorCriteria> TaberCriteria { get; } =
    [
        new("Nitrogen & flue gas", "Gas injection", 35, null, 0.4, null, 0.40, false, null, null, 6000, null, null, null),
        new("Hydrocarbon miscible", "Gas injection", 23, null, 3, null, 0.30, false, null, null, 4000, null, null, null),
        new("CO2 miscible", "Gas injection", 22, null, 10, null, 0.20, false, null, null, 2500, null, null, null),
        new("Immiscible gases", "Gas injection", 12, null, 600, null, 0.35, false, null, null, 1800, null, null, null),
        new("Micellar/polymer, ASP & alkaline (surfactant)", "Chemical", 20, null, 35, null, 0.35, true, null, 10, null, 9000, null, 200),
        new("Polymer flooding", "Chemical", 15, null, 150, 10, 0.50, true, null, 10, null, 9000, null, 200),
        new("In-situ combustion", "Thermal", 10, null, 5000, null, 0.50, false, 10, 50, null, 11500, 100, null),
        new("Steam flooding", "Thermal", 8, null, 200000, null, 0.40, false, 20, 200, null, 4500, null, null),
    ];

    /// <summary>Screen a reservoir; candidates sorted by score (fraction of criteria passed), full matches first.</summary>
    public static IReadOnlyList<EorCandidate> Screen(EorReservoirProperties r, IEnumerable<EorCriteria>? criteria = null)
    {
        var list = new List<EorCandidate>();
        foreach (var c in criteria ?? TaberCriteria)
        {
            var fails = new List<string>();
            int checkedN = 0;
            void Check(bool applies, bool ok, string msg) { if (!applies) return; checkedN++; if (!ok) fails.Add(msg); }
            Check(c.MinApi.HasValue, r.OilGravityApi >= (c.MinApi ?? 0), $"API {r.OilGravityApi:0.#} < {c.MinApi}");
            Check(c.MaxApi.HasValue, r.OilGravityApi <= (c.MaxApi ?? 0), $"API {r.OilGravityApi:0.#} > {c.MaxApi}");
            Check(c.MaxViscosityCp.HasValue, r.OilViscosityCp <= (c.MaxViscosityCp ?? 0), $"Viscosity {r.OilViscosityCp:0.##} cP > {c.MaxViscosityCp}");
            Check(c.MinViscosityCp.HasValue, r.OilViscosityCp >= (c.MinViscosityCp ?? 0), $"Viscosity {r.OilViscosityCp:0.##} cP < {c.MinViscosityCp}");
            Check(c.MinOilSaturation.HasValue, r.OilSaturationFraction >= (c.MinOilSaturation ?? 0), $"So {r.OilSaturationFraction:P0} < {c.MinOilSaturation:P0}");
            Check(c.SandstonePreferred, r.Lithology == Lithology.Sandstone, "Sandstone preferred");
            Check(c.MinThicknessFt.HasValue, r.NetThicknessFt >= (c.MinThicknessFt ?? 0), $"Net thickness {r.NetThicknessFt:0} ft < {c.MinThicknessFt}");
            Check(c.MinPermeabilityMd.HasValue, r.PermeabilityMd >= (c.MinPermeabilityMd ?? 0), $"Permeability {r.PermeabilityMd:0} mD < {c.MinPermeabilityMd}");
            Check(c.MinDepthFt.HasValue, r.DepthFt >= (c.MinDepthFt ?? 0), $"Depth {r.DepthFt:0} ft < {c.MinDepthFt}");
            Check(c.MaxDepthFt.HasValue, r.DepthFt <= (c.MaxDepthFt ?? 0), $"Depth {r.DepthFt:0} ft > {c.MaxDepthFt}");
            Check(c.MinTemperatureF.HasValue, r.TemperatureF >= (c.MinTemperatureF ?? 0), $"Temperature {r.TemperatureF:0} °F < {c.MinTemperatureF}");
            Check(c.MaxTemperatureF.HasValue, r.TemperatureF <= (c.MaxTemperatureF ?? 0), $"Temperature {r.TemperatureF:0} °F > {c.MaxTemperatureF}");
            list.Add(new EorCandidate(c.Method, c.Category, checkedN - fails.Count, checkedN, checkedN == 0 ? 1 : (double)(checkedN - fails.Count) / checkedN, fails));
        }
        list.Sort((a, b) => b.Score.CompareTo(a.Score));
        return list;
    }
}

/// <summary>Steam injection heat calculations (field units).</summary>
public static class Steam
{
    /// <summary>Saturation temperature, °F ≈ 115.1·p^0.225 (p psia, Farouq Ali).</summary>
    public static double SaturationTemperatureF(double pressurePsia) => 115.1 * Math.Pow(pressurePsia, 0.225);

    /// <summary>Latent heat of vaporization, Btu/lb ≈ 94·(705 − Ts)^0.38 (Farouq Ali).</summary>
    public static double LatentHeatBtuPerLb(double saturationTemperatureF) => 94 * Math.Pow(Math.Max(705 - saturationTemperatureF, 0), 0.38);

    /// <summary>Heat injection rate, Btu/hr, for a cold-water-equivalent steam rate (bbl/d), quality and temperatures.</summary>
    public static double HeatInjectionRateBtuPerHr(double steamRateCweBblPerDay, double quality, double steamPressurePsia, double reservoirTemperatureF)
    {
        double ts = SaturationTemperatureF(steamPressurePsia);
        double massLbPerHr = steamRateCweBblPerDay * 350.0 / 24.0;
        return massLbPerHr * (1.0 * (ts - reservoirTemperatureF) + quality * LatentHeatBtuPerLb(ts));
    }
}

/// <summary>Marx-Langenheim thermal model inputs.</summary>
/// <param name="HeatInjectionRateBtuPerHr">Heat injection rate Q, Btu/hr.</param>
/// <param name="ThicknessFt">Reservoir thickness h, ft.</param>
/// <param name="ReservoirHeatCapacityBtuPerFt3F">Volumetric heat capacity of the steam zone M_R, Btu/ft³·°F (≈ 35).</param>
/// <param name="CapRockConductivityBtuPerHrFtF">Cap/base rock thermal conductivity λ, Btu/hr·ft·°F (≈ 1.4).</param>
/// <param name="CapRockDiffusivityFt2PerHr">Cap/base rock thermal diffusivity α, ft²/hr (≈ 0.04).</param>
/// <param name="TemperatureRiseF">Steam temperature minus initial reservoir temperature ΔT, °F.</param>
/// <param name="Porosity">Porosity (for displaced oil).</param>
/// <param name="OilSaturationChange">So,initial − So,residual in the steam zone.</param>
public sealed record MarxLangenheimInput(double HeatInjectionRateBtuPerHr, double ThicknessFt, double ReservoirHeatCapacityBtuPerFt3F,
    double CapRockConductivityBtuPerHrFtF, double CapRockDiffusivityFt2PerHr, double TemperatureRiseF, double Porosity, double OilSaturationChange);

/// <summary>Marx-Langenheim result arrays vs time.</summary>
public sealed record ThermalResult(double[] TimeDays, double[] HeatedAreaAcres, double[] ThermalEfficiency, double[] OilDisplacedStb,
    double[] OilRateStbPerDay, double[] FrontPositionFt);

/// <summary>
/// Marx &amp; Langenheim (1959) steam-zone growth with conductive heat loss to cap and base rock:
/// A(t) = Q·M_R·h·α/(4·λ²·ΔT)·G(tD), G(tD) = e^tD·erfc(√tD) + 2√(tD/π) − 1, tD = 4λ²t/(M_R²h²α).
/// Displaced oil via Myhill-Stegemeier: Np = φ·ΔSo·h·A. A 1D steam front position is A/W for a linear channel of width W.
/// </summary>
public static class MarxLangenheim
{
    /// <summary>Marx-Langenheim function G(tD) (with asymptotic expansion for large tD).</summary>
    public static double G(double tD)
    {
        if (tD <= 0) return 0;
        return ScaledErfc(Math.Sqrt(tD)) + 2 * Math.Sqrt(tD / Math.PI) - 1;
    }

    /// <summary>Scaled complementary error function e^(x²)·erfc(x) for x ≥ 0, evaluated without overflow.</summary>
    public static double ScaledErfc(double x)
    {
        double z = Math.Abs(x), t = 1 / (1 + 0.5 * z);
        double r = t * Math.Exp(-1.26551223 + t * (1.00002368 + t * (0.37409196 + t * (0.09678418 + t * (-0.18628806 + t * (0.27886807 +
                   t * (-1.13520398 + t * (1.48851587 + t * (-0.82215223 + t * 0.17087277)))))))));
        return x >= 0 ? r : 2 * Math.Exp(x * x) - r;
    }

    /// <summary>Complementary error function (Numerical Recipes erfcc, |ε| &lt; 1.2e-7).</summary>
    public static double Erfc(double x)
    {
        double z = Math.Abs(x), t = 1 / (1 + 0.5 * z);
        double r = t * Math.Exp(-z * z - 1.26551223 + t * (1.00002368 + t * (0.37409196 + t * (0.09678418 + t * (-0.18628806 + t * (0.27886807 +
                   t * (-1.13520398 + t * (1.48851587 + t * (-0.82215223 + t * 0.17087277)))))))));
        return x >= 0 ? r : 2 - r;
    }

    /// <summary>Compute heated area, efficiency, displaced oil and front position at the given times (days).</summary>
    /// <param name="input">Model input.</param>
    /// <param name="timeDays">Output times.</param>
    /// <param name="channelWidthFt">Width for the 1D (linear) front position.</param>
    public static ThermalResult Compute(MarxLangenheimInput input, ReadOnlySpan<double> timeDays, double channelWidthFt = 330)
    {
        int n = timeDays.Length;
        var area = new double[n]; var eff = new double[n]; var np = new double[n]; var qo = new double[n]; var x = new double[n];
        double mr = input.ReservoirHeatCapacityBtuPerFt3F, h = input.ThicknessFt, lam = input.CapRockConductivityBtuPerHrFtF, al = input.CapRockDiffusivityFt2PerHr;
        double coef = input.HeatInjectionRateBtuPerHr * mr * h * al / (4 * lam * lam * input.TemperatureRiseF);
        for (int i = 0; i < n; i++)
        {
            double tHr = timeDays[i] * 24;
            double tD = 4 * lam * lam * tHr / (mr * mr * h * h * al);
            double aFt2 = coef * G(tD);
            area[i] = aFt2 / 43560.0;
            eff[i] = tD > 0 ? G(tD) / tD : 1;
            np[i] = input.Porosity * input.OilSaturationChange * h * aFt2 / 5.614583;
            // dA/dt = Q/(M_R h ΔT)·e^tD·erfc(√tD)
            double ex = ScaledErfc(Math.Sqrt(tD));
            double dAdtFt2PerHr = input.HeatInjectionRateBtuPerHr / (mr * h * input.TemperatureRiseF) * ex;
            qo[i] = input.Porosity * input.OilSaturationChange * h * dAdtFt2PerHr * 24 / 5.614583;
            x[i] = aFt2 / channelWidthFt;
        }
        return new ThermalResult(timeDays.ToArray(), area, eff, np, qo, x);
    }
}
