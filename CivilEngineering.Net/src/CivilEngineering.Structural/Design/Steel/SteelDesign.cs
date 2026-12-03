using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Design.Steel;

/// <summary>Width-to-thickness classification of a section element (AISC 360-16 Table B4.1).</summary>
public enum ElementClass
{
    /// <summary>Compact (flexure) / nonslender (compression).</summary>
    Compact,
    /// <summary>Noncompact (flexure only).</summary>
    Noncompact,
    /// <summary>Slender.</summary>
    Slender,
}

/// <summary>Factored demands and unbraced lengths of a steel member (SI). Axial force: compression positive.</summary>
/// <param name="Pu">Factored axial force (N), compression positive, tension negative.</param>
/// <param name="Mux">Major-axis moment (about local z) (N·m).</param>
/// <param name="Muy">Minor-axis moment (about local y) (N·m).</param>
/// <param name="Vu">Major-axis shear (along local y) (N).</param>
/// <param name="Lcx">Effective length for major-axis buckling (m).</param>
/// <param name="Lcy">Effective length for minor-axis buckling (m).</param>
/// <param name="Lb">Unbraced length for lateral-torsional buckling (m).</param>
/// <param name="Cb">LTB modification factor (F1-1).</param>
public sealed record SteelMemberDemand(double Pu, double Mux, double Muy, double Vu, double Lcx, double Lcy, double Lb, double Cb = 1.0);

/// <summary>All checks of one steel member.</summary>
/// <param name="Checks">Individual checks.</param>
public sealed record SteelMemberCheck(IReadOnlyList<DesignCheck> Checks)
{
    /// <summary>The check with the highest ratio.</summary>
    public DesignCheck Governing => Checks.MaxBy(c => c.Passes ? c.Ratio : Math.Max(c.Ratio, 1.0 + 1e-9))!;

    /// <summary>Highest ratio.</summary>
    public double Ratio => Checks.Max(c => c.Ratio);

    /// <summary>True when every check passes.</summary>
    public bool Passes => Checks.All(c => c.Passes);
}

/// <summary>
/// Steel member design per SNI 1729:2020 (adopting AISC 360-16), LRFD: tension (D2), compression with
/// flexural (E3), torsional (E4, doubly-symmetric I) and slender-element (E7) buckling, flexure of
/// doubly-symmetric I-shapes about the major axis with yielding, lateral-torsional buckling (F2) and flange
/// local buckling (F3), minor-axis flexure (F6), shear (G2.1) and combined forces (H1-1). Closed and solid
/// shapes use the plastic moment (F7, F8, F11 yielding limit states; compact walls assumed).
/// Units: SI in, display units in steps. Major axis = local z of the member (AISC x), minor = local y.
/// </summary>
public static class SteelDesign
{
    private const string Code = "SNI 1729:2020 / AISC 360-16";

    /// <summary>LTB modification factor Cb = 12.5Mmax / (2.5Mmax + 3MA + 4MB + 3MC) (eq. F1-1), absolute moments.</summary>
    public static double Cb(double mMax, double mA, double mB, double mC)
    {
        mMax = Math.Abs(mMax); mA = Math.Abs(mA); mB = Math.Abs(mB); mC = Math.Abs(mC);
        double den = 2.5 * mMax + 3 * mA + 4 * mB + 3 * mC;
        return den > 0 ? 12.5 * mMax / den : 1.0;
    }

    /// <summary>Cb from a member diagram (whole member taken as one unbraced segment), using Mz.</summary>
    public static double Cb(MemberDiagram diagram)
    {
        double l = diagram.Length;
        double At(double x)
        {
            int i = 0;
            while (i < diagram.X.Length - 1 && diagram.X[i + 1] < x) i++;
            int j = Math.Min(i + 1, diagram.X.Length - 1);
            double t = diagram.X[j] > diagram.X[i] ? (x - diagram.X[i]) / (diagram.X[j] - diagram.X[i]) : 0;
            return diagram.Mz[i] + (diagram.Mz[j] - diagram.Mz[i]) * Math.Clamp(t, 0, 1);
        }
        return Cb(diagram.MaxAbs(ForceComponent.Mz), At(l / 4), At(l / 2), At(3 * l / 4));
    }

