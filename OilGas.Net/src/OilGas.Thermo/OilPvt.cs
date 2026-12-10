namespace OilGas.Thermo;

/// <summary>
/// Black-oil correlations for crude oil (field units: psia, °F, scf/STB, rb/STB, cP).
/// </summary>
public static class OilPvt
{
    /// <summary>Oil specific gravity (water = 1) from API gravity: γo = 141.5/(API + 131.5).</summary>
    public static double SpecificGravityFromApi(double apiGravity) => 141.5 / (apiGravity + 131.5);

    /// <summary>API gravity from oil specific gravity.</summary>
    public static double ApiFromSpecificGravity(double specificGravity) => 141.5 / specificGravity - 131.5;

    // ---------------- Standing (1947) ----------------

    /// <summary>Standing (1947) bubble-point pressure: Pb = 18.2[(Rs/γg)^0.83·10^(0.00091T − 0.0125API) − 1.4].</summary>
    public static double StandingBubblePoint(double solutionGorScfStb, double gasSpecificGravity, double apiGravity, double temperatureF)
    {
        double a = 0.00091 * temperatureF - 0.0125 * apiGravity;
        return 18.2 * (Math.Pow(solutionGorScfStb / gasSpecificGravity, 0.83) * Math.Pow(10, a) - 1.4);
    }

    /// <summary>Standing (1947) solution GOR: Rs = γg[(p/18.2 + 1.4)·10^(0.0125API − 0.00091T)]^1.2048.</summary>
    public static double StandingSolutionGor(double pressurePsia, double gasSpecificGravity, double apiGravity, double temperatureF)
    {
        double x = 0.0125 * apiGravity - 0.00091 * temperatureF;
        return gasSpecificGravity * Math.Pow((pressurePsia / 18.2 + 1.4) * Math.Pow(10, x), 1.2048);
    }

    /// <summary>Standing (1947) saturated oil FVF: Bo = 0.9759 + 0.00012[Rs(γg/γo)^0.5 + 1.25T]^1.2.</summary>
    public static double StandingOilFvf(double solutionGorScfStb, double gasSpecificGravity, double oilSpecificGravity, double temperatureF) =>
        0.9759 + 0.00012 * Math.Pow(solutionGorScfStb * Math.Sqrt(gasSpecificGravity / oilSpecificGravity) + 1.25 * temperatureF, 1.2);

    // ---------------- Vasquez-Beggs (1980) ----------------

    /// <summary>
    /// Vasquez-Beggs gas gravity normalized to a 100 psig separator: γgs = γg[1 + 5.912e-5·API·Tsep·log10(psep/114.7)].
    /// </summary>
    public static double VasquezBeggsCorrectedGasGravity(double gasSpecificGravity, double apiGravity,
        double separatorPressurePsia = 114.7, double separatorTemperatureF = 60) =>
        gasSpecificGravity * (1 + 5.912e-5 * apiGravity * separatorTemperatureF * Math.Log10(separatorPressurePsia / 114.7));

    private static (double c1, double c2, double c3) VbRsCoef(double api) =>
        api <= 30 ? (0.0362, 1.0937, 25.7240) : (0.0178, 1.1870, 23.9310);

    /// <summary>Vasquez-Beggs (1980) solution GOR: Rs = C1·γgs·p^C2·exp[C3·API/(T+460)].</summary>
    /// <param name="pressurePsia">Pressure, psia.</param>
    /// <param name="correctedGasGravity">Separator-corrected gas gravity γgs (see <see cref="VasquezBeggsCorrectedGasGravity"/>).</param>
    /// <param name="apiGravity">Oil API gravity.</param>
    /// <param name="temperatureF">Temperature, °F.</param>
    public static double VasquezBeggsSolutionGor(double pressurePsia, double correctedGasGravity, double apiGravity, double temperatureF)
    {
        var (c1, c2, c3) = VbRsCoef(apiGravity);
        return c1 * correctedGasGravity * Math.Pow(pressurePsia, c2) * Math.Exp(c3 * apiGravity / (temperatureF + 460));
    }

    /// <summary>Vasquez-Beggs (1980) bubble-point pressure (inverse of the Rs correlation).</summary>
    public static double VasquezBeggsBubblePoint(double solutionGorScfStb, double correctedGasGravity, double apiGravity, double temperatureF)
    {
        var (c1, c2, c3) = VbRsCoef(apiGravity);
        return Math.Pow(solutionGorScfStb / (c1 * correctedGasGravity * Math.Exp(c3 * apiGravity / (temperatureF + 460))), 1.0 / c2);
    }

    /// <summary>Vasquez-Beggs (1980) saturated oil FVF: Bo = 1 + C1·Rs + (T − 60)(API/γgs)(C2 + C3·Rs).</summary>
    public static double VasquezBeggsOilFvf(double solutionGorScfStb, double correctedGasGravity, double apiGravity, double temperatureF)
    {
        var (c1, c2, c3) = apiGravity <= 30 ? (4.677e-4, 1.751e-5, -1.811e-8) : (4.670e-4, 1.100e-5, 1.337e-9);
        return 1 + c1 * solutionGorScfStb + (temperatureF - 60) * (apiGravity / correctedGasGravity) * (c2 + c3 * solutionGorScfStb);
    }

