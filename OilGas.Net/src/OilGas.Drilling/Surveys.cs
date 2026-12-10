namespace OilGas.Drilling;

/// <summary>A raw survey measurement: measured depth (ft), inclination (deg) and azimuth (deg, from grid/true north).</summary>
public readonly record struct SurveyInput(double MdFt, double IncDeg, double AziDeg);

/// <summary>
/// A computed survey station: position relative to the wellhead (TVD down, North, East in ft),
/// dogleg severity (deg/100 ft) and vertical section along the plane azimuth.
/// </summary>
public readonly record struct SurveyStation(
    double MdFt, double IncDeg, double AziDeg,
    double TvdFt, double NorthFt, double EastFt,
    double DlsDegPer100Ft, double VerticalSectionFt)
{
    /// <summary>Horizontal closure distance from the wellhead, ft.</summary>
    public double ClosureFt => Math.Sqrt(NorthFt * NorthFt + EastFt * EastFt);

    /// <summary>Closure azimuth, deg [0, 360).</summary>
    public double ClosureAziDeg => DirMath.NormAzi(Math.Atan2(EastFt, NorthFt) * DirMath.Rad2Deg);
}

/// <summary>Survey calculation methods.</summary>
public enum SurveyMethod
{
    /// <summary>Minimum curvature (industry standard, SPE/ISCWSA).</summary>
    MinimumCurvature,
    /// <summary>Tangential method (uses lower station angles only; least accurate).</summary>
    Tangential,
    /// <summary>Balanced tangential method.</summary>
    BalancedTangential,
    /// <summary>Average angle method.</summary>
    AverageAngle,
    /// <summary>Radius of curvature method.</summary>
    RadiusOfCurvature,
}

internal static class DirMath
{
    public const double Deg2Rad = Math.PI / 180.0;
    public const double Rad2Deg = 180.0 / Math.PI;

    public static double NormAzi(double deg)
    {
        deg %= 360.0;
        return deg < 0 ? deg + 360.0 : deg;
    }

    /// <summary>Signed smallest azimuth change a2 − a1 in (−180, 180].</summary>
    public static double DeltaAzi(double a1, double a2)
    {
        double d = (a2 - a1) % 360.0;
        if (d > 180) d -= 360;
        else if (d <= -180) d += 360;
        return d;
    }

    /// <summary>Dogleg angle (rad) between two (inc, azi) directions in radians.</summary>
    public static double Dogleg(double i1, double a1, double i2, double a2)
    {
        double c = Math.Cos(i2 - i1) - Math.Sin(i1) * Math.Sin(i2) * (1 - Math.Cos(a2 - a1));
        return Math.Acos(Math.Clamp(c, -1.0, 1.0));
    }

    /// <summary>Minimum-curvature ratio factor RF = 2/β · tan(β/2).</summary>
    public static double RatioFactor(double dl) => dl < 1e-7 ? 1.0 + dl * dl / 12.0 : 2.0 / dl * Math.Tan(dl / 2.0);

    public static (double x, double y, double z) Tangent(double inc, double azi) =>
        (Math.Sin(inc) * Math.Cos(azi), Math.Sin(inc) * Math.Sin(azi), Math.Cos(inc));
}

/// <summary>
/// Directional survey computations: minimum curvature (Zaremba / Taylor &amp; Mason), tangential, balanced tangential,
/// average angle and radius-of-curvature methods, plus minimum-curvature interpolation at any measured depth.
/// </summary>
public static class Survey
{
    /// <summary>Compute station coordinates from raw survey measurements. The first station is the tie-in (default at wellhead 0,0,0 with TVD = MD).</summary>
    /// <param name="inputs">Surveys sorted by increasing MD.</param>
    /// <param name="method">Calculation method.</param>
    /// <param name="vsAzimuthDeg">Vertical section plane azimuth, deg.</param>
    /// <param name="tieTvdFt">TVD of the first station (defaults to its MD when null, i.e. vertical above).</param>
    /// <param name="tieNorthFt">North offset of the first station.</param>
    /// <param name="tieEastFt">East offset of the first station.</param>
    public static SurveyStation[] Compute(ReadOnlySpan<SurveyInput> inputs, SurveyMethod method = SurveyMethod.MinimumCurvature,
        double vsAzimuthDeg = 0, double? tieTvdFt = null, double tieNorthFt = 0, double tieEastFt = 0)
    {
        if (inputs.Length == 0) return [];
        var r = new SurveyStation[inputs.Length];
        double vsA = vsAzimuthDeg * DirMath.Deg2Rad, cvs = Math.Cos(vsA), svs = Math.Sin(vsA);
        double tvd = tieTvdFt ?? inputs[0].MdFt, n = tieNorthFt, e = tieEastFt;
        r[0] = new SurveyStation(inputs[0].MdFt, inputs[0].IncDeg, DirMath.NormAzi(inputs[0].AziDeg), tvd, n, e, 0, n * cvs + e * svs);
        for (int k = 1; k < inputs.Length; k++)
        {
            var s1 = inputs[k - 1]; var s2 = inputs[k];
            double dmd = s2.MdFt - s1.MdFt;
            if (dmd < 0) throw new ArgumentException("Survey stations must be sorted by increasing MD.", nameof(inputs));
            double i1 = s1.IncDeg * DirMath.Deg2Rad, i2 = s2.IncDeg * DirMath.Deg2Rad;
            double a1 = s1.AziDeg * DirMath.Deg2Rad, a2 = s2.AziDeg * DirMath.Deg2Rad;
            var (dn, de, dv) = Segment(method, dmd, i1, a1, i2, a2);
            n += dn; e += de; tvd += dv;
            double dl = DirMath.Dogleg(i1, a1, i2, a2);
            double dls = dmd > 0 ? dl * DirMath.Rad2Deg * 100.0 / dmd : 0;
            r[k] = new SurveyStation(s2.MdFt, s2.IncDeg, DirMath.NormAzi(s2.AziDeg), tvd, n, e, dls, n * cvs + e * svs);
        }
        return r;
    }

