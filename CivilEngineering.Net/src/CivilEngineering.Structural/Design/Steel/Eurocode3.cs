using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Design.Steel;

/// <summary>Flexural buckling curve of EN 1993-1-1 Table 6.1.</summary>
public enum BucklingCurve
{
    /// <summary>Curve a₀, α = 0.13.</summary>
    A0,
    /// <summary>Curve a, α = 0.21.</summary>
    A,
    /// <summary>Curve b, α = 0.34.</summary>
    B,
    /// <summary>Curve c, α = 0.49.</summary>
    C,
    /// <summary>Curve d, α = 0.76.</summary>
    D,
}

/// <summary>
/// Eurocode 3 (EN 1993-1-1:2005) flexural buckling of uniform members in compression, §6.3.1:
/// λ̄ = √(A·fy/Ncr), Φ = 0.5[1 + α(λ̄ − 0.2) + λ̄²], χ = 1/(Φ + √(Φ² − λ̄²)) ≤ 1, Nb,Rd = χ·A·fy/γM1.
/// </summary>
public static class Eurocode3
{
    /// <summary>Imperfection factor α (Table 6.1).</summary>
    public static double Alpha(BucklingCurve curve) => curve switch
    {
        BucklingCurve.A0 => 0.13,
        BucklingCurve.A => 0.21,
        BucklingCurve.B => 0.34,
        BucklingCurve.C => 0.49,
        _ => 0.76,
    };

    /// <summary>Reduction factor χ for a non-dimensional slenderness λ̄ (eq. 6.49).</summary>
    public static double Chi(double lambdaBar, BucklingCurve curve)
    {
        if (lambdaBar <= 0.2) return 1.0;
        double phi = 0.5 * (1 + Alpha(curve) * (lambdaBar - 0.2) + lambdaBar * lambdaBar);
        return Math.Min(1.0, 1 / (phi + Math.Sqrt(phi * phi - lambdaBar * lambdaBar)));
    }

    /// <summary>
    /// Buckling curve selection of Table 6.2 for hot-rolled I/H sections (S235–S420), hot-finished hollow
    /// sections (a) and solid or other sections (c).
    /// </summary>
    /// <param name="section">Section.</param>
    /// <param name="majorAxis">True for buckling about the major (y-y in EC3, local z here) axis.</param>
    public static BucklingCurve SelectCurve(SectionProperties section, bool majorAxis)
    {
        switch (section.Shape)
        {
            case SectionShape.ISection:
            {
                double hb = section.Depth / section.Width, tf = section.FlangeThickness;
                if (hb > 1.2)
                    return tf <= 0.040 ? (majorAxis ? BucklingCurve.A : BucklingCurve.B) : (majorAxis ? BucklingCurve.B : BucklingCurve.C);
                return tf <= 0.100 ? (majorAxis ? BucklingCurve.B : BucklingCurve.C) : BucklingCurve.D;
            }
            case SectionShape.HollowRectangle:
            case SectionShape.Pipe:
                return BucklingCurve.A;
            default:
                return BucklingCurve.C;
        }
    }

    /// <summary>Flexural buckling check for a given elastic critical force Ncr (N).</summary>
    public static DesignCheck FlexuralBuckling(double area, double fy, double ncr, BucklingCurve curve, double nEd, double gammaM1 = 1.0)
    {
        double lambda = Math.Sqrt(area * fy / ncr);
        double phi = 0.5 * (1 + Alpha(curve) * (lambda - 0.2) + lambda * lambda);
        double chi = Chi(lambda, curve);
        double nb = chi * area * fy / gammaM1;
        var c = new CheckBuilder("Flexural buckling (EC3)");
        c.Step("Elastic critical force", "Ncr", Disp.KN(ncr), "kN")
         .Step("Non-dimensional slenderness", "λ̄", lambda, "-", "6.3.1.2 (6.50)")
         .Step("Imperfection factor", "α", Alpha(curve), "-", "Table 6.1")
         .Step("Φ", "Φ", phi, "-", "6.3.1.2 (6.49)")
         .Step("Reduction factor", "χ", chi, "-", "6.3.1.2 (6.49)")
         .Step("Buckling resistance", "Nb,Rd", Disp.KN(nb), "kN", "6.3.1.1 (6.47)")
         .Step("Design axial force", "NEd", Disp.KN(nEd), "kN");
        return c.Build("EN 1993-1-1 §6.3.1", Math.Max(nEd, 0), nb, "N");
    }

    /// <summary>Checks a member about both axes with buckling lengths Lcr (m) and returns the governing check.</summary>
    public static DesignCheck Check(SectionProperties section, Material material, double nEd, double lcrMajor, double lcrMinor, double gammaM1 = 1.0)
    {
        double e = material.E;
        var major = FlexuralBuckling(section.A, material.Fy, Math.PI * Math.PI * e * section.Iz / (lcrMajor * lcrMajor),
            SelectCurve(section, true), nEd, gammaM1);
        var minor = FlexuralBuckling(section.A, material.Fy, Math.PI * Math.PI * e * section.Iy / (lcrMinor * lcrMinor),
            SelectCurve(section, false), nEd, gammaM1);
        return major.Ratio >= minor.Ratio ? major with { Title = "Flexural buckling (EC3, major axis)" } : minor with { Title = "Flexural buckling (EC3, minor axis)" };
    }
}