    /// <summary>
    /// Vasquez-Beggs (1980) undersaturated isothermal oil compressibility, 1/psi:
    /// co = (−1433 + 5Rsb + 17.2T − 1180γgs + 12.61API)/(1e5·p).
    /// </summary>
    public static double VasquezBeggsCompressibility(double pressurePsia, double solutionGorScfStb, double temperatureF,
        double correctedGasGravity, double apiGravity) =>
        (-1433 + 5 * solutionGorScfStb + 17.2 * temperatureF - 1180 * correctedGasGravity + 12.61 * apiGravity) / (1e5 * pressurePsia);

    /// <summary>
    /// Undersaturated oil FVF from the integrated Vasquez-Beggs compressibility: Bo = Bob·exp[A·ln(pb/p)],
    /// A = 1e-5(−1433 + 5Rsb + 17.2T − 1180γgs + 12.61API).
    /// </summary>
    public static double UndersaturatedOilFvf(double bubblePointFvf, double pressurePsia, double bubblePointPsia,
        double solutionGorScfStb, double temperatureF, double correctedGasGravity, double apiGravity)
    {
        double a = 1e-5 * (-1433 + 5 * solutionGorScfStb + 17.2 * temperatureF - 1180 * correctedGasGravity + 12.61 * apiGravity);
        return bubblePointFvf * Math.Exp(a * Math.Log(bubblePointPsia / pressurePsia));
    }

    // ---------------- Glaso (1980) ----------------

    /// <summary>
    /// Glasø (1980) bubble-point pressure: Pb* = (Rs/γg)^0.816·T^0.172/API^0.989;
    /// log Pb = 1.7669 + 1.7447·log Pb* − 0.30218·(log Pb*)².
    /// </summary>
    public static double GlasoBubblePoint(double solutionGorScfStb, double gasSpecificGravity, double apiGravity, double temperatureF)
    {
        double pbStar = Math.Pow(solutionGorScfStb / gasSpecificGravity, 0.816) * Math.Pow(temperatureF, 0.172) / Math.Pow(apiGravity, 0.989);
        double l = Math.Log10(pbStar);
        return Math.Pow(10, 1.7669 + 1.7447 * l - 0.30218 * l * l);
    }

    // ---------------- Viscosity ----------------

    /// <summary>
    /// Beggs-Robinson (1975) dead-oil viscosity, cP: μod = 10^X − 1, X = 10^(3.0324 − 0.02023·API)·T^−1.163.
    /// </summary>
    public static double BeggsRobinsonDeadOilViscosity(double apiGravity, double temperatureF)
    {
        double x = Math.Pow(10, 3.0324 - 0.02023 * apiGravity) * Math.Pow(temperatureF, -1.163);
        return Math.Pow(10, x) - 1;
    }

    /// <summary>
    /// Beggs-Robinson (1975) saturated (live) oil viscosity, cP: μob = A·μod^B, A = 10.715(Rs+100)^−0.515, B = 5.44(Rs+150)^−0.338.
    /// </summary>
    public static double BeggsRobinsonLiveOilViscosity(double deadOilViscosityCp, double solutionGorScfStb)
    {
        double a = 10.715 * Math.Pow(solutionGorScfStb + 100, -0.515);
        double b = 5.44 * Math.Pow(solutionGorScfStb + 150, -0.338);
        return a * Math.Pow(deadOilViscosityCp, b);
    }

    /// <summary>
    /// Vasquez-Beggs (1980) undersaturated oil viscosity, cP: μo = μob(p/pb)^m, m = 2.6·p^1.187·exp(−11.513 − 8.98e-5·p).
    /// </summary>
    public static double VasquezBeggsUndersaturatedViscosity(double bubblePointViscosityCp, double pressurePsia, double bubblePointPsia)
    {
        double m = 2.6 * Math.Pow(pressurePsia, 1.187) * Math.Exp(-11.513 - 8.98e-5 * pressurePsia);
        return bubblePointViscosityCp * Math.Pow(pressurePsia / bubblePointPsia, m);
    }

    // ---------------- Density / surface tension ----------------

    /// <summary>Live oil density by material balance: ρo = (62.428·γo + 0.0136·Rs·γg)/Bo, lbm/ft³.</summary>
    public static double Density(double oilSpecificGravity, double solutionGorScfStb, double gasSpecificGravity, double oilFvfRbStb) =>
        (62.428 * oilSpecificGravity + 0.0136 * solutionGorScfStb * gasSpecificGravity) / oilFvfRbStb;

    /// <summary>
    /// Baker-Swerdloff (1956) gas-oil interfacial tension, dyn/cm: dead-oil value interpolated between 68 °F and 100 °F lines
    /// (39 − 0.2571·API and 37.5 − 0.2571·API), corrected for dissolved gas by (1 − 0.024·p^0.45). Minimum 1 dyn/cm.
    /// </summary>
    public static double SurfaceTension(double apiGravity, double temperatureF, double pressurePsia)
    {
        double s68 = 39 - 0.2571 * apiGravity, s100 = 37.5 - 0.2571 * apiGravity;
        double sod = temperatureF <= 68 ? s68 : temperatureF >= 100 ? s100 : s68 + (temperatureF - 68) * (s100 - s68) / 32;
        return Math.Max(1.0, sod * Math.Max(0.0, 1 - 0.024 * Math.Pow(pressurePsia, 0.45)));
    }
}
