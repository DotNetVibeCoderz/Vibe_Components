using OilGas.Numerics;
using OilGas.Thermo;

namespace OilGas.FlowAssurance;

/// <summary>A point on the wax precipitation curve.</summary>
/// <param name="TemperatureF">Temperature, °F.</param>
/// <param name="SolidMoleFraction">Moles of solid wax per mole of oil.</param>
/// <param name="SolidWeightFraction">Mass of solid wax per mass of oil.</param>
public readonly record struct WaxPoint(double TemperatureF, double SolidMoleFraction, double SolidWeightFraction);

/// <summary>Inputs for the molecular-diffusion wax deposition model.</summary>
/// <param name="BulkTemperatureF">Bulk oil temperature, °F.</param>
/// <param name="WallTemperatureF">Inner pipe-wall temperature, °F.</param>
/// <param name="InnerDiameterIn">Pipe inner diameter, in.</param>
/// <param name="OilViscosityCp">Oil viscosity near the wall, cP.</param>
/// <param name="OilDensityLbmFt3">Oil density, lbm/ft³.</param>
/// <param name="OilConductivityBtuHrFtF">Oil thermal conductivity, Btu/(hr·ft·°F) (~0.075).</param>
/// <param name="InsideFilmBtuHrFt2F">Inside film coefficient hi, Btu/(hr·ft²·°F).</param>
/// <param name="SolubilitySlopeWtFracPerF">Wax solubility slope dC/dT at the wall, mass fraction per °F (from the precipitation curve).</param>
/// <param name="WaxMolarVolumeCm3Mol">Molar volume of the diffusing paraffin, cm³/mol (~430 for C25–C30).</param>
/// <param name="DepositPorosity">Oil fraction trapped in the deposit (0.4–0.9).</param>
/// <param name="WaxDensityLbmFt3">Solid wax density, lbm/ft³ (~56).</param>
public sealed record WaxDepositionInput(double BulkTemperatureF, double WallTemperatureF, double InnerDiameterIn, double OilViscosityCp,
    double OilDensityLbmFt3, double OilConductivityBtuHrFtF, double InsideFilmBtuHrFt2F, double SolubilitySlopeWtFracPerF,
    double WaxMolarVolumeCm3Mol = 430, double DepositPorosity = 0.6, double WaxDensityLbmFt3 = 56.2);

/// <summary>Wax deposition result.</summary>
/// <param name="DiffusionCoefficientCm2S">Hayduk-Minhas molecular diffusivity, cm²/s.</param>
/// <param name="WallTemperatureGradientFPerFt">Radial temperature gradient at the wall, °F/ft.</param>
/// <param name="MassFluxLbmFt2Day">Wax mass flux to the wall, lbm/(ft²·d).</param>
/// <param name="DepositMassPerLengthLbmFtDay">Deposit mass per pipe length, lbm/(ft·d).</param>
/// <param name="ThicknessGrowthInPerDay">Deposit thickness growth (including trapped oil), in/d.</param>
/// <param name="ThicknessGrowthMmPerYear">Deposit thickness growth, mm/yr.</param>
public sealed record WaxDepositionResult(double DiffusionCoefficientCm2S, double WallTemperatureGradientFPerFt, double MassFluxLbmFt2Day,
    double DepositMassPerLengthLbmFtDay, double ThicknessGrowthInPerDay, double ThicknessGrowthMmPerYear);

/// <summary>
/// Paraffin wax thermodynamics (ideal solid-solution form of Won 1986) and molecular-diffusion deposition (Burger et al. 1981 with
/// Hayduk-Minhas 1982 diffusivity).
/// </summary>
public static class Wax
{
    private const double RCal = 1.98721; // cal/(mol·K)

    /// <summary>Molar mass of the n-paraffin CnH2n+2, g/mol.</summary>
    public static double NParaffinMolarMass(int carbonNumber) => 14.027 * carbonNumber + 2.016;

    /// <summary>Won (1986) melting temperature, K: Tf = 374.5 + 0.02617·M − 20172/M.</summary>
    public static double MeltingPointK(double molarMass) => 374.5 + 0.02617 * molarMass - 20172.0 / molarMass;

    /// <summary>Won (1986) heat of fusion, cal/mol: ΔHf = 0.1426·M·Tf.</summary>
    public static double HeatOfFusionCalMol(double molarMass) => 0.1426 * molarMass * MeltingPointK(molarMass);

    /// <summary>Solid-liquid K-value Ki = xS/xL = exp[(ΔHf/R)(1/T − 1/Tf)] (ideal solid and liquid solutions).</summary>
    public static double SolidLiquidK(double molarMass, double temperatureK) =>
        Math.Exp(HeatOfFusionCalMol(molarMass) / RCal * (1 / temperatureK - 1 / MeltingPointK(molarMass)));

