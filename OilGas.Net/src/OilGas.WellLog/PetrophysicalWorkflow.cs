using OilGas.Numerics;

namespace OilGas.WellLog;

/// <summary>Porosity method used by the workflow.</summary>
public enum PorosityMethod { NeutronDensity, Density, SonicWyllie, SonicRaymerHuntGardner }

/// <summary>Parameters of the deterministic petrophysical workflow. NaN GR endpoints are auto-picked (P5/P95).</summary>
public sealed record PetrophysicalOptions
{
    public string[] GrAliases { get; init; } = ["GR", "SGR", "GRC", "CGR", "GR_EDTC"];
    public string[] RhobAliases { get; init; } = ["RHOB", "RHOZ", "DEN", "ZDEN"];
    public string[] NphiAliases { get; init; } = ["NPHI", "TNPH", "NPOR", "CNC"];
    public string[] RtAliases { get; init; } = ["RT", "ILD", "LLD", "RD", "AT90", "RDEP"];
    public string[] DtAliases { get; init; } = ["DT", "DTC", "AC", "DTCO"];

    public double GrCleanApi { get; init; } = double.NaN;
    public double GrShaleApi { get; init; } = double.NaN;
    public VshMethod VshMethod { get; init; } = VshMethod.LarionovTertiary;
    public PorosityMethod PorosityMethod { get; init; } = PorosityMethod.NeutronDensity;
    public double RhoMatrixGcc { get; init; } = 2.65;
    public double RhoFluidGcc { get; init; } = 1.0;
    public double DtMatrixUsPerFt { get; init; } = 55.5;
    public double DtFluidUsPerFt { get; init; } = 189;
    /// <summary>Total porosity of shale used for the effective-porosity correction.</summary>
    public double PhiShale { get; init; } = 0.0;

    public SaturationModel SaturationModel { get; init; } = SaturationModel.Indonesia;
    public double RwOhmM { get; init; } = 0.05;
    /// <summary>Temperature (°C) at which <see cref="RwOhmM"/> is quoted. NaN = Rw already at formation temperature.</summary>
    public double RwTemperatureC { get; init; } = double.NaN;
    public double SurfaceTemperatureC { get; init; } = 27;
    /// <summary>Geothermal gradient in °C per depth unit of the index curve (e.g. 0.03 °C/m).</summary>
    public double GeothermalGradientCPerDepthUnit { get; init; } = 0.03;
    public double RshOhmM { get; init; } = 4.0;
    public double A { get; init; } = 1.0;
    public double M { get; init; } = 2.0;
    public double N { get; init; } = 2.0;
    /// <summary>Cation exchange per pore volume for Waxman-Smits (meq/cc) per unit Vsh.</summary>
    public double QvShale { get; init; } = 0.5;

    public PayCutoffs Cutoffs { get; init; } = new();
    /// <summary>Irreducible water saturation used for permeability when the zone is above transition (Swi = max(Sw, SwiMin)).</summary>
    public double SwiMin { get; init; } = 0.1;
    /// <summary>Pay zones thinner than this (depth units) are not reported in <see cref="PetrophysicalResult.PayZones"/>.</summary>
    public double MinPayZoneThickness { get; init; } = 1.5;
    /// <summary>Exclude coal-flagged samples (ρb &lt; 1.9 g/cc) from net reservoir and pay.</summary>
    public bool ExcludeCoal { get; init; } = true;
    public double Top { get; init; } = double.NegativeInfinity;
    public double Bottom { get; init; } = double.PositiveInfinity;
}

/// <summary>Result of <see cref="PetrophysicalWorkflow.Run"/>.</summary>
public sealed record PetrophysicalResult(
    double[] Depth, double[] Vsh, double[] PhiTotal, double[] PhiEffective, double[] Sw, double[] PermeabilityMd,
    double[] BulkVolumeWater, Lithology[] Lithology, bool[] NetReservoir, bool[] NetPay,
    PaySummary Summary, IReadOnlyList<Zone> PayZones, double GrCleanApi, double GrShaleApi)
{
    /// <summary>Copy the computed curves into a <see cref="WellLogData"/> (VSH, PHIT, PHIE, SW, PERM, BVW, LITH, RES_FLAG, PAY_FLAG).</summary>
    public void AppendTo(WellLogData data)
    {
        data.AddCurve("VSH", "v/v", Vsh, "Shale volume");
        data.AddCurve("PHIT", "v/v", PhiTotal, "Total porosity");
        data.AddCurve("PHIE", "v/v", PhiEffective, "Effective porosity");
        data.AddCurve("SW", "v/v", Sw, "Water saturation");
        data.AddCurve("PERM", "mD", PermeabilityMd, "Permeability (Timur)");
        data.AddCurve("BVW", "v/v", BulkVolumeWater, "Bulk volume water");
        data.AddCurve("LITH", "", Lithology.Select(l => (double)(int)l).ToArray(), "Lithology code");
        data.AddCurve("RES_FLAG", "", NetReservoir.Select(b => b ? 1.0 : 0).ToArray(), "Net reservoir flag");
        data.AddCurve("PAY_FLAG", "", NetPay.Select(b => b ? 1.0 : 0).ToArray(), "Net pay flag");
    }
}

