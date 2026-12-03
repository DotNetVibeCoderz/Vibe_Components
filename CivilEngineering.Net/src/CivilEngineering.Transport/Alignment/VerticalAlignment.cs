namespace CivilEngineering.Transport.Alignment;

/// <summary>Point of vertical intersection.</summary>
/// <param name="Station">Station in metres.</param>
/// <param name="Elevation">Elevation in metres.</param>
/// <param name="CurveLength">Horizontal length L of the symmetric parabolic curve centred on the PVI in metres (0 = no curve; must be 0 at the ends).</param>
public readonly record struct Pvi(double Station, double Elevation, double CurveLength = 0);

/// <summary>Crest or sag.</summary>
public enum VerticalCurveType
{
    /// <summary>Crest (grade decreases).</summary>
    Crest,
    /// <summary>Sag (grade increases).</summary>
    Sag,
}

/// <summary>Parabolic vertical curve data.</summary>
/// <param name="PviIndex">Index of the PVI.</param>
/// <param name="Type">Crest or sag.</param>
/// <param name="PvcStation">Start station (m).</param>
/// <param name="PvtStation">End station (m).</param>
/// <param name="PvcElevation">Elevation at the PVC (m).</param>
/// <param name="GradeIn">Incoming grade g₁ (decimal, e.g. 0.03).</param>
/// <param name="GradeOut">Outgoing grade g₂ (decimal).</param>
/// <param name="Length">Curve length L (m).</param>
public sealed record VerticalCurve(int PviIndex, VerticalCurveType Type, double PvcStation, double PvtStation, double PvcElevation, double GradeIn, double GradeOut, double Length)
{
    /// <summary>Algebraic grade difference A = |g₂ − g₁| in percent.</summary>
    public double A => Math.Abs(GradeOut - GradeIn) * 100;

    /// <summary>Rate of vertical curvature K = L/A in metres per percent.</summary>
    public double K => A > 0 ? Length / A : double.PositiveInfinity;

    /// <summary>Station of the high (crest) or low (sag) point, or null if it lies outside the curve.</summary>
    public double? TurningPointStation
    {
        get
        {
            if (GradeOut == GradeIn) return null;
            double x = -GradeIn * Length / (GradeOut - GradeIn);
            return x >= 0 && x <= Length ? PvcStation + x : null;
        }
    }

    /// <summary>Elevation at <paramref name="station"/> (within the curve): y = y_PVC + g₁x + (g₂ − g₁)x²/(2L).</summary>
    public double ElevationAt(double station)
    {
        double x = station - PvcStation;
        return PvcElevation + GradeIn * x + (GradeOut - GradeIn) * x * x / (2 * Length);
    }

    /// <summary>Grade (decimal) at <paramref name="station"/> within the curve.</summary>
    public double GradeAt(double station) => GradeIn + (GradeOut - GradeIn) * (station - PvcStation) / Length;
}

/// <summary>
/// Vertical profile of grades joined by symmetric parabolic vertical curves (AASHTO Green Book
/// 2018 §3.4.6). Outside the PVI range the end grades are extended.
/// </summary>
public sealed class VerticalAlignment
{
    private readonly Pvi[] _pvis;
    private readonly double[] _grades; // grade of segment i → i+1
    private readonly VerticalCurve?[] _curves;