    /// <summary>
    /// Wax appearance temperature (°F): highest T satisfying Σ zi·Ki(T) = 1 over the wax-forming n-paraffins.
    /// Returns NaN if no wax forms above −100 °F.
    /// </summary>
    /// <param name="paraffinMolarMasses">Molar masses of the wax-forming n-paraffins.</param>
    /// <param name="paraffinMoleFractions">Their mole fractions in the whole oil (non-wax components make up the rest).</param>
    public static double AppearanceTemperatureF(ReadOnlySpan<double> paraffinMolarMasses, ReadOnlySpan<double> paraffinMoleFractions)
    {
        var mm = paraffinMolarMasses.ToArray(); var z = paraffinMoleFractions.ToArray();
        double F(double tK)
        {
            double s = -1;
            for (int i = 0; i < mm.Length; i++) s += z[i] * SolidLiquidK(mm[i], tK);
            return s;
        }
        double hi = 0;
        foreach (var m in mm) hi = Math.Max(hi, MeltingPointK(m));
        hi += 1;
        double lo = (-100 - 32) / 1.8 + 273.15;
        if (F(lo) < 0) return double.NaN;
        double tk = Roots.Brent(F, lo, hi, 1e-9);
        return (tk - 273.15) * 1.8 + 32;
    }

    /// <summary>
    /// Solid wax precipitated at a temperature by a solid-liquid Rachford-Rice split (non-wax components never solidify).
    /// </summary>
    public static WaxPoint Precipitation(ReadOnlySpan<double> paraffinMolarMasses, ReadOnlySpan<double> paraffinMoleFractions,
        double temperatureF, double oilMolarMass = 200)
    {
        int n = paraffinMolarMasses.Length;
        double zRest = 1;
        for (int i = 0; i < n; i++) zRest -= paraffinMoleFractions[i];
        var z = new double[n + 1]; var k = new double[n + 1];
        double tk = (temperatureF - 32) / 1.8 + 273.15;
        for (int i = 0; i < n; i++) { z[i] = paraffinMoleFractions[i]; k[i] = SolidLiquidK(paraffinMolarMasses[i], tk); }
        z[n] = Math.Max(zRest, 0); k[n] = 0;
        double s = RachfordRice.Solve(z, k);
        if (s <= 0) return new WaxPoint(temperatureF, 0, 0);
        double massSolid = 0;
        for (int i = 0; i < n; i++)
        {
            double xl = z[i] / (1 + s * (k[i] - 1));
            massSolid += s * k[i] * xl * paraffinMolarMasses[i];
        }
        return new WaxPoint(temperatureF, s, massSolid / oilMolarMass);
    }

    /// <summary>Wax precipitation curve from <paramref name="maxTemperatureF"/> down to <paramref name="minTemperatureF"/>.</summary>
    public static WaxPoint[] PrecipitationCurve(ReadOnlySpan<double> paraffinMolarMasses, ReadOnlySpan<double> paraffinMoleFractions,
        double minTemperatureF, double maxTemperatureF, int points = 20, double oilMolarMass = 200)
    {
        var res = new WaxPoint[points];
        for (int i = 0; i < points; i++)
        {
            double t = maxTemperatureF - (maxTemperatureF - minTemperatureF) * i / (points - 1);
            res[i] = Precipitation(paraffinMolarMasses, paraffinMoleFractions, t, oilMolarMass);
        }
        return res;
    }

    /// <summary>Hayduk-Minhas (1982) paraffin-solution diffusivity, cm²/s: D = 13.3e-8·T^1.47·μ^(10.2/V − 0.791)/V^0.71 (T in K, μ cP, V cm³/mol).</summary>
    public static double HaydukMinhasDiffusivityCm2S(double temperatureK, double viscosityCp, double molarVolumeCm3Mol) =>
        13.3e-8 * Math.Pow(temperatureK, 1.47) * Math.Pow(viscosityCp, 10.2 / molarVolumeCm3Mol - 0.791) / Math.Pow(molarVolumeCm3Mol, 0.71);

    /// <summary>
    /// Molecular-diffusion wax deposition (Burger, Perkins &amp; Striegler 1981): dm/dt = ρoil·D·(dC/dT)·(dT/dr), with
    /// dT/dr at the wall = hi(Tb − Tw)/k_oil. Returns zero when the wall is warmer than the bulk.
    /// </summary>
    public static WaxDepositionResult DepositionRate(WaxDepositionInput input)
    {
        double twK = (input.WallTemperatureF - 32) / 1.8 + 273.15;
        double dCm2S = HaydukMinhasDiffusivityCm2S(twK, input.OilViscosityCp, input.WaxMolarVolumeCm3Mol);
        double dtdr = Math.Max(0, input.InsideFilmBtuHrFt2F * (input.BulkTemperatureF - input.WallTemperatureF) / input.OilConductivityBtuHrFtF); // °F/ft
        double dFt2Day = dCm2S * 1.07639e-3 * 86400; // cm²/s → ft²/d
        double dcdt = Math.Abs(input.SolubilitySlopeWtFracPerF) * input.OilDensityLbmFt3; // lbm/ft³ per °F
        double flux = dFt2Day * dcdt * dtdr; // lbm/(ft²·d)
        double perLen = flux * Math.PI * input.InnerDiameterIn / 12.0;
        double thickFtDay = flux / (input.WaxDensityLbmFt3 * (1 - input.DepositPorosity));
        double inDay = thickFtDay * 12;
        return new WaxDepositionResult(dCm2S, dtdr, flux, perLen, inDay, inDay * 25.4 * 365.25);
    }
}
