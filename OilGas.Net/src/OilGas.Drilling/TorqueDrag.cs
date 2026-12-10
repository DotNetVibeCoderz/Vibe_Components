namespace OilGas.Drilling;

/// <summary>A drill string component (listed from the bit upward). Weight is the nominal air weight in lb/ft.</summary>
public sealed record StringComponent(string Name, double LengthFt, double OdIn, double IdIn, double WeightLbPerFt)
{
    /// <summary>Internal capacity, bbl/ft.</summary>
    public double CapacityBblPerFt => IdIn * IdIn / 1029.4;
    /// <summary>Closed-end displacement, bbl/ft.</summary>
    public double ClosedDisplacementBblPerFt => OdIn * OdIn / 1029.4;
}

/// <summary>Drill string definition: components from the bit upward. The top component is extended to surface if the string is shorter than bit depth.</summary>
public sealed record DrillString(IReadOnlyList<StringComponent> Components)
{
    /// <summary>Total length, ft.</summary>
    public double LengthFt { get { double s = 0; foreach (var c in Components) s += c.LengthFt; return s; } }

    /// <summary>Component at a distance above the bit (ft). Top component returned beyond the string length.</summary>
    public StringComponent AtDistanceFromBit(double distFt)
    {
        double acc = 0;
        foreach (var c in Components)
        {
            acc += c.LengthFt;
            if (distFt < acc) return c;
        }
        return Components[^1];
    }

    /// <summary>Air weight (lbf) and length-weighted OD (in) of the string between two distances above the bit (d1 &lt; d2).</summary>
    public (double WeightLbf, double MeanOdIn) Segment(double d1, double d2)
    {
        double acc = 0, w = 0, od = 0;
        for (int i = 0; i < Components.Count; i++)
        {
            var c = Components[i];
            double top = i == Components.Count - 1 ? double.MaxValue : acc + c.LengthFt;
            double lo = Math.Max(d1, acc), hi = Math.Min(d2, top);
            if (hi > lo) { w += (hi - lo) * c.WeightLbPerFt; od += (hi - lo) * c.OdIn; }
            acc = top;
            if (acc >= d2) break;
        }
        double len = d2 - d1;
        return (w, len > 0 ? od / len : Components[0].OdIn);
    }

    /// <summary>Total internal volume for a given bit depth (bbl).</summary>
    public double InternalVolumeBbl(double bitDepthFt)
    {
        double v = 0, acc = 0;
        for (int i = 0; i < Components.Count; i++)
        {
            var c = Components[i];
            double len = i == Components.Count - 1 ? Math.Max(0, bitDepthFt - acc) : Math.Min(c.LengthFt, Math.Max(0, bitDepthFt - acc));
            v += len * c.CapacityBblPerFt;
            acc += len;
        }
        return v;
    }

    /// <summary>A typical BHA + drill pipe string: 8" DC, 5" HWDP and 5" 19.5 ppf DP.</summary>
    public static DrillString Typical() => new([
        new StringComponent("Drill collars 8in", 540, 8.0, 2.8125, 150),
        new StringComponent("HWDP 5in", 900, 5.0, 3.0, 49.3),
        new StringComponent("Drill pipe 5in 19.5ppf", 20000, 5.0, 4.276, 21.9),
    ]);
}

/// <summary>Buoyancy helper.</summary>
public static class Buoyancy
{
    /// <summary>Steel density, ppg.</summary>
    public const double SteelDensityPpg = 65.5;

    /// <summary>Buoyancy factor BF = 1 − ρ_mud/ρ_steel.</summary>
    public static double Factor(double mudWeightPpg) => 1.0 - mudWeightPpg / SteelDensityPpg;
}

/// <summary>Torque &amp; drag operation modes.</summary>
public enum TdOperation
{
    /// <summary>Pulling out of hole (POOH): friction adds to tension.</summary>
    TripOut,
    /// <summary>Running in hole (RIH): friction opposes weight.</summary>
    TripIn,
    /// <summary>Rotating off bottom: no axial drag, torque from side forces.</summary>
    RotatingOffBottom,
    /// <summary>Rotating on bottom (drilling) with WOB and torque on bit.</summary>
    Drilling,
}

/// <summary>Axial load and torque profile for one operation (arrays from surface down to the bit).</summary>
public sealed record TdProfile(TdOperation Operation, double[] MdFt, double[] AxialLoadKlbf, double[] TorqueKftLbf, double[] NormalForceLbfPerFt)
{
    /// <summary>Surface hookload including block weight, klbf.</summary>
    public double SurfaceHookloadKlbf { get; init; }
    /// <summary>Surface torque, kft-lbf.</summary>
    public double SurfaceTorqueKftLbf => TorqueKftLbf.Length > 0 ? TorqueKftLbf[0] : 0;
}

/// <summary>Torque &amp; drag results for all operations.</summary>
public sealed record TorqueDragResult(TdProfile TripOut, TdProfile TripIn, TdProfile RotatingOffBottom, TdProfile Drilling,
    double BuoyancyFactor, double FreeRotatingWeightKlbf);

