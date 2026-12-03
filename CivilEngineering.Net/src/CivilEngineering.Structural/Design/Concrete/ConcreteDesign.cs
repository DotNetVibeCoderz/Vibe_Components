namespace CivilEngineering.Structural.Design.Concrete;

/// <summary>Common SNI 2847:2019 / ACI 318-19 concrete relations (SI input: Pa, m).</summary>
public static class ConcreteCode
{
    /// <summary>Ultimate concrete strain εcu = 0.003 (§22.2.2.1).</summary>
    public const double Ecu = 0.003;

    /// <summary>Reinforcement modulus Es = 200 GPa (§20.2.2.2).</summary>
    public const double Es = 200e9;

    /// <summary>Stress-block factor β₁ (§22.2.2.4.3, Table 22.2.2.4.3): 0.85 up to 28 MPa, −0.05 per 7 MPa, ≥ 0.65.</summary>
    public static double Beta1(double fc)
    {
        double f = fc / 1e6;
        return f <= 28 ? 0.85 : f >= 55 ? 0.65 : 0.85 - 0.05 * (f - 28) / 7;
    }

    /// <summary>
    /// Strength reduction factor φ for moment and axial force from the net tensile strain εt (§21.2.2,
    /// Table 21.2.2): compression-controlled (εt ≤ εty) 0.65 tied / 0.75 spiral, tension-controlled
    /// (εt ≥ εty + 0.003) 0.90, linear in between.
    /// </summary>
    public static double Phi(double epsT, double fy, bool spiral = false)
    {
        double ety = fy / Es;
        double low = spiral ? 0.75 : 0.65;
        if (epsT <= ety) return low;
        if (epsT >= ety + 0.003) return 0.90;
        return low + (0.90 - low) * (epsT - ety) / 0.003;
    }

    /// <summary>√f'c in Pa-consistent form: √(f'c in MPa) × 10⁶, so that 0.17·√f'c·bw·d gives N with bw, d in m.</summary>
    public static double SqrtFc(double fc) => Math.Sqrt(fc / 1e6) * 1e6;
}

/// <summary>Rectangular reinforced-concrete beam section (SI: m, m², Pa).</summary>
/// <param name="Width">Web width b_w (m).</param>
/// <param name="Height">Overall height h (m).</param>
/// <param name="EffectiveDepth">Effective depth d to the tension steel centroid (m).</param>
/// <param name="Fc">Concrete strength f'c (Pa).</param>
/// <param name="Fy">Longitudinal steel yield fy (Pa).</param>
/// <param name="TensionSteel">Tension reinforcement area As (m²).</param>
/// <param name="CompressionSteel">Compression reinforcement area A's (m²).</param>
/// <param name="CompressionSteelDepth">Depth d' of the compression steel (m).</param>
/// <param name="Lambda">Lightweight concrete factor λ (1 for normal weight).</param>
public sealed record RectangularBeam(double Width, double Height, double EffectiveDepth, double Fc, double Fy, double TensionSteel,
    double CompressionSteel = 0, double CompressionSteelDepth = 0.06, double Lambda = 1.0)
{
    /// <summary>Bar area of a diameter (m), e.g. <c>BarArea(0.019)</c> for D19.</summary>
    public static double BarArea(double diameter) => Math.PI * diameter * diameter / 4;
}

/// <summary>Nominal and design flexural strength of a beam.</summary>
public sealed record FlexuralStrength(double A, double C, double EpsilonT, double Phi, double Mn, double PhiMn, double AsMin);

/// <summary>Result of a required-steel design.</summary>
/// <param name="As">Required tension steel (m²), not less than As,min.</param>
/// <param name="AsMin">Minimum steel (m²), §9.6.1.2.</param>
/// <param name="Rho">Reinforcement ratio As/(b·d).</param>
/// <param name="Rn">Mu/(φ·b·d²) (Pa).</param>
/// <param name="EpsilonT">Net tensile strain with the required steel.</param>
/// <param name="TensionControlled">εt ≥ εty + 0.003, so φ = 0.9 is valid.</param>
/// <param name="Feasible">False when the concrete section is too small for a singly reinforced design.</param>
public sealed record RequiredSteel(double As, double AsMin, double Rho, double Rn, double EpsilonT, bool TensionControlled, bool Feasible);

/// <summary>Result of a stirrup design.</summary>
public sealed record StirrupDesign(double Vc, double PhiVc, double VsRequired, double RequiredSpacing, double MaxSpacing, double Spacing, bool StirrupsRequired);

/// <summary>
/// Reinforced-concrete beam design per SNI 2847:2019 (adopting ACI 318-19): flexure by strain compatibility
/// with the Whitney stress block (§22.2), minimum flexural steel (§9.6.1.2), one-way shear (§22.5) and
/// stirrup spacing limits (§9.7.6.2.2).
/// </summary>
public static class ConcreteBeamDesign
{
    private const string Code = "SNI 2847:2019 / ACI 318-19";

