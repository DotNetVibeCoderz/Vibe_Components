namespace OilGas.Drilling;

/// <summary>A named key point on a planned well path (KOP, EOB, start of drop, landing point, TD...).</summary>
public readonly record struct PlanKeyPoint(string Name, double MdFt, double TvdFt, double IncDeg, double DisplacementFt);

/// <summary>Result of a trajectory plan: computed stations (minimum curvature) and key points.</summary>
public sealed record WellPlan(string Type, SurveyStation[] Stations, PlanKeyPoint[] KeyPoints, double HoldInclinationDeg)
{
    /// <summary>Total measured depth of the plan, ft.</summary>
    public double TotalMdFt => Stations.Length == 0 ? 0 : Stations[^1].MdFt;
}

/// <summary>
/// 2D well trajectory planning (Bourgoyne et al., Applied Drilling Engineering ch. 8): J-type build-and-hold,
/// S-type build-hold-drop and horizontal wells with landing. Generates stations at a constant MD interval in the target azimuth plane.
/// </summary>
public static class TrajectoryPlanner
{
    /// <summary>Radius of curvature (ft) for a build rate in deg/100 ft: R = 18000/(π·BUR).</summary>
    public static double RadiusFromBuildRate(double buildRateDegPer100Ft) => 18000.0 / (Math.PI * buildRateDegPer100Ft);

    /// <summary>
    /// Solves the tangent-to-arc problem: given total curvature radius R (build + drop radii), vertical drop below KOP (b) and
    /// displacement (x), returns tangent inclination θ (rad) and hold length L with b·sinθ − (x−R)·cosθ = R.
    /// </summary>
    internal static (double theta, double hold) SolveTangent(double radius, double verticalFt, double displacementFt)
    {
        double a = displacementFt - radius, b = verticalFt;
        double rho = Math.Sqrt(a * a + b * b);
        if (rho < radius) throw new ArgumentException("Target cannot be reached with this build rate (target inside the build circle).");
        double phi = Math.Atan2(a, b);
        double theta = phi + Math.Asin(radius / rho);
        double hold = Math.Sqrt(Math.Max(rho * rho - radius * radius, 0));
        return (theta, hold);
    }

    /// <summary>
    /// J-type (build-and-hold) well: vertical to KOP, build at constant rate to the hold angle, hold to target.
    /// </summary>
    /// <param name="kopTvdFt">Kick-off point depth, ft.</param>
    /// <param name="buildRateDegPer100Ft">Build-up rate, deg/100 ft.</param>
    /// <param name="targetTvdFt">Target TVD, ft.</param>
    /// <param name="targetDisplacementFt">Horizontal displacement to target, ft.</param>
    /// <param name="targetAzimuthDeg">Target azimuth, deg.</param>
    /// <param name="stepFt">Station spacing, ft.</param>
    public static WellPlan BuildAndHold(double kopTvdFt, double buildRateDegPer100Ft, double targetTvdFt, double targetDisplacementFt,
        double targetAzimuthDeg, double stepFt = 100)
    {
        double r = RadiusFromBuildRate(buildRateDegPer100Ft);
        var (theta, hold) = SolveTangent(r, targetTvdFt - kopTvdFt, targetDisplacementFt);
        double thetaDeg = theta * DirMath.Rad2Deg;
        double mdEob = kopTvdFt + thetaDeg / buildRateDegPer100Ft * 100.0;
        double mdTd = mdEob + hold;
        var segs = new List<(double md, double inc)> { (0, 0), (kopTvdFt, 0), (mdEob, thetaDeg), (mdTd, thetaDeg) };
        var st = Generate(segs, targetAzimuthDeg, stepFt);
        var kp = new[]
        {
            Key("KOP", st, kopTvdFt), Key("EOB", st, mdEob), Key("Target", st, mdTd),
        };
        return new WellPlan("J-type (build-hold)", st, kp, thetaDeg);
    }

    /// <summary>
    /// S-type well: vertical to KOP, build, hold, then drop back to vertical at <paramref name="dropEndTvdFt"/> (defaults to target TVD),
    /// with an optional vertical section down to the target.
    /// </summary>
    public static WellPlan BuildHoldDrop(double kopTvdFt, double buildRateDegPer100Ft, double dropRateDegPer100Ft,
        double targetTvdFt, double targetDisplacementFt, double targetAzimuthDeg, double? dropEndTvdFt = null, double stepFt = 100)
    {
        double r1 = RadiusFromBuildRate(buildRateDegPer100Ft), r2 = RadiusFromBuildRate(dropRateDegPer100Ft);
        double endTvd = dropEndTvdFt ?? targetTvdFt;
        var (theta, hold) = SolveTangent(r1 + r2, endTvd - kopTvdFt, targetDisplacementFt);
        double thetaDeg = theta * DirMath.Rad2Deg;
        double mdEob = kopTvdFt + thetaDeg / buildRateDegPer100Ft * 100.0;
        double mdSod = mdEob + hold;
        double mdEod = mdSod + thetaDeg / dropRateDegPer100Ft * 100.0;
        double mdTd = mdEod + (targetTvdFt - endTvd);
        var segs = new List<(double md, double inc)> { (0, 0), (kopTvdFt, 0), (mdEob, thetaDeg), (mdSod, thetaDeg), (mdEod, 0) };
        if (mdTd > mdEod + 1e-6) segs.Add((mdTd, 0));
        var st = Generate(segs, targetAzimuthDeg, stepFt);
        var kp = new[]
        {
            Key("KOP", st, kopTvdFt), Key("EOB", st, mdEob), Key("SOD", st, mdSod), Key("EOD", st, mdEod), Key("Target", st, Math.Max(mdTd, mdEod)),
        };
        return new WellPlan("S-type (build-hold-drop)", st, kp, thetaDeg);
    }