    /// <summary>Tensile strength: min(0.90·Fy·Ag, 0.75·Fu·Ae), Ae = U·An (D2-1, D2-2).</summary>
    /// <param name="section">Section.</param>
    /// <param name="material">Steel.</param>
    /// <param name="tu">Factored tension (N).</param>
    /// <param name="netArea">Net area An (m²); null = Ag.</param>
    /// <param name="shearLag">Shear lag factor U (D3).</param>
    public static DesignCheck Tension(SectionProperties section, Material material, double tu, double? netArea = null, double shearLag = 1.0)
    {
        double ag = section.A, ae = shearLag * (netArea ?? ag);
        double yield = 0.9 * material.Fy * ag, rupture = 0.75 * material.Fu * ae;
        var cb = new CheckBuilder("Tension");
        cb.Step("Tensile yielding", "φtPn", Disp.KN(yield), "kN", "D2-1")
          .Step("Tensile rupture", "φtPn", Disp.KN(rupture), "kN", "D2-2")
          .Step("Factored tension", "Tu", Disp.KN(tu), "kN");
        double cap = material.Fu > 0 ? Math.Min(yield, rupture) : yield;
        return cb.Build($"{Code} D2", Math.Abs(tu), cap, "N");
    }

    /// <summary>Classification of the section for axial compression (Table B4.1a).</summary>
    public static ElementClass CompressionClass(SectionProperties s, Material m)
    {
        double r = Math.Sqrt(m.E / m.Fy);
        return s.Shape switch
        {
            SectionShape.ISection => FlangeRatio(s) > 0.56 * r || WebRatio(s) > 1.49 * r ? ElementClass.Slender : ElementClass.Compact,
            SectionShape.HollowRectangle => HssRatio(s) > 1.40 * r ? ElementClass.Slender : ElementClass.Compact,
            SectionShape.Pipe => s.Depth / s.WebThickness > 0.11 * m.E / m.Fy ? ElementClass.Slender : ElementClass.Compact,
            _ => ElementClass.Compact,
        };
    }

    private static double FlangeRatio(SectionProperties s) => s.Width / (2 * s.FlangeThickness);
    private static double WebRatio(SectionProperties s) => (s.Depth - 2 * s.FlangeThickness - 2 * s.RootRadius) / s.WebThickness;
    private static double HssRatio(SectionProperties s) => (Math.Max(s.Width, s.Depth) - 3 * s.WebThickness) / s.WebThickness;

    /// <summary>
    /// Compressive strength φcPn = 0.90·Fcr·Ae: Fe from flexural buckling about both axes (E3-4) and, for
    /// I-shapes, torsional buckling (E4-2); Fcr from E3-2/E3-3; effective area for slender elements (E7).
    /// </summary>
    public static DesignCheck Compression(SectionProperties s, Material m, double pu, double lcx, double lcy, double? lcz = null)
    {
        double e = m.E, fy = m.Fy;
        double kx = lcx / s.Rz, ky = lcy / s.Ry;
        double feX = Math.PI * Math.PI * e / (kx * kx), feY = Math.PI * Math.PI * e / (ky * ky);
        double fe = Math.Min(feX, feY);
        string mode = feX < feY ? "flexural (major axis)" : "flexural (minor axis)";
        double feT = double.PositiveInfinity;
        if (s.Shape == SectionShape.ISection && s.Cw > 0)
        {
            double lz = lcz ?? lcy;
            feT = (Math.PI * Math.PI * e * s.Cw / (lz * lz) + m.G * s.J) / (s.Iz + s.Iy);
            if (feT < fe) { fe = feT; mode = "torsional"; }
        }
        double fcr = fy / fe <= 2.25 ? Math.Pow(0.658, fy / fe) * fy : 0.877 * fe;
        double ae = EffectiveArea(s, m, fcr);
        double cap = 0.9 * fcr * ae;
        var cb = new CheckBuilder("Compression");
        cb.Step("Slenderness (major)", "Lcx/rx", kx, "-", "E2")
          .Step("Slenderness (minor)", "Lcy/ry", ky, "-", "E2")
          .Step("Elastic buckling stress (major)", "Fex", Disp.MPa(feX), "MPa", "E3-4")
          .Step("Elastic buckling stress (minor)", "Fey", Disp.MPa(feY), "MPa", "E3-4");
        if (!double.IsInfinity(feT)) cb.Step("Torsional buckling stress", "Fez", Disp.MPa(feT), "MPa", "E4-2");
        cb.Step($"Critical stress ({mode})", "Fcr", Disp.MPa(fcr), "MPa", fy / fe <= 2.25 ? "E3-2" : "E3-3")
          .Step("Effective area", "Ae", Disp.Mm2(ae), "mm²", ae < s.A ? "E7" : "E3")
          .Step("Design compressive strength", "φcPn", Disp.KN(cap), "kN", "E1")
          .Step("Factored compression", "Pu", Disp.KN(pu), "kN");
        if (Math.Max(kx, ky) > 200) cb.Fail($"Slenderness {Math.Max(kx, ky):0} exceeds 200 (E2 user note).");
        return cb.Build($"{Code} E3/E4/E7", Math.Max(pu, 0), cap, "N");
    }