    /// <summary>Minimum flexural steel max(0.25√f'c/fy, 1.4/fy)·bw·d (§9.6.1.2, MPa form).</summary>
    public static double MinimumSteel(double bw, double d, double fc, double fy)
    {
        double f = fc / 1e6, y = fy / 1e6;
        return Math.Max(0.25 * Math.Sqrt(f) / y, 1.4 / y) * bw * d;
    }

    /// <summary>Flexural strength by strain compatibility (εcu = 0.003, stress block 0.85f'c over β₁c).</summary>
    public static FlexuralStrength Strength(RectangularBeam beam)
    {
        double b = beam.Width, d = beam.EffectiveDepth, fc = beam.Fc, fy = beam.Fy, beta1 = ConcreteCode.Beta1(fc);
        double As = beam.TensionSteel, Asc = beam.CompressionSteel, dp = beam.CompressionSteelDepth;
        if (!(As > 0)) throw new ArgumentException("Tension steel must be positive.", nameof(beam));
        double Net(double c, out double mn, out double epsT)
        {
            double a = Math.Min(beta1 * c, beam.Height);
            double cc = 0.85 * fc * a * b;
            double es = ConcreteCode.Ecu * (d - c) / c;
            double fs = Math.Clamp(ConcreteCode.Es * es, -fy, fy);
            double esc = ConcreteCode.Ecu * (c - dp) / c;
            double fsc = Math.Clamp(ConcreteCode.Es * esc, -fy, fy) - (a > dp ? 0.85 * fc : 0);
            double cs = Asc * fsc;
            double t = As * fs;
            mn = cc * (d - a / 2) + cs * (d - dp);
            epsT = es;
            return cc + cs - t;
        }
        double lo = 1e-6 * d, hi = 2 * beam.Height;
        for (int i = 0; i < 200; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (Net(mid, out _, out _) > 0) hi = mid; else lo = mid;
            if (hi - lo < 1e-12 * d) break;
        }
        double cN = 0.5 * (lo + hi);
        Net(cN, out double mnv, out double et);
        double phi = ConcreteCode.Phi(et, fy);
        return new FlexuralStrength(beta1 * cN, cN, et, phi, mnv, phi * mnv, MinimumSteel(b, d, fc, fy));
    }

    /// <summary>Checks Mu (N·m) against φMn and the detailing limits εt ≥ 0.004 (§9.3.3.1) and As ≥ As,min.</summary>
    public static DesignCheck CheckFlexure(RectangularBeam beam, double mu)
    {
        var s = Strength(beam);
        var cb = new CheckBuilder("Beam flexure");
        cb.Step("Stress block factor", "β₁", ConcreteCode.Beta1(beam.Fc), "-", "22.2.2.4.3")
          .Step("Neutral axis depth", "c", Disp.Mm(s.C), "mm", "22.2.1")
          .Step("Stress block depth", "a", Disp.Mm(s.A), "mm", "22.2.2.4.1")
          .Step("Net tensile strain", "εt", s.EpsilonT, "-", "21.2.2")
          .Step("Strength reduction factor", "φ", s.Phi, "-", "Table 21.2.2")
          .Step("Nominal moment", "Mn", Disp.KNm(s.Mn), "kN·m", "22.3")
          .Step("Design moment", "φMn", Disp.KNm(s.PhiMn), "kN·m")
          .Step("Minimum steel", "As,min", Disp.Mm2(s.AsMin), "mm²", "9.6.1.2")
          .Step("Factored moment", "Mu", Disp.KNm(mu), "kN·m");
        if (s.EpsilonT < 0.004) cb.Fail($"εt = {s.EpsilonT:0.0000} < 0.004 (§9.3.3.1): add compression steel or enlarge the section.");
        if (beam.TensionSteel < s.AsMin) cb.Fail($"As = {Disp.Mm2(beam.TensionSteel):0} mm² < As,min = {Disp.Mm2(s.AsMin):0} mm² (§9.6.1.2).");
        return cb.Build($"{Code} §22.3 / §21.2", Math.Abs(mu), s.PhiMn, "N·m");
    }

    /// <summary>
    /// Required tension steel for a singly reinforced rectangular section, assuming tension control (φ = 0.9):
    /// ρ = 0.85f'c/fy·[1 − √(1 − 2Rn/0.85f'c)], Rn = Mu/(φ·b·d²).
    /// </summary>
    public static RequiredSteel RequiredFlexuralSteel(double b, double d, double fc, double fy, double mu)
    {
        double rn = Math.Abs(mu) / (0.9 * b * d * d);
        double k = 2 * rn / (0.85 * fc);
        double asMin = MinimumSteel(b, d, fc, fy);
        if (k >= 1) return new RequiredSteel(double.NaN, asMin, double.NaN, rn, 0, false, false);
        double rho = 0.85 * fc / fy * (1 - Math.Sqrt(1 - k));
        double As = Math.Max(rho * b * d, asMin);
        double c = As * fy / (0.85 * fc * b * ConcreteCode.Beta1(fc));
        double et = ConcreteCode.Ecu * (d - c) / c;
        bool tc = et >= fy / ConcreteCode.Es + 0.003;
        return new RequiredSteel(As, asMin, As / (b * d), rn, et, tc, true);
    }