    /// <summary>Convenience overload taking parallel arrays of MD, inclination and azimuth.</summary>
    public static SurveyStation[] Compute(double[] mdFt, double[] incDeg, double[] aziDeg, SurveyMethod method = SurveyMethod.MinimumCurvature, double vsAzimuthDeg = 0)
    {
        var inp = new SurveyInput[mdFt.Length];
        for (int i = 0; i < inp.Length; i++) inp[i] = new SurveyInput(mdFt[i], incDeg[i], aziDeg[i]);
        return Compute(inp, method, vsAzimuthDeg);
    }

    /// <summary>Course increments (ΔN, ΔE, ΔTVD) between two stations for the selected method (angles in radians).</summary>
    public static (double dNorth, double dEast, double dTvd) Segment(SurveyMethod method, double dmd, double i1, double a1, double i2, double a2)
    {
        switch (method)
        {
            case SurveyMethod.Tangential:
                return (dmd * Math.Sin(i2) * Math.Cos(a2), dmd * Math.Sin(i2) * Math.Sin(a2), dmd * Math.Cos(i2));
            case SurveyMethod.BalancedTangential:
                return (dmd / 2 * (Math.Sin(i1) * Math.Cos(a1) + Math.Sin(i2) * Math.Cos(a2)),
                        dmd / 2 * (Math.Sin(i1) * Math.Sin(a1) + Math.Sin(i2) * Math.Sin(a2)),
                        dmd / 2 * (Math.Cos(i1) + Math.Cos(i2)));
            case SurveyMethod.AverageAngle:
            {
                double im = (i1 + i2) / 2, am = a1 + DirMath.DeltaAzi(a1 * DirMath.Rad2Deg, a2 * DirMath.Rad2Deg) * DirMath.Deg2Rad / 2;
                return (dmd * Math.Sin(im) * Math.Cos(am), dmd * Math.Sin(im) * Math.Sin(am), dmd * Math.Cos(im));
            }
            case SurveyMethod.RadiusOfCurvature:
            {
                double di = i2 - i1;
                double da = DirMath.DeltaAzi(a1 * DirMath.Rad2Deg, a2 * DirMath.Rad2Deg) * DirMath.Deg2Rad;
                double dv, dh;
                if (Math.Abs(di) < 1e-9) { dv = dmd * Math.Cos(i1); dh = dmd * Math.Sin(i1); }
                else { dv = dmd * (Math.Sin(i2) - Math.Sin(i1)) / di; dh = dmd * (Math.Cos(i1) - Math.Cos(i2)) / di; }
                double a2u = a1 + da;
                if (Math.Abs(da) < 1e-9) return (dh * Math.Cos(a1), dh * Math.Sin(a1), dv);
                return (dh * (Math.Sin(a2u) - Math.Sin(a1)) / da, dh * (Math.Cos(a1) - Math.Cos(a2u)) / da, dv);
            }
            default:
            {
                double dl = DirMath.Dogleg(i1, a1, i2, a2);
                double rf = DirMath.RatioFactor(dl);
                return (dmd / 2 * (Math.Sin(i1) * Math.Cos(a1) + Math.Sin(i2) * Math.Cos(a2)) * rf,
                        dmd / 2 * (Math.Sin(i1) * Math.Sin(a1) + Math.Sin(i2) * Math.Sin(a2)) * rf,
                        dmd / 2 * (Math.Cos(i1) + Math.Cos(i2)) * rf);
            }
        }
    }