    /// <summary>
    /// Horizontal well: vertical to KOP, build to 90° landing at <paramref name="landingTvdFt"/> and drill a lateral.
    /// If the vertical distance KOP→landing exceeds the build radius, a build-hold-build profile is used with a tangent
    /// at <paramref name="tangentIncDeg"/>. If <paramref name="kopTvdFt"/> is null, a single-arc profile is used (KOP = landing − R).
    /// </summary>
    public static WellPlan Horizontal(double? kopTvdFt, double buildRateDegPer100Ft, double landingTvdFt, double lateralLengthFt,
        double azimuthDeg, double tangentIncDeg = 45, double stepFt = 100)
    {
        double r = RadiusFromBuildRate(buildRateDegPer100Ft);
        double kop = kopTvdFt ?? landingTvdFt - r;
        if (kop < 0) throw new ArgumentException("Build rate too low for the landing depth.");
        double dv = landingTvdFt - kop;
        if (dv < r - 1e-6) throw new ArgumentException("KOP too deep: landing TVD minus KOP is smaller than the build radius.");
        var segs = new List<(double md, double inc)> { (0, 0), (kop, 0) };
        var names = new List<(string, double)> { ("KOP", kop) };
        double md;
        if (dv - r < 1e-6)
        {
            md = kop + 90.0 / buildRateDegPer100Ft * 100;
            segs.Add((md, 90));
        }
        else
        {
            // build to θt, hold L, build to 90: R sinθ + L cosθ + R(1 − sinθ) = dv  →  L = (dv − R)/cosθ
            double th = tangentIncDeg;
            double hold = (dv - r) / Math.Cos(th * DirMath.Deg2Rad);
            double eob1 = kop + th / buildRateDegPer100Ft * 100;
            segs.Add((eob1, th)); names.Add(("EOB1", eob1));
            double sob2 = eob1 + hold;
            segs.Add((sob2, th)); names.Add(("SOB2", sob2));
            md = sob2 + (90 - th) / buildRateDegPer100Ft * 100;
            segs.Add((md, 90));
        }
        names.Add(("Landing", md));
        double td = md + lateralLengthFt;
        segs.Add((td, 90));
        names.Add(("TD", td));
        var st = Generate(segs, azimuthDeg, stepFt);
        var kp = new PlanKeyPoint[names.Count];
        for (int i = 0; i < kp.Length; i++) kp[i] = Key(names[i].Item1, st, names[i].Item2);
        return new WellPlan("Horizontal", st, kp, 90);
    }

    /// <summary>Generate stations from piecewise-linear inclination vs MD control points (constant curvature segments).</summary>
    public static SurveyStation[] Generate(IReadOnlyList<(double md, double inc)> controls, double azimuthDeg, double stepFt)
    {
        var inputs = new List<SurveyInput>();
        for (int s = 0; s < controls.Count; s++)
        {
            if (s == 0) { inputs.Add(new SurveyInput(controls[0].md, controls[0].inc, azimuthDeg)); continue; }
            var (m0, i0) = controls[s - 1]; var (m1, i1) = controls[s];
            if (m1 - m0 < 1e-9) continue;
            int n = Math.Max(1, (int)Math.Ceiling((m1 - m0) / stepFt));
            for (int k = 1; k <= n; k++)
            {
                double f = (double)k / n;
                inputs.Add(new SurveyInput(m0 + f * (m1 - m0), i0 + f * (i1 - i0), azimuthDeg));
            }
        }
        return Survey.Compute(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(inputs), SurveyMethod.MinimumCurvature, azimuthDeg, 0);
    }

    private static PlanKeyPoint Key(string name, SurveyStation[] st, double md)
    {
        var s = Survey.InterpolateAtMd(st, md, st.Length > 0 ? st[^1].AziDeg : 0);
        return new PlanKeyPoint(name, md, s.TvdFt, s.IncDeg, s.ClosureFt);
    }
}