    /// <summary>Concrete shear strength Vc (N) per Table 22.5.5.1 (a) or (c), with the 0.42λ√f'c·bw·d cap.</summary>
    public static double ConcreteShear(RectangularBeam beam, bool atLeastMinimumStirrups, double axialCompression = 0)
    {
        double sq = ConcreteCode.SqrtFc(beam.Fc), b = beam.Width, d = beam.EffectiveDepth;
        double ag = b * beam.Height;
        double nTerm = axialCompression / (6 * ag);
        double vc;
        if (atLeastMinimumStirrups) vc = (0.17 * beam.Lambda * sq + nTerm) * b * d;
        else
        {
            double lambdaS = Math.Min(1, Math.Sqrt(2 / (1 + 0.004 * d * 1000)));
            double rhoW = beam.TensionSteel / (b * d);
            vc = (0.66 * lambdaS * beam.Lambda * Math.Cbrt(rhoW) * sq + nTerm) * b * d;
        }
        return Math.Max(0, Math.Min(vc, 0.42 * beam.Lambda * sq * b * d));
    }

    /// <summary>
    /// Checks shear Vu (N) with stirrups of area Av (m², all legs) at spacing s (m) and yield fyt (Pa):
    /// φ(Vc + Vs), φ = 0.75 (§21.2.1), Vs = Av·fyt·d/s (§22.5.8.5.3), section limit (§22.5.1.2), minimum
    /// stirrups (§9.6.3) and maximum spacing (§9.7.6.2.2).
    /// </summary>
    public static DesignCheck CheckShear(RectangularBeam beam, double vu, double av, double s, double fyt, double axialCompression = 0)
    {
        double b = beam.Width, d = beam.EffectiveDepth, sq = ConcreteCode.SqrtFc(beam.Fc);
        double avMin = av > 0 ? Math.Max(0.062 * Math.Sqrt(beam.Fc / 1e6) * b * s / (fyt / 1e6), 0.35 * b * s / (fyt / 1e6)) : 0;
        bool minimum = av > 0 && av >= avMin;
        double vc = ConcreteShear(beam, minimum, axialCompression);
        double vs = av > 0 && s > 0 ? av * fyt * d / s : 0;
        double vsCap = 0.66 * sq * b * d;
        double phi = 0.75;
        double cap = phi * (vc + Math.Min(vs, vsCap));
        double sMax = vs <= 0.33 * sq * b * d ? Math.Min(d / 2, 0.6) : Math.Min(d / 4, 0.3);
        var cb = new CheckBuilder("Beam shear");
        cb.Step("Concrete shear strength", "Vc", Disp.KN(vc), "kN", "22.5.5.1")
          .Step("Stirrup shear strength", "Vs", Disp.KN(vs), "kN", "22.5.8.5.3")
          .Step("Design shear strength", "φVn", Disp.KN(cap), "kN", "21.2.1")
          .Step("Maximum stirrup spacing", "s,max", Disp.Mm(sMax), "mm", "9.7.6.2.2")
          .Step("Minimum stirrup area", "Av,min", Disp.Mm2(avMin), "mm²", "9.6.3.4")
          .Step("Factored shear", "Vu", Disp.KN(vu), "kN");
        if (Math.Abs(vu) > phi * (vc + vsCap)) cb.Fail("Vu exceeds φ(Vc + 0.66√f'c·bw·d): enlarge the section (§22.5.1.2).");
        if (av > 0 && s > sMax + 1e-12) cb.Fail($"Stirrup spacing {Disp.Mm(s):0} mm > s,max {Disp.Mm(sMax):0} mm (§9.7.6.2.2).");
        if (Math.Abs(vu) > 0.5 * phi * vc && !minimum) cb.Fail("Vu > 0.5φVc requires at least the minimum shear reinforcement (§9.6.3.1).");
        return cb.Build($"{Code} §22.5", Math.Abs(vu), cap, "N");
    }

    /// <summary>Designs vertical stirrups of total leg area Av (m²) and yield fyt (Pa) for Vu (N).</summary>
    public static StirrupDesign DesignStirrups(RectangularBeam beam, double vu, double av, double fyt)
    {
        double b = beam.Width, d = beam.EffectiveDepth, sq = ConcreteCode.SqrtFc(beam.Fc);
        const double phi = 0.75;
        double vc = ConcreteShear(beam, true);
        double vsReq = Math.Max(0, Math.Abs(vu) / phi - vc);
        double sReq = vsReq > 0 ? av * fyt * d / vsReq : double.PositiveInfinity;
        double sMax = vsReq <= 0.33 * sq * b * d ? Math.Min(d / 2, 0.6) : Math.Min(d / 4, 0.3);
        double sMinSteel = av * (fyt / 1e6) / (Math.Max(0.062 * Math.Sqrt(beam.Fc / 1e6), 0.35) * b);
        bool required = Math.Abs(vu) > 0.5 * phi * vc;
        double s = Math.Min(Math.Min(sReq, sMax), sMinSteel);
        return new StirrupDesign(vc, phi * vc, vsReq, sReq, sMax, s, required);
    }
}