    /// <summary>Effective area for slender-element members (E7-2/E7-3 with Table E7.1; E7.2 for round HSS).</summary>
    public static double EffectiveArea(SectionProperties s, Material m, double fcr)
    {
        double fy = m.Fy, e = m.E, r = Math.Sqrt(e / fy);
        double ReducedWidth(double b, double lambda, double lambdaR, double c1, double c2)
        {
            if (lambda <= lambdaR * Math.Sqrt(fy / fcr)) return b;
            double fel = Math.Pow(c2 * lambdaR / lambda, 2) * fy;
            double q = Math.Sqrt(fel / fcr);
            return Math.Min(b, b * (1 - c1 * q) * q);
        }
        switch (s.Shape)
        {
            case SectionShape.ISection:
            {
                double bHalf = s.Width / 2, h = s.Depth - 2 * s.FlangeThickness - 2 * s.RootRadius;
                double bf = ReducedWidth(bHalf, FlangeRatio(s), 0.56 * r, 0.22, 1.49);
                double he = ReducedWidth(h, WebRatio(s), 1.49 * r, 0.18, 1.31);
                return s.A - 4 * (bHalf - bf) * s.FlangeThickness - (h - he) * s.WebThickness;
            }
            case SectionShape.HollowRectangle:
            {
                double t = s.WebThickness;
                double bw = s.Width - 3 * t, hw = s.Depth - 3 * t;
                double be = ReducedWidth(bw, bw / t, 1.40 * r, 0.18, 1.31);
                double hEff = ReducedWidth(hw, hw / t, 1.40 * r, 0.18, 1.31);
                return s.A - 2 * (bw - be) * t - 2 * (hw - hEff) * t;
            }
            case SectionShape.Pipe:
            {
                double dt = s.Depth / s.WebThickness;
                if (dt <= 0.11 * e / fy) return s.A;
                return Math.Min(s.A, (0.038 * e / (fy * dt) + 2.0 / 3) * s.A);
            }
            default:
                return s.A;
        }
    }

