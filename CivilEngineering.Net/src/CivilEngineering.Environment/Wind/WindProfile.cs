namespace CivilEngineering.Environment.Wind;

/// <summary>Terrain roughness presets for wind profiles.</summary>
/// <param name="Name">Display name.</param>
/// <param name="PowerLawExponent">Hellmann power-law exponent α.</param>
/// <param name="RoughnessLength">Aerodynamic roughness length z₀ in metres.</param>
/// <param name="DisplacementHeight">Zero-plane displacement d in metres.</param>
public sealed record TerrainRoughness(string Name, double PowerLawExponent, double RoughnessLength, double DisplacementHeight = 0)
{
    /// <summary>Open sea (α 0.11, z₀ 0.0002 m).</summary>
    public static TerrainRoughness OpenSea => new("Open sea", 0.11, 0.0002);

    /// <summary>Open flat country (α 0.14, z₀ 0.03 m).</summary>
    public static TerrainRoughness OpenCountry => new("Open country", 0.14, 0.03);

    /// <summary>Suburban/wooded (α 0.22, z₀ 0.3 m).</summary>
    public static TerrainRoughness Suburban => new("Suburban", 0.22, 0.3);

    /// <summary>Dense urban centre (α 0.33, z₀ 1.0 m, d 10 m).</summary>
    public static TerrainRoughness Urban => new("Urban", 0.33, 1.0, 10);
}

/// <summary>Atmospheric boundary-layer wind speed profiles.</summary>
public static class WindProfile
{
    /// <summary>von Kármán constant.</summary>
    public const double VonKarman = 0.41;

    /// <summary>Power law: U(z) = U_ref (z / z_ref)^α, speeds in m/s, heights in m.</summary>
    public static double PowerLaw(double referenceSpeed, double referenceHeight, double height, double alpha)
    {
        if (!(referenceHeight > 0)) throw new ArgumentOutOfRangeException(nameof(referenceHeight));
        if (height <= 0) return 0;
        return referenceSpeed * Math.Pow(height / referenceHeight, alpha);
    }

    /// <summary>
    /// Logarithmic law scaled from a reference speed: U(z) = U_ref · ln((z − d)/z₀) / ln((z_ref − d)/z₀);
    /// zero at or below d + z₀.
    /// </summary>
    public static double LogLaw(double referenceSpeed, double referenceHeight, double height, double roughnessLength, double displacement = 0)
    {
        if (!(roughnessLength > 0)) throw new ArgumentOutOfRangeException(nameof(roughnessLength));
        double refArg = (referenceHeight - displacement) / roughnessLength;
        if (!(refArg > 1)) throw new ArgumentOutOfRangeException(nameof(referenceHeight), "Reference height must exceed d + z₀.");
        double arg = (height - displacement) / roughnessLength;
        if (arg <= 1) return 0;
        return referenceSpeed * Math.Log(arg) / Math.Log(refArg);
    }

    /// <summary>Friction velocity u* = κ U_ref / ln((z_ref − d)/z₀) in m/s.</summary>
    public static double FrictionVelocity(double referenceSpeed, double referenceHeight, double roughnessLength, double displacement = 0)
    {
        double refArg = (referenceHeight - displacement) / roughnessLength;
        if (!(refArg > 1)) throw new ArgumentOutOfRangeException(nameof(referenceHeight), "Reference height must exceed d + z₀.");
        return VonKarman * referenceSpeed / Math.Log(refArg);
    }

    /// <summary>
    /// Speed at <paramref name="height"/> in terrain <paramref name="target"/> from a 10 m
    /// measurement in <paramref name="reference"/> terrain, via a common gradient height of
    /// <paramref name="gradientHeight"/> metres (power law in both terrains).
    /// </summary>
    public static double TransferPowerLaw(double speedAt10m, TerrainRoughness reference, TerrainRoughness target, double height, double gradientHeight = 300)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(target);
        double ug = PowerLaw(speedAt10m, 10, gradientHeight, reference.PowerLawExponent);
        return PowerLaw(ug, gradientHeight, height, target.PowerLawExponent);
    }

    /// <summary>Samples a profile for charts: heights from <paramref name="minHeight"/> to <paramref name="maxHeight"/> m.</summary>
    public static (double[] Heights, double[] Speeds) Sample(Func<double, double> profile, double minHeight, double maxHeight, int count = 50)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (count < 2 || !(maxHeight > minHeight)) throw new ArgumentOutOfRangeException(nameof(count));
        var h = new double[count];
        var u = new double[count];
        for (int i = 0; i < count; i++)
        {
            h[i] = minHeight + (maxHeight - minHeight) * i / (count - 1);
            u[i] = profile(h[i]);
        }
        return (h, u);
    }
}

