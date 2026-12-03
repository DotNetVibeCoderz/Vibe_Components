namespace CivilEngineering.Hydrology.Rainfall;

/// <summary>
/// Time of concentration formulas. Inputs in SI (lengths in metres, slopes in m/m, areas in km²);
/// results in <b>minutes</b>.
/// </summary>
public static class TimeOfConcentration
{
    /// <summary>
    /// Kirpich (1940): t_c = 0.0195·L^0.77·S^−0.385 minutes, L = main channel length (m), S = average slope (m/m).
    /// Equivalent to the Indonesian form t_c = (0.87·L²/(1000·S))^0.385 hours with L in km (SNI 2415:2016).
    /// </summary>
    public static double Kirpich(double lengthM, double slope)
    {
        Check(lengthM, slope);
        return 0.0195 * Math.Pow(lengthM, 0.77) * Math.Pow(slope, -0.385);
    }

    /// <summary>
    /// Kerby (1959) overland flow time t = 1.44·(L·N/√S)^0.467 minutes (SI form), L overland length (m, ≤ ~365 m),
    /// N retardance (0.02 smooth pavement … 0.80 dense forest).
    /// </summary>
    public static double Kerby(double lengthM, double slope, double retardance)
    {
        Check(lengthM, slope);
        if (!(retardance > 0)) throw new ArgumentOutOfRangeException(nameof(retardance), "Retardance must be positive.");
        return 1.44 * Math.Pow(lengthM * retardance / Math.Sqrt(slope), 0.467);
    }

    /// <summary>
    /// Bransby-Williams (1922): t_c = 14.6·L·A^−0.1·S^−0.2 minutes, L in km, A in km², S in m/m (Australian Rainfall &amp; Runoff 1987).
    /// </summary>
    public static double BransbyWilliams(double lengthKm, double areaKm2, double slope)
    {
        Check(lengthKm, slope);
        if (!(areaKm2 > 0)) throw new ArgumentOutOfRangeException(nameof(areaKm2), "Area must be positive.");
        // ARR 1987: t_c = 58·L·A^−0.1·S^−0.2 with S in m/km; 58·1000^−0.2 = 14.6 for S in m/m.
        return 58.0 * lengthKm * Math.Pow(areaKm2, -0.1) * Math.Pow(slope * 1000, -0.2);
    }

    /// <summary>
    /// SCS lag method (NRCS NEH-630 ch. 15, SI form): lag t_L = L^0.8·(S + 25.4)^0.7 / (7069·Y^0.5) hours with L (m),
    /// potential retention S = 25400/CN − 254 (mm) and watershed slope Y in percent; t_c = t_L / 0.6. Returns t_c in minutes.
    /// </summary>
    public static double ScsLag(double lengthM, double slope, double curveNumber)
    {
        Check(lengthM, slope);
        if (curveNumber is <= 0 or > 100) throw new ArgumentOutOfRangeException(nameof(curveNumber), "CN must be in (0, 100].");
        double s = 25400 / curveNumber - 254;
        double lagH = Math.Pow(lengthM, 0.8) * Math.Pow(s + 25.4, 0.7) / (7069 * Math.Sqrt(slope * 100));
        return lagH / 0.6 * 60;
    }

    /// <summary>
    /// Bina Marga / drainage-design composite (SNI 03-3424-1994, Pd T-02-2006-B): t_c = t₀ + t_d with overland time
    /// t₀ = (2/3 · 3.28 · L₀ · n_d / √S₀)^0.167 minutes and channel time t_d = L / (60·V) minutes.
    /// </summary>
    /// <param name="overlandLengthM">Overland flow length L₀, m.</param>
    /// <param name="overlandRoughness">Surface retardance n_d (e.g. 0.013 smooth, 0.02 asphalt, 0.4 grass).</param>
    /// <param name="overlandSlope">Overland slope S₀, m/m.</param>
    /// <param name="channelLengthM">Channel length L, m.</param>
    /// <param name="channelVelocity">Mean channel velocity V, m/s.</param>
    public static double BinaMarga(double overlandLengthM, double overlandRoughness, double overlandSlope, double channelLengthM, double channelVelocity)
    {
        Check(overlandLengthM, overlandSlope);
        if (!(overlandRoughness > 0)) throw new ArgumentOutOfRangeException(nameof(overlandRoughness), "Roughness must be positive.");
        if (channelLengthM < 0 || !(channelVelocity > 0)) throw new ArgumentOutOfRangeException(nameof(channelVelocity), "Channel length must be ≥ 0 and velocity > 0.");
        double t0 = Math.Pow(2.0 / 3.0 * 3.28 * overlandLengthM * overlandRoughness / Math.Sqrt(overlandSlope), 0.167);
        return t0 + channelLengthM / (60 * channelVelocity);
    }

    private static void Check(double length, double slope)
    {
        if (!(length > 0)) throw new ArgumentOutOfRangeException(nameof(length), "Length must be positive.");
        if (!(slope > 0)) throw new ArgumentOutOfRangeException(nameof(slope), "Slope must be positive.");
    }
}
