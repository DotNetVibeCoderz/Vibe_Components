namespace OilGas.Drilling;

/// <summary>A well trajectory with its surface location (offsets in ft from a common local origin).</summary>
public sealed record WellTrajectory(string Name, SurveyStation[] Stations, double SurfaceNorthFt = 0, double SurfaceEastFt = 0, double SurfaceElevationFt = 0);

/// <summary>
/// Constant-ellipse (cone of uncertainty) error model: positional uncertainty radius r = SurfaceErrorFt + ErrorPer1000Ft · MD/1000.
/// A simplified substitute for ISCWSA error models suitable for screening.
/// </summary>
public sealed record ConeErrorModel(double SurfaceErrorFt = 5, double ErrorPer1000Ft = 5)
{
    /// <summary>Uncertainty radius at a measured depth, ft.</summary>
    public double RadiusFt(double mdFt) => SurfaceErrorFt + ErrorPer1000Ft * mdFt / 1000.0;
}

/// <summary>Clearance result at a reference-well depth.</summary>
public readonly record struct ClearancePoint(double ReferenceMdFt, double OffsetMdFt, double CenterToCenterFt, double SeparationFactor,
    double ReferenceTvdFt);

/// <summary>Anti-collision scan result: clearance profile, closest approach and the minimum separation factor.</summary>
public sealed record AntiCollisionResult(ClearancePoint[] Profile, ClearancePoint ClosestApproach, ClearancePoint MinimumSeparation)
{
    /// <summary>Risk class from the minimum separation factor (&lt;1 stop, 1–1.5 caution, ≥1.5 OK).</summary>
    public string RiskLevel => MinimumSeparation.SeparationFactor < 1 ? "STOP drilling (collision risk)" :
        MinimumSeparation.SeparationFactor < 1.5 ? "Caution (minor risk)" : "OK";
}

/// <summary>
/// Anti-collision: closest-approach (3D nearest point on the offset well polyline) scan, centre-to-centre distance and separation factor
/// SF = C-C / (r_ref + r_off) with a constant-ellipse cone error model.
/// </summary>
public static class AntiCollision
{
    /// <summary>Scan the reference well at <paramref name="stepFt"/> MD intervals against an offset well.</summary>
    public static AntiCollisionResult Scan(WellTrajectory reference, WellTrajectory offset, ConeErrorModel? errorModel = null, double stepFt = 50)
    {
        errorModel ??= new ConeErrorModel();
        var refSt = Survey.Resample(reference.Stations, stepFt);
        var off = Survey.Resample(offset.Stations, Math.Max(10, stepFt / 2));
        int m = off.Length;
        var ox = new double[m]; var oy = new double[m]; var oz = new double[m];
        for (int j = 0; j < m; j++)
        {
            ox[j] = offset.SurfaceNorthFt + off[j].NorthFt;
            oy[j] = offset.SurfaceEastFt + off[j].EastFt;
            oz[j] = off[j].TvdFt - offset.SurfaceElevationFt;
        }
        var profile = new ClearancePoint[refSt.Length];
        for (int i = 0; i < refSt.Length; i++)
        {
            double px = reference.SurfaceNorthFt + refSt[i].NorthFt, py = reference.SurfaceEastFt + refSt[i].EastFt, pz = refSt[i].TvdFt - reference.SurfaceElevationFt;
            double best = double.MaxValue, bestMd = 0;
            if (m == 1) { best = Dist(px, py, pz, ox[0], oy[0], oz[0]); bestMd = off[0].MdFt; }
            for (int j = 1; j < m; j++)
            {
                double ux = ox[j] - ox[j - 1], uy = oy[j] - oy[j - 1], uz = oz[j] - oz[j - 1];
                double l2 = ux * ux + uy * uy + uz * uz;
                double t = l2 > 0 ? ((px - ox[j - 1]) * ux + (py - oy[j - 1]) * uy + (pz - oz[j - 1]) * uz) / l2 : 0;
                t = Math.Clamp(t, 0, 1);
                double d = Dist(px, py, pz, ox[j - 1] + t * ux, oy[j - 1] + t * uy, oz[j - 1] + t * uz);
                if (d < best) { best = d; bestMd = off[j - 1].MdFt + t * (off[j].MdFt - off[j - 1].MdFt); }
            }
            double rr = errorModel.RadiusFt(refSt[i].MdFt) + errorModel.RadiusFt(bestMd);
            profile[i] = new ClearancePoint(refSt[i].MdFt, bestMd, best, rr > 0 ? best / rr : double.PositiveInfinity, refSt[i].TvdFt);
        }
        var closest = profile[0]; var minSf = profile[0];
        foreach (var p in profile)
        {
            if (p.CenterToCenterFt < closest.CenterToCenterFt) closest = p;
            if (p.SeparationFactor < minSf.SeparationFactor) minSf = p;
        }
        return new AntiCollisionResult(profile, closest, minSf);
    }

    /// <summary>Centre-to-centre distance between two wells at given MDs, ft.</summary>
    public static double CenterToCenter(WellTrajectory a, double mdA, WellTrajectory b, double mdB)
    {
        var sa = Survey.InterpolateAtMd(a.Stations, mdA);
        var sb = Survey.InterpolateAtMd(b.Stations, mdB);
        return Dist(a.SurfaceNorthFt + sa.NorthFt, a.SurfaceEastFt + sa.EastFt, sa.TvdFt - a.SurfaceElevationFt,
                    b.SurfaceNorthFt + sb.NorthFt, b.SurfaceEastFt + sb.EastFt, sb.TvdFt - b.SurfaceElevationFt);
    }

    private static double Dist(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        double dx = x2 - x1, dy = y2 - y1, dz = z2 - z1;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