    /// <summary>
    /// Major-axis flexural strength φbMn (φb = 0.90). I-shapes: F2 yielding and lateral-torsional buckling
    /// (Lp eq. F2-5, Lr eq. F2-6, rts eq. F2-7, c = 1) and F3 flange local buckling. Other shapes: Mp = Fy·Zx
    /// (F7/F8 compact, F11 with Mn ≤ 1.6FySx).
    /// </summary>
    public static DesignCheck Flexure(SectionProperties s, Material m, double mu, double lb, double cb = 1.0)
    {
        double e = m.E, fy = m.Fy;
        double mp = fy * s.Zz;
        var c = new CheckBuilder("Flexure (major axis)");
        double mn;
        string clause;
        c.Step("Plastic moment", "Mp", Disp.KNm(mp), "kN·m", "F2-1");
        if (s.Shape == SectionShape.ISection)
        {
            double sx = s.Sz, h0 = s.Depth - s.FlangeThickness;
            double rts = Math.Sqrt(Math.Sqrt(s.Iy * s.Cw) / sx);
            double lp = 1.76 * s.Ry * Math.Sqrt(e / fy);
            double jc = s.J / (sx * h0);
            double lr = 1.95 * rts * e / (0.7 * fy) * Math.Sqrt(jc + Math.Sqrt(jc * jc + 6.76 * Math.Pow(0.7 * fy / e, 2)));
            double mnLtb;
            if (lb <= lp) mnLtb = mp;
            else if (lb <= lr) mnLtb = Math.Min(mp, cb * (mp - (mp - 0.7 * fy * sx) * (lb - lp) / (lr - lp)));
            else
            {
                double ratio = lb / rts;
                double fcr = cb * Math.PI * Math.PI * e / (ratio * ratio) * Math.Sqrt(1 + 0.078 * jc * ratio * ratio);
                mnLtb = Math.Min(mp, fcr * sx);
            }
            double lam = FlangeRatio(s), lpf = 0.38 * Math.Sqrt(e / fy), lrf = 1.0 * Math.Sqrt(e / fy);
            double mnFlb = mp;
            ElementClass flange = lam <= lpf ? ElementClass.Compact : lam <= lrf ? ElementClass.Noncompact : ElementClass.Slender;
            if (flange == ElementClass.Noncompact) mnFlb = mp - (mp - 0.7 * fy * sx) * (lam - lpf) / (lrf - lpf);
            else if (flange == ElementClass.Slender)
            {
                double kc = Math.Clamp(4 / Math.Sqrt(WebRatio(s)), 0.35, 0.76);
                mnFlb = 0.9 * e * kc * sx / (lam * lam);
            }
            c.Step("Limiting unbraced length (plastic)", "Lp", Disp.Mm(lp), "mm", "F2-5")
             .Step("Limiting unbraced length (inelastic LTB)", "Lr", Disp.Mm(lr), "mm", "F2-6")
             .Step("Effective radius of gyration", "rts", Disp.Mm(rts), "mm", "F2-7")
             .Step("Unbraced length", "Lb", Disp.Mm(lb), "mm")
             .Step("LTB modification factor", "Cb", cb, "-", "F1-1")
             .Step("LTB nominal moment", "Mn,LTB", Disp.KNm(mnLtb), "kN·m", lb <= lp ? "F2.1" : "F2.2")
             .Step("Flange slenderness", "bf/2tf", lam, "-", "Table B4.1b")
             .Step("FLB nominal moment", "Mn,FLB", Disp.KNm(mnFlb), "kN·m", flange == ElementClass.Compact ? "F2.1" : "F3")
             .Step("Web slenderness", "h/tw", WebRatio(s), "-", "Table B4.1b");
            if (WebRatio(s) > 3.76 * Math.Sqrt(e / fy))
                c.Fail("Noncompact/slender web: F4/F5 apply; this check uses F2/F3 and is unconservative.");
            mn = Math.Min(mnLtb, mnFlb);
            clause = mnFlb < mnLtb ? $"{Code} F3" : $"{Code} F2";
        }
        else
        {
            mn = s.Shape is SectionShape.Rectangle or SectionShape.Circle or SectionShape.General ? Math.Min(mp, 1.6 * fy * s.Sz) : mp;
            clause = s.Shape switch
            {
                SectionShape.HollowRectangle => $"{Code} F7.1",
                SectionShape.Pipe => $"{Code} F8.1",
                _ => $"{Code} F11.1",
            };
        }
        double cap = 0.9 * mn;
        c.Step("Nominal flexural strength", "Mn", Disp.KNm(mn), "kN·m")
         .Step("Design flexural strength", "φbMn", Disp.KNm(cap), "kN·m", "F1")
         .Step("Factored moment", "Mu", Disp.KNm(mu), "kN·m");
        return c.Build(clause, Math.Abs(mu), cap, "N·m");
    }

    /// <summary>Minor-axis flexure φbMn: I-shapes F6 (Mp = min(FyZy, 1.6FySy), flange local buckling F6-2); others plastic.</summary>
    public static DesignCheck FlexureMinor(SectionProperties s, Material m, double mu)
    {
        double fy = m.Fy, e = m.E;
        double mp = Math.Min(fy * s.Zy, 1.6 * fy * s.Sy);
        double mn = mp;
        var c = new CheckBuilder("Flexure (minor axis)");
        if (s.Shape == SectionShape.ISection)
        {
            double lam = FlangeRatio(s), lpf = 0.38 * Math.Sqrt(e / fy), lrf = 1.0 * Math.Sqrt(e / fy);
            if (lam > lpf && lam <= lrf) mn = mp - (mp - 0.7 * fy * s.Sy) * (lam - lpf) / (lrf - lpf);
            else if (lam > lrf) mn = Math.Min(mp, 0.69 * e / (lam * lam) * s.Sy);
        }
        double cap = 0.9 * mn;
        c.Step("Plastic moment", "Mp,y", Disp.KNm(mp), "kN·m", "F6-1")
         .Step("Design flexural strength", "φbMny", Disp.KNm(cap), "kN·m", "F6")
         .Step("Factored moment", "Muy", Disp.KNm(mu), "kN·m");
        return c.Build($"{Code} F6", Math.Abs(mu), cap, "N·m");
    }

