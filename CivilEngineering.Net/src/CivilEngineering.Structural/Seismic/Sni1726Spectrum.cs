namespace CivilEngineering.Structural.Seismic;

/// <summary>Site class per SNI 1726:2019 §5.3 Table 5 (based on average v̄s, N̄ or s̄u over the top 30 m).</summary>
public enum SiteClass
{
    /// <summary>SA hard rock (v̄s &gt; 1500 m/s).</summary>
    SA,
    /// <summary>SB rock (750–1500 m/s).</summary>
    SB,
    /// <summary>SC very dense soil and soft rock (350–750 m/s).</summary>
    SC,
    /// <summary>SD stiff soil (175–350 m/s).</summary>
    SD,
    /// <summary>SE soft soil (&lt; 175 m/s).</summary>
    SE,
    /// <summary>SF special soils requiring site-specific response analysis (§6.10.1).</summary>
    SF,
}

/// <summary>Risk category of SNI 1726:2019 Table 3 (I–IV).</summary>
public enum RiskCategory
{
    /// <summary>Low hazard to human life (agricultural, temporary).</summary>
    I = 1,
    /// <summary>Ordinary buildings (housing, offices, shops).</summary>
    II = 2,
    /// <summary>Substantial hazard (schools, assembly, large occupancy).</summary>
    III = 3,
    /// <summary>Essential facilities (hospitals, emergency, power).</summary>
    IV = 4,
}

/// <summary>Seismic design category A–F (SNI 1726:2019 §6.5, Tables 8 and 9).</summary>
public enum SeismicDesignCategory { A, B, C, D, E, F }