    /// <summary>
    /// Interpolate a station at an arbitrary MD using the minimum-curvature arc between bracketing stations
    /// (spherical linear interpolation of the tangent vector). MD outside the survey is extrapolated tangentially.
    /// </summary>
    public static SurveyStation InterpolateAtMd(ReadOnlySpan<SurveyStation> stations, double mdFt, double vsAzimuthDeg = 0)
    {
        if (stations.Length == 0) throw new ArgumentException("Empty survey.", nameof(stations));
        double vsA = vsAzimuthDeg * DirMath.Deg2Rad;
        int hi = 1;
        if (mdFt > stations[0].MdFt)
        {
            int lo = 0, up = stations.Length - 1; // find first index with MD >= mdFt
            while (lo < up)
            {
                int mid = (lo + up) >> 1;
                if (stations[mid].MdFt < mdFt) lo = mid + 1; else up = mid;
            }
            hi = Math.Max(1, lo);
        }
        if (stations.Length == 1 || mdFt < stations[0].MdFt || mdFt > stations[^1].MdFt)
        {
            var b = mdFt < stations[0].MdFt ? stations[0] : stations[^1];
            double d = mdFt - b.MdFt;
            var (tx, ty, tz) = DirMath.Tangent(b.IncDeg * DirMath.Deg2Rad, b.AziDeg * DirMath.Deg2Rad);
            double nn = b.NorthFt + d * tx, ee = b.EastFt + d * ty;
            return new SurveyStation(mdFt, b.IncDeg, b.AziDeg, b.TvdFt + d * tz, nn, ee, b.DlsDegPer100Ft,
                nn * Math.Cos(vsA) + ee * Math.Sin(vsA));
        }
        var s1 = stations[hi - 1]; var s2 = stations[hi];
        double dmd = s2.MdFt - s1.MdFt;
        double i1 = s1.IncDeg * DirMath.Deg2Rad, a1 = s1.AziDeg * DirMath.Deg2Rad;
        double i2 = s2.IncDeg * DirMath.Deg2Rad, a2 = s2.AziDeg * DirMath.Deg2Rad;
        double dl = DirMath.Dogleg(i1, a1, i2, a2);
        double f = dmd > 0 ? (mdFt - s1.MdFt) / dmd : 0;
        var t1 = DirMath.Tangent(i1, a1); var t2 = DirMath.Tangent(i2, a2);
        double wx, wy, wz;
        if (dl < 1e-9)
        {
            wx = t1.x + f * (t2.x - t1.x); wy = t1.y + f * (t2.y - t1.y); wz = t1.z + f * (t2.z - t1.z);
        }
        else
        {
            double c1 = Math.Sin((1 - f) * dl) / Math.Sin(dl), c2 = Math.Sin(f * dl) / Math.Sin(dl);
            wx = c1 * t1.x + c2 * t2.x; wy = c1 * t1.y + c2 * t2.y; wz = c1 * t1.z + c2 * t2.z;
        }
        double len = Math.Sqrt(wx * wx + wy * wy + wz * wz);
        wx /= len; wy /= len; wz /= len;
        double inc = Math.Acos(Math.Clamp(wz, -1, 1));
        double azi = Math.Sqrt(wx * wx + wy * wy) < 1e-12 ? a1 : Math.Atan2(wy, wx);
        double sub = mdFt - s1.MdFt;
        double rf = DirMath.RatioFactor(dl * f);
        double nP = s1.NorthFt + sub / 2 * (t1.x + wx) * rf;
        double eP = s1.EastFt + sub / 2 * (t1.y + wy) * rf;
        double vP = s1.TvdFt + sub / 2 * (t1.z + wz) * rf;
        return new SurveyStation(mdFt, inc * DirMath.Rad2Deg, DirMath.NormAzi(azi * DirMath.Rad2Deg), vP, nP, eP,
            s2.DlsDegPer100Ft, nP * Math.Cos(vsA) + eP * Math.Sin(vsA));
    }

    /// <summary>Resample a computed survey at a constant MD step (ft) using minimum-curvature interpolation.</summary>
    public static SurveyStation[] Resample(ReadOnlySpan<SurveyStation> stations, double stepFt, double vsAzimuthDeg = 0)
    {
        if (stations.Length == 0) return [];
        double md0 = stations[0].MdFt, md1 = stations[^1].MdFt;
        int n = (int)Math.Ceiling((md1 - md0) / stepFt) + 1;
        var r = new SurveyStation[n];
        for (int i = 0; i < n; i++) r[i] = InterpolateAtMd(stations, Math.Min(md0 + i * stepFt, md1), vsAzimuthDeg);
        return r;
    }

    /// <summary>Interpolate MD at a given TVD (first crossing), by bisection on the minimum-curvature path. Returns NaN if never reached.</summary>
    public static double MdAtTvd(ReadOnlySpan<SurveyStation> stations, double tvdFt)
    {
        for (int k = 1; k < stations.Length; k++)
        {
            if ((stations[k - 1].TvdFt - tvdFt) * (stations[k].TvdFt - tvdFt) <= 0)
            {
                double lo = stations[k - 1].MdFt, hi = stations[k].MdFt;
                for (int it = 0; it < 60; it++)
                {
                    double mid = 0.5 * (lo + hi);
                    if ((InterpolateAtMd(stations, mid).TvdFt - tvdFt) * (stations[k - 1].TvdFt - tvdFt) > 0) lo = mid; else hi = mid;
                }
                return 0.5 * (lo + hi);
            }
        }
        return double.NaN;
    }
}