/// <summary>Input options for the torque &amp; drag model.</summary>
public sealed record TorqueDragOptions(
    double MudWeightPpg,
    double CasedHoleFriction = 0.20,
    double OpenHoleFriction = 0.30,
    double CasingShoeMdFt = 0,
    double WeightOnBitKlbf = 25,
    double TorqueOnBitKftLbf = 3,
    double BlockWeightKlbf = 50,
    double ElementLengthFt = 30);

/// <summary>
/// Soft-string torque and drag model (Johancsik, Friesen &amp; Dawson, SPE 11380, 1984). Elements are integrated from bit to surface:
/// N = √[(F·Δα·sinθ̄)² + (F·Δθ − W·sinθ̄)²], ΔF = W·cosθ̄ ± μN, ΔM = μ·N·r.
/// </summary>
public static class TorqueDrag
{
    /// <summary>Run all four standard operations for a string at bit depth along the given survey.</summary>
    public static TorqueDragResult Run(ReadOnlySpan<SurveyStation> survey, DrillString drillString, double bitDepthFt, TorqueDragOptions options)
    {
        var tout = Compute(survey, drillString, bitDepthFt, options, TdOperation.TripOut);
        var tin = Compute(survey, drillString, bitDepthFt, options, TdOperation.TripIn);
        var rot = Compute(survey, drillString, bitDepthFt, options, TdOperation.RotatingOffBottom);
        var drl = Compute(survey, drillString, bitDepthFt, options, TdOperation.Drilling);
        return new TorqueDragResult(tout, tin, rot, drl, Buoyancy.Factor(options.MudWeightPpg), rot.AxialLoadKlbf[0]);
    }

    /// <summary>Compute the load/torque profile for one operation.</summary>
    public static TdProfile Compute(ReadOnlySpan<SurveyStation> survey, DrillString drillString, double bitDepthFt, TorqueDragOptions o, TdOperation op)
    {
        double bf = Buoyancy.Factor(o.MudWeightPpg);
        int n = Math.Max(1, (int)Math.Ceiling(bitDepthFt / o.ElementLengthFt));
        double dl = bitDepthFt / n;
        var md = new double[n + 1];
        var load = new double[n + 1];
        var torque = new double[n + 1];
        var nf = new double[n + 1];
        // directions at nodes
        var inc = new double[n + 1]; var azi = new double[n + 1];
        for (int k = 0; k <= n; k++)
        {
            md[k] = k * dl;
            var s = Survey.InterpolateAtMd(survey, md[k]);
            inc[k] = s.IncDeg * DirMath.Deg2Rad; azi[k] = s.AziDeg * DirMath.Deg2Rad;
        }
        double F = op == TdOperation.Drilling ? -o.WeightOnBitKlbf * 1000 : 0; // tension positive
        double M = op == TdOperation.Drilling ? o.TorqueOnBitKftLbf * 1000 : 0;
        load[n] = F; torque[n] = M;
        for (int k = n; k >= 1; k--)
        {
            double mid = 0.5 * (md[k] + md[k - 1]);
            var (wAir, odIn) = drillString.Segment(bitDepthFt - md[k], bitDepthFt - md[k - 1]);
            double w = wAir * bf;
            double th = 0.5 * (inc[k] + inc[k - 1]);
            double dth = inc[k] - inc[k - 1]; // build positive (inclination increasing with depth)
            double dal = DirMath.DeltaAzi(azi[k - 1] * DirMath.Rad2Deg, azi[k] * DirMath.Rad2Deg) * DirMath.Deg2Rad;
            if (Math.Max(inc[k], inc[k - 1]) < 1e-4) dal = 0;
            double sinT = Math.Sin(th);
            double a = F * dal * sinT, b = F * dth - w * sinT;
            double nForce = Math.Sqrt(a * a + b * b);
            double mu = mid <= o.CasingShoeMdFt ? o.CasedHoleFriction : o.OpenHoleFriction;
            double drag = mu * nForce;
            F += w * Math.Cos(th);
            switch (op)
            {
                case TdOperation.TripOut: F += drag; break;
                case TdOperation.TripIn: F -= drag; break;
                default: M += drag * odIn / 24.0; break; // r = OD/2 in → ft
            }
            load[k - 1] = F; torque[k - 1] = M; nf[k - 1] = nForce / dl;
        }
        nf[n] = nf[n - 1];
        for (int k = 0; k <= n; k++) { load[k] /= 1000; torque[k] /= 1000; }
        return new TdProfile(op, md, load, torque, nf) { SurfaceHookloadKlbf = load[0] + o.BlockWeightKlbf };
    }

    /// <summary>
    /// Back-calculate an effective friction factor (bisection) so the computed trip-out hookload matches a measured value.
    /// </summary>
    public static double CalibrateFriction(ReadOnlySpan<SurveyStation> survey, DrillString drillString, double bitDepthFt, TorqueDragOptions o,
        double measuredPickupHookloadKlbf)
    {
        double lo = 0, hi = 1;
        var arr = survey.ToArray();
        for (int it = 0; it < 50; it++)
        {
            double mid = 0.5 * (lo + hi);
            var p = Compute(arr, drillString, bitDepthFt, o with { CasedHoleFriction = mid, OpenHoleFriction = mid }, TdOperation.TripOut);
            if (p.SurfaceHookloadKlbf < measuredPickupHookloadKlbf) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }
}