/// <summary>
/// SNI 1726:2019 design response spectrum (§6.2–§6.4) from the mapped MCE_R accelerations Ss and S1 and
/// the site class. Site coefficients Fa (Table 6) and Fv (Table 7) are linearly interpolated, then
/// S_MS = Fa·Ss, S_M1 = Fv·S1 (eq. 7–8), S_DS = ⅔·S_MS, S_D1 = ⅔·S_M1 (eq. 9–10), T₀ = 0.2·S_D1/S_DS and
/// T_s = S_D1/S_DS. Accelerations are in g.
/// </summary>
public sealed record Sni1726Spectrum
{
    private static readonly double[] SsGrid = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5];
    private static readonly double[] S1Grid = [0.1, 0.2, 0.3, 0.4, 0.5, 0.6];

    // Table 6 (Fa) and Table 7 (Fv), rows SA..SE.
    private static readonly double[][] FaTable =
    [
        [0.8, 0.8, 0.8, 0.8, 0.8, 0.8],
        [0.9, 0.9, 0.9, 0.9, 0.9, 0.9],
        [1.3, 1.3, 1.2, 1.2, 1.2, 1.2],
        [1.6, 1.4, 1.2, 1.1, 1.0, 1.0],
        [2.4, 1.7, 1.3, 1.1, 0.9, 0.8],
    ];

    private static readonly double[][] FvTable =
    [
        [0.8, 0.8, 0.8, 0.8, 0.8, 0.8],
        [0.8, 0.8, 0.8, 0.8, 0.8, 0.8],
        [1.5, 1.5, 1.5, 1.5, 1.5, 1.4],
        [2.4, 2.2, 2.0, 1.9, 1.8, 1.7],
        [4.2, 3.3, 2.8, 2.4, 2.2, 2.0],
    ];

    /// <summary>Builds the spectrum.</summary>
    /// <param name="ss">Mapped MCE_R short-period spectral acceleration Ss (g).</param>
    /// <param name="s1">Mapped MCE_R 1-second spectral acceleration S1 (g).</param>
    /// <param name="site">Site class (SF requires site-specific analysis and is rejected).</param>
    /// <param name="tl">Long-period transition period T_L (s); 20 s for Indonesia (SNI 1726:2019 Figure 20).</param>
    public Sni1726Spectrum(double ss, double s1, SiteClass site, double tl = 20)
    {
        if (ss < 0 || s1 < 0) throw new ArgumentOutOfRangeException(nameof(ss), "Ss and S1 must be non-negative.");
        if (site == SiteClass.SF)
            throw new NotSupportedException("Site class SF requires a site-specific ground-motion analysis (SNI 1726:2019 §6.10.1).");
        if (!(tl > 0)) throw new ArgumentOutOfRangeException(nameof(tl));
        Ss = ss; S1 = s1; Site = site; TL = tl;
        Fa = Interpolate(SsGrid, FaTable[(int)site], ss);
        Fv = Interpolate(S1Grid, FvTable[(int)site], s1);
    }

    /// <summary>Mapped Ss (g).</summary>
    public double Ss { get; }
    /// <summary>Mapped S1 (g).</summary>
    public double S1 { get; }
    /// <summary>Site class.</summary>
    public SiteClass Site { get; }
    /// <summary>Long-period transition T_L (s).</summary>
    public double TL { get; }
    /// <summary>Short-period site coefficient Fa (Table 6).</summary>
    public double Fa { get; }
    /// <summary>Long-period site coefficient Fv (Table 7).</summary>
    public double Fv { get; }
    /// <summary>S_MS = Fa·Ss (eq. 7).</summary>
    public double Sms => Fa * Ss;
    /// <summary>S_M1 = Fv·S1 (eq. 8).</summary>
    public double Sm1 => Fv * S1;
    /// <summary>S_DS = ⅔·S_MS (eq. 9).</summary>
    public double Sds => 2.0 / 3 * Sms;
    /// <summary>S_D1 = ⅔·S_M1 (eq. 10).</summary>
    public double Sd1 => 2.0 / 3 * Sm1;
    /// <summary>T₀ = 0.2·S_D1/S_DS (s).</summary>
    public double T0 => Sds > 0 ? 0.2 * Sd1 / Sds : 0;
    /// <summary>T_s = S_D1/S_DS (s).</summary>
    public double Ts => Sds > 0 ? Sd1 / Sds : 0;

    /// <summary>
    /// Design spectral acceleration Sa(T) in g (§6.4): S_DS(0.4 + 0.6T/T₀) for T &lt; T₀; S_DS up to T_s;
    /// S_D1/T up to T_L; S_D1·T_L/T² beyond.
    /// </summary>
    public double Sa(double period)
    {
        if (period < 0) throw new ArgumentOutOfRangeException(nameof(period));
        if (period < T0) return Sds * (0.4 + 0.6 * period / T0);
        if (period <= Ts) return Sds;
        if (period <= TL) return Sd1 / period;
        return Sd1 * TL / (period * period);
    }

    /// <summary>Sampled spectrum curve (periods in s, Sa in g) for plotting; includes T₀ and T_s exactly.</summary>
    public (double[] Periods, double[] Sa) Curve(double maxPeriod = 4, double step = 0.02)
    {
        var t = new List<double>();
        for (double x = 0; x <= maxPeriod + 1e-12; x += step) t.Add(Math.Round(x, 10));
        t.Add(T0); t.Add(Ts);
        t = t.Where(v => v <= maxPeriod).Distinct().OrderBy(v => v).ToList();
        return ([.. t], t.Select(Sa).ToArray());
    }

    /// <summary>Seismic importance factor Ie (SNI 1726:2019 Table 4).</summary>
    public static double ImportanceFactor(RiskCategory rc) => rc switch
    {
        RiskCategory.III => 1.25,
        RiskCategory.IV => 1.5,
        _ => 1.0,
    };

    /// <summary>Seismic design category (§6.5): the more severe of Tables 8 (S_DS) and 9 (S_D1); E/F when S1 ≥ 0.75.</summary>
    public SeismicDesignCategory DesignCategory(RiskCategory rc)
    {
        bool iv = rc == RiskCategory.IV;
        if (S1 >= 0.75) return iv ? SeismicDesignCategory.F : SeismicDesignCategory.E;
        SeismicDesignCategory a = Sds < 0.167 ? SeismicDesignCategory.A
            : Sds < 0.33 ? (iv ? SeismicDesignCategory.C : SeismicDesignCategory.B)
            : Sds < 0.50 ? (iv ? SeismicDesignCategory.D : SeismicDesignCategory.C)
            : SeismicDesignCategory.D;
        SeismicDesignCategory b = Sd1 < 0.067 ? SeismicDesignCategory.A
            : Sd1 < 0.133 ? (iv ? SeismicDesignCategory.C : SeismicDesignCategory.B)
            : Sd1 < 0.20 ? (iv ? SeismicDesignCategory.D : SeismicDesignCategory.C)
            : SeismicDesignCategory.D;
        return (SeismicDesignCategory)Math.Max((int)a, (int)b);
    }

    private static double Interpolate(double[] grid, double[] values, double x)
    {
        if (x <= grid[0]) return values[0];
        if (x >= grid[^1]) return values[^1];
        for (int i = 1; i < grid.Length; i++)
            if (x <= grid[i]) return values[i - 1] + (values[i] - values[i - 1]) * (x - grid[i - 1]) / (grid[i] - grid[i - 1]);
        return values[^1];
    }
}