/// <summary>
/// Deterministic quick-look petrophysical interpretation:
/// GR → Vsh; density/neutron/sonic → porosity (with gas correction); Rw temperature correction (Arps);
/// saturation (Archie/Simandoux/Indonesia/Waxman-Smits); Timur permeability; lithology; cutoffs → net pay summary.
/// </summary>
public static class PetrophysicalWorkflow
{
    public static PetrophysicalResult Run(WellLogData data, PetrophysicalOptions? options = null)
    {
        var o = options ?? new PetrophysicalOptions();
        var depth = data.Depth;
        int n = depth.Length;
        var gr = data.FindCurve(o.GrAliases)?.Values ?? throw new InvalidOperationException("Gamma-ray curve not found.");
        var rhob = data.FindCurve(o.RhobAliases)?.Values;
        var nphiRaw = data.FindCurve(o.NphiAliases)?.Values;
        var rt = data.FindCurve(o.RtAliases)?.Values ?? throw new InvalidOperationException("Deep resistivity curve not found.");
        var dt = data.FindCurve(o.DtAliases)?.Values;

        double[]? nphi = null;
        if (nphiRaw != null)
        {
            // accept NPHI in % (pu) or fraction
            var s = nphiRaw.Where(double.IsFinite).ToArray();
            bool percent = s.Length > 0 && Stats.Percentile(s, 50) > 1.5;
            nphi = percent ? nphiRaw.Select(v => v / 100).ToArray() : nphiRaw;
        }

        double grClean = o.GrCleanApi, grShale = o.GrShaleApi;
        if (double.IsNaN(grClean) || double.IsNaN(grShale))
        {
            var valid = gr.Where(double.IsFinite).ToArray();
            if (double.IsNaN(grClean)) grClean = Stats.Percentile(valid, 5);
            if (double.IsNaN(grShale)) grShale = Stats.Percentile(valid, 95);
        }

        var vsh = ShaleVolume.FromGammaRay(gr, grClean, grShale, o.VshMethod);
        var phit = new double[n];
        var phie = new double[n];
        var sw = new double[n];
        var perm = new double[n];
        var bvw = new double[n];
        var method = o.PorosityMethod;
        if (method == PorosityMethod.NeutronDensity && (rhob == null || nphi == null)) method = rhob != null ? PorosityMethod.Density : PorosityMethod.SonicWyllie;
        if (method is PorosityMethod.Density && rhob == null) throw new InvalidOperationException("Density curve not found.");
        if (method is PorosityMethod.SonicWyllie or PorosityMethod.SonicRaymerHuntGardner && dt == null) throw new InvalidOperationException("Sonic curve not found.");

        bool tempCorrect = !double.IsNaN(o.RwTemperatureC);
        for (int i = 0; i < n; i++)
        {
            double p = method switch
            {
                PorosityMethod.Density => Porosity.Density(rhob![i], o.RhoMatrixGcc, o.RhoFluidGcc),
                PorosityMethod.SonicWyllie => Porosity.SonicWyllie(dt![i], o.DtMatrixUsPerFt, o.DtFluidUsPerFt),
                PorosityMethod.SonicRaymerHuntGardner => Porosity.SonicRaymerHuntGardner(dt![i], o.DtMatrixUsPerFt, o.DtFluidUsPerFt),
                _ => Porosity.NeutronDensity(nphi![i], Porosity.Density(rhob![i], o.RhoMatrixGcc, o.RhoFluidGcc)),
            };
            p = double.IsNaN(p) ? double.NaN : System.Math.Clamp(p, 0, 0.5);
            phit[i] = p;
            phie[i] = double.IsNaN(p) || double.IsNaN(vsh[i]) ? double.NaN : System.Math.Clamp(p - vsh[i] * o.PhiShale, 0, 0.5);

            double rw = o.RwOhmM;
            if (tempCorrect)
            {
                double tf = WaterResistivity.FormationTemperature(o.SurfaceTemperatureC, o.GeothermalGradientCPerDepthUnit, depth[i]);
                rw = WaterResistivity.ArpsCelsius(o.RwOhmM, o.RwTemperatureC, tf);
            }
            double phiSat = phie[i];
            double s = double.IsNaN(phiSat) || double.IsNaN(rt[i]) ? double.NaN
                : phiSat <= 0.005 ? 1
                : Saturation.Compute(o.SaturationModel, rt[i], phiSat, vsh[i], rw, o.RshOhmM, o.A, o.M, o.N, o.QvShale * vsh[i]);
            sw[i] = s;
            bvw[i] = phiSat * s;
            double swi = System.Math.Max(s, o.SwiMin);
            perm[i] = double.IsNaN(s) || phiSat <= 0 ? 0 : Permeability.Timur(phiSat, swi);
        }

        var lith = LithologyClassifier.Classify(vsh, rhob ?? Array.Empty<double>(), nphi ?? Array.Empty<double>(), rhoMatrix: o.RhoMatrixGcc);
        if (o.ExcludeCoal)
            for (int i = 0; i < n; i++)
                if (lith[i] == Lithology.Coal) { phie[i] = 0; sw[i] = 1; perm[i] = 0; bvw[i] = 0; }
        var (res, pay) = NetPay.Flag(vsh, phie, sw, o.Cutoffs);
        var summary = NetPay.Summarize(depth, vsh, phie, sw, o.Cutoffs, o.Top, o.Bottom);
        var zones = Zonation.FromFlags(depth, pay, o.MinPayZoneThickness, "Pay");
        return new PetrophysicalResult(depth, vsh, phit, phie, sw, perm, bvw, lith, res, pay, summary, zones, grClean, grShale);
    }
}