    /// <summary>Creates a profile from PVIs in increasing station order.</summary>
    /// <exception cref="ArgumentException">Fewer than two PVIs, non-increasing stations, end curves, or overlapping curves.</exception>
    public VerticalAlignment(IEnumerable<Pvi> pvis)
    {
        ArgumentNullException.ThrowIfNull(pvis);
        _pvis = [.. pvis];
        if (_pvis.Length < 2) throw new ArgumentException("At least two PVIs are required.", nameof(pvis));
        _grades = new double[_pvis.Length - 1];
        for (int i = 0; i < _grades.Length; i++)
        {
            double ds = _pvis[i + 1].Station - _pvis[i].Station;
            if (!(ds > 0)) throw new ArgumentException($"PVI stations must increase (PVI {i + 1}).", nameof(pvis));
            _grades[i] = (_pvis[i + 1].Elevation - _pvis[i].Elevation) / ds;
        }
        if (_pvis[0].CurveLength != 0 || _pvis[^1].CurveLength != 0) throw new ArgumentException("End PVIs cannot carry vertical curves.", nameof(pvis));
        _curves = new VerticalCurve?[_pvis.Length];
        double prevEnd = _pvis[0].Station;
        for (int i = 1; i < _pvis.Length - 1; i++)
        {
            var p = _pvis[i];
            if (p.CurveLength < 0) throw new ArgumentException($"Curve length at PVI {i} is negative.", nameof(pvis));
            double pvc = p.Station - p.CurveLength / 2, pvt = p.Station + p.CurveLength / 2;
            if (pvc < prevEnd - 1e-9) throw new ArgumentException($"Vertical curve at PVI {i} overlaps the previous curve or the start.", nameof(pvis));
            if (pvt > _pvis[i + 1].Station - (i + 1 == _pvis.Length - 1 ? 0 : _pvis[i + 1].CurveLength / 2) + 1e-9)
                throw new ArgumentException($"Vertical curve at PVI {i} overlaps the next curve or the end.", nameof(pvis));
            if (p.CurveLength > 0)
            {
                double g1 = _grades[i - 1], g2 = _grades[i];
                _curves[i] = new VerticalCurve(i, g2 < g1 ? VerticalCurveType.Crest : VerticalCurveType.Sag, pvc, pvt,
                    p.Elevation - g1 * p.CurveLength / 2, g1, g2, p.CurveLength);
            }
            prevEnd = pvt;
        }
    }

    /// <summary>PVIs.</summary>
    public IReadOnlyList<Pvi> Pvis => _pvis;

    /// <summary>Tangent grades (decimal) between consecutive PVIs.</summary>
    public IReadOnlyList<double> Grades => _grades;

    /// <summary>Vertical curves (one per PVI that has a curve).</summary>
    public IReadOnlyList<VerticalCurve> Curves => [.. _curves.Where(c => c is not null).Select(c => c!)];

    /// <summary>First PVI station (m).</summary>
    public double StartStation => _pvis[0].Station;

    /// <summary>Last PVI station (m).</summary>
    public double EndStation => _pvis[^1].Station;

    /// <summary>Design elevation (m) at <paramref name="station"/>.</summary>
    public double Elevation(double station)
    {
        int i = Segment(station, out var curve);
        if (curve is not null) return curve.ElevationAt(station);
        return _pvis[i].Elevation + _grades[i] * (station - _pvis[i].Station);
    }

    /// <summary>Grade (decimal) at <paramref name="station"/>.</summary>
    public double Grade(double station)
    {
        int i = Segment(station, out var curve);
        return curve?.GradeAt(station) ?? _grades[i];
    }

    private int Segment(double station, out VerticalCurve? curve)
    {
        curve = null;
        for (int k = 1; k < _pvis.Length - 1; k++)
        {
            var c = _curves[k];
            if (c is not null && station >= c.PvcStation && station <= c.PvtStation) { curve = c; return k; }
        }
        int lo = 0, hi = _grades.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_pvis[mid].Station <= station) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>Profile sampled every <paramref name="interval"/> m (PVC/PVT stations included) for charts.</summary>
    public (double[] Stations, double[] Elevations, double[] Grades) Sample(double interval)
    {
        if (!(interval > 0)) throw new ArgumentOutOfRangeException(nameof(interval));
        var st = new SortedSet<double>();
        for (double s = StartStation; s < EndStation; s += interval) st.Add(Math.Round(s, 9));
        st.Add(EndStation);
        foreach (var c in Curves) { st.Add(c.PvcStation); st.Add(c.PvtStation); }
        var s0 = st.ToArray();
        var e = new double[s0.Length];
        var g = new double[s0.Length];
        for (int i = 0; i < s0.Length; i++) { e[i] = Elevation(s0[i]); g[i] = Grade(s0[i]); }
        return (s0, e, g);
    }
}