/// <summary>Exposure categories of SNI 1727:2020 / ASCE 7-16 §26.7.</summary>
public enum ExposureCategory
{
    /// <summary>Urban/suburban, wooded (α = 7.0, z_g = 365.76 m).</summary>
    B,
    /// <summary>Open terrain with scattered obstructions (α = 9.5, z_g = 274.32 m).</summary>
    C,
    /// <summary>Flat unobstructed areas and water surfaces (α = 11.5, z_g = 213.36 m).</summary>
    D,
}

/// <summary>
/// Velocity pressure per SNI 1727:2020 (adopting ASCE 7-16) eq. 26.10-1:
/// q_z = 0.613 K_z K_zt K_d K_e V² (N/m², V in m/s).
/// </summary>
public static class WindPressure
{
    /// <summary>
    /// Velocity pressure exposure coefficient K_z (ASCE 7-16 Table 26.10-1 note):
    /// K_z = 2.01 (z/z_g)^(2/α) for 4.57 m ≤ z ≤ z_g; z is clamped to 4.57 m below.
    /// </summary>
    public static double Kz(double height, ExposureCategory exposure)
    {
        var (alpha, zg) = Terrain(exposure);
        double z = Math.Clamp(height, 4.572, zg);
        return 2.01 * Math.Pow(z / zg, 2.0 / alpha);
    }

    /// <summary>Ground elevation factor K_e = exp(−0.000119 z_e) for ground elevation z_e in metres (ASCE 7-16 Table 26.9-1 note 2).</summary>
    public static double Ke(double groundElevation) => Math.Exp(-0.000119 * groundElevation);

    /// <summary>Topographic factor K_zt = (1 + K₁K₂K₃)² (ASCE 7-16 eq. 26.8-1).</summary>
    public static double Kzt(double k1, double k2, double k3) => Math.Pow(1 + k1 * k2 * k3, 2);

    /// <summary>
    /// Velocity pressure q_z in Pa (N/m²) for basic wind speed <paramref name="basicWindSpeed"/> in m/s
    /// (3-s gust at 10 m, exposure C). K_d = 0.85 for buildings (ASCE 7-16 Table 26.6-1).
    /// </summary>
    public static double VelocityPressure(double basicWindSpeed, double height, ExposureCategory exposure, double kzt = 1.0, double kd = 0.85, double groundElevation = 0)
    {
        if (basicWindSpeed < 0) throw new ArgumentOutOfRangeException(nameof(basicWindSpeed));
        return 0.613 * Kz(height, exposure) * kzt * kd * Ke(groundElevation) * basicWindSpeed * basicWindSpeed;
    }

    /// <summary>Velocity pressure profile q_z(z) in Pa at the given heights (m), display-ready.</summary>
    public static double[] Profile(double basicWindSpeed, IReadOnlyList<double> heights, ExposureCategory exposure, double kzt = 1.0, double kd = 0.85, double groundElevation = 0)
    {
        ArgumentNullException.ThrowIfNull(heights);
        var q = new double[heights.Count];
        for (int i = 0; i < q.Length; i++) q[i] = VelocityPressure(basicWindSpeed, heights[i], exposure, kzt, kd, groundElevation);
        return q;
    }

    private static (double Alpha, double Zg) Terrain(ExposureCategory e) => e switch
    {
        ExposureCategory.B => (7.0, 365.76),
        ExposureCategory.C => (9.5, 274.32),
        ExposureCategory.D => (11.5, 213.36),
        _ => throw new ArgumentOutOfRangeException(nameof(e)),
    };
}