    /// <summary>Major-axis shear φvVn = φv·0.6·Fy·Aw·Cv1 (G2.1); rolled I-shapes with h/tw ≤ 2.24√(E/Fy) use φv = 1.0.</summary>
    public static DesignCheck Shear(SectionProperties s, Material m, double vu)
    {
        double fy = m.Fy, e = m.E;
        double aw, phi = 0.9, cv = 1.0;
        var c = new CheckBuilder("Shear");
        if (s.Shape == SectionShape.ISection)
        {
            aw = s.Depth * s.WebThickness;
            double htw = WebRatio(s), kv = 5.34;
            if (htw <= 2.24 * Math.Sqrt(e / fy)) phi = 1.0;
            else if (htw > 1.10 * Math.Sqrt(kv * e / fy)) cv = 1.10 * Math.Sqrt(kv * e / fy) / htw;
            c.Step("Web slenderness", "h/tw", htw, "-", "G2.1");
        }
        else aw = s.Avy > 0 ? s.Avy : 0.5 * s.A;
        double cap = phi * 0.6 * fy * aw * cv;
        c.Step("Shear area", "Aw", Disp.Mm2(aw), "mm²")
         .Step("Web shear coefficient", "Cv1", cv, "-", "G2-2/G2-4")
         .Step("Resistance factor", "φv", phi, "-", "G1")
         .Step("Design shear strength", "φvVn", Disp.KN(cap), "kN", "G2-1")
         .Step("Factored shear", "Vu", Disp.KN(vu), "kN");
        return c.Build($"{Code} G2.1", Math.Abs(vu), cap, "N");
    }

    /// <summary>
    /// Combined axial force and flexure (H1-1a for Pr/Pc ≥ 0.2, H1-1b otherwise). Demands and capacities in
    /// consistent units; the returned ratio is the interaction value.
    /// </summary>
    public static DesignCheck Combined(double pr, double pc, double mrx, double mcx, double mry, double mcy)
    {
        double p = pc > 0 ? Math.Abs(pr) / pc : 0;
        double mx = mcx > 0 ? Math.Abs(mrx) / mcx : 0, my = mcy > 0 ? Math.Abs(mry) / mcy : 0;
        double value = p >= 0.2 ? p + 8.0 / 9 * (mx + my) : p / 2 + mx + my;
        var c = new CheckBuilder("Combined axial + flexure");
        c.Step("Axial ratio", "Pr/Pc", p, "-")
         .Step("Major moment ratio", "Mrx/Mcx", mx, "-")
         .Step("Minor moment ratio", "Mry/Mcy", my, "-")
         .Step("Interaction", p >= 0.2 ? "H1-1a" : "H1-1b", value, "-", p >= 0.2 ? "H1-1a" : "H1-1b");
        return c.Build($"{Code} H1.1", value, 1.0, "-");
    }

    /// <summary>Runs every applicable check for a member demand.</summary>
    public static SteelMemberCheck Check(SectionProperties section, Material material, SteelMemberDemand d)
    {
        if (!(material.Fy > 0)) throw new ArgumentException($"Material '{material.Name}' has no yield stress.", nameof(material));
        var checks = new List<DesignCheck>();
        DesignCheck axial = d.Pu >= 0
            ? Compression(section, material, d.Pu, d.Lcx, d.Lcy)
            : Tension(section, material, -d.Pu);
        checks.Add(axial);
        var fx = Flexure(section, material, d.Mux, d.Lb, d.Cb);
        var fyc = FlexureMinor(section, material, d.Muy);
        checks.Add(fx);
        if (d.Muy != 0) checks.Add(fyc);
        checks.Add(Shear(section, material, d.Vu));
        checks.Add(Combined(d.Pu, axial.Capacity, d.Mux, fx.Capacity, d.Muy, fyc.Capacity));
        return new SteelMemberCheck(checks);
    }
}
