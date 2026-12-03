using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Transport.Alignment;

/// <summary>Curve at an interior PI.</summary>
/// <param name="Radius">Circular radius R in metres.</param>
/// <param name="SpiralIn">Entry spiral length L_s1 in metres (0 = none).</param>
/// <param name="SpiralOut">Exit spiral length L_s2 in metres (0 = none).</param>
public readonly record struct CurveDefinition(double Radius, double SpiralIn = 0, double SpiralOut = 0)
{
    /// <summary>Full circle (no transitions), Bina Marga "Full Circle".</summary>
    public static CurveDefinition FullCircle(double radius) => new(radius);

    /// <summary>Symmetric spiral–circle–spiral (Bina Marga "S-C-S").</summary>
    public static CurveDefinition SpiralCircleSpiral(double radius, double spiralLength) => new(radius, spiralLength, spiralLength);
}

/// <summary>Named key point of an alignment (TS, SC, CS, ST, PC, PT, start, end).</summary>
/// <param name="Label">Label, e.g. "TS1".</param>
/// <param name="Station">Station in metres.</param>
/// <param name="Point">Coordinates in metres.</param>
public readonly record struct KeyStation(string Label, double Station, Vec2 Point)
{
    /// <summary>Station formatted as km+m.</summary>
    public string StationText => Transport.Station.Format(Station);
}

/// <summary>Sampled alignment point (station table row).</summary>
/// <param name="Station">Station in metres.</param>
/// <param name="Point">Coordinates in metres.</param>
/// <param name="Azimuth">Azimuth in radians clockwise from north.</param>
/// <param name="Curvature">Signed curvature in 1/m (+ right).</param>
public readonly record struct AlignmentPoint(double Station, Vec2 Point, double Azimuth, double Curvature)
{
    /// <summary>Azimuth in degrees 0…360.</summary>
    public double AzimuthDegrees => ((Azimuth * 180 / Math.PI) % 360 + 360) % 360;

    /// <summary>Radius in metres (infinity on tangents).</summary>
    public double Radius => Curvature == 0 ? double.PositiveInfinity : 1 / Math.Abs(Curvature);
}

/// <summary>Curve geometry computed at a PI (for curve data tables).</summary>
/// <param name="PiIndex">Index of the PI in the input list.</param>
/// <param name="Deflection">Deflection angle Δ in radians (+ right).</param>
/// <param name="Radius">Radius in metres.</param>
/// <param name="SpiralIn">Entry spiral length (m).</param>
/// <param name="SpiralOut">Exit spiral length (m).</param>
/// <param name="TangentIn">Tangent distance PI→TS (or PC) in metres.</param>
/// <param name="TangentOut">Tangent distance PI→ST (or PT) in metres.</param>
/// <param name="ArcLength">Circular arc length L_c in metres.</param>
/// <param name="External">External distance E from PI to the curve midpoint (m).</param>
/// <param name="ShiftIn">Spiral shift p₁ (m).</param>
/// <param name="ShiftOut">Spiral shift p₂ (m).</param>
public sealed record CurveData(int PiIndex, double Deflection, double Radius, double SpiralIn, double SpiralOut, double TangentIn, double TangentOut, double ArcLength, double External, double ShiftIn, double ShiftOut)
{
    /// <summary>Total curve length L_s1 + L_c + L_s2 (m).</summary>
    public double TotalLength => SpiralIn + ArcLength + SpiralOut;

    /// <summary>Deflection in degrees.</summary>
    public double DeflectionDegrees => Deflection * 180 / Math.PI;
}

/// <summary>
/// Horizontal alignment: a continuous chain of tangents, circular arcs and clothoid spirals with
/// stationing. Build it from PIs with <see cref="FromPis"/> (AASHTO Green Book 2018 §3.3 and
/// Bina Marga "Tata Cara Perencanaan Geometrik Jalan Antar Kota" 1997 full-circle and S-C-S
/// curves), or from explicit elements.
/// </summary>
public sealed class HorizontalAlignment
{
    private readonly HorizontalElement[] _elements;
    private readonly double[] _starts;

    /// <summary>Creates an alignment from contiguous elements.</summary>
    /// <exception cref="ArgumentException">Empty list or a gap/kink between elements.</exception>
    public HorizontalAlignment(IEnumerable<HorizontalElement> elements, IEnumerable<KeyStation>? keyStations = null, IEnumerable<CurveData>? curves = null)
    {
        ArgumentNullException.ThrowIfNull(elements);
        _elements = [.. elements];
        if (_elements.Length == 0) throw new ArgumentException("An alignment needs at least one element.", nameof(elements));
        for (int i = 1; i < _elements.Length; i++)
        {
            var a = _elements[i - 1];
            var b = _elements[i];
            if (Math.Abs(a.EndStation - b.StartStation) > 1e-6) throw new ArgumentException($"Station gap between elements {i - 1} and {i}.", nameof(elements));
            if (Vec2.Distance(a.EndPoint, b.StartPoint) > 1e-4) throw new ArgumentException($"Position gap between elements {i - 1} and {i}.", nameof(elements));
            double d = Math.IEEERemainder(a.EndAzimuth - b.StartAzimuth, 2 * Math.PI);
            if (Math.Abs(d) > 1e-6) throw new ArgumentException($"Azimuth kink between elements {i - 1} and {i}.", nameof(elements));
        }
        _starts = [.. _elements.Select(e => e.StartStation)];
        var ks = keyStations?.ToList() ?? [];
        if (ks.Count == 0)
        {
            ks.Add(new KeyStation("Start", StartStation, _elements[0].StartPoint));
            ks.Add(new KeyStation("End", EndStation, _elements[^1].EndPoint));
        }
        KeyStations = ks;
        Curves = curves?.ToList() ?? [];
    }

    /// <summary>Elements in station order.</summary>
    public IReadOnlyList<HorizontalElement> Elements => _elements;

    /// <summary>Key points (start, TS/SC/CS/ST or PC/PT, end).</summary>
    public IReadOnlyList<KeyStation> KeyStations { get; }

    /// <summary>Curve data per interior PI (only when built from PIs).</summary>
    public IReadOnlyList<CurveData> Curves { get; }

    /// <summary>Start station (m).</summary>
    public double StartStation => _elements[0].StartStation;

    /// <summary>End station (m).</summary>
    public double EndStation => _elements[^1].EndStation;

    /// <summary>Total length (m).</summary>
    public double Length => EndStation - StartStation;

    /// <summary>
    /// Builds an alignment through PIs (m). <paramref name="curves"/> holds one definition per
    /// interior PI (count − 2). Tangent distances follow
    /// T₁ = (R + p₂ − (R + p₁) cos Δ)/sin Δ + k₁ (symmetric case: (R + p) tan Δ/2 + k), with spiral
    /// shift p = y_s − R(1 − cos θ_s) and abscissa k = x_s − R sin θ_s, θ_s = L_s/(2R).
    /// </summary>
    /// <exception cref="ArgumentException">Fewer than two PIs, wrong curve count, overlapping curves or spirals too long for Δ.</exception>
    public static HorizontalAlignment FromPis(IReadOnlyList<Vec2> pis, IReadOnlyList<CurveDefinition> curves, double startStation = 0)
    {
        ArgumentNullException.ThrowIfNull(pis);
        ArgumentNullException.ThrowIfNull(curves);
        if (pis.Count < 2) throw new ArgumentException("At least two PIs are required.", nameof(pis));
        if (curves.Count != pis.Count - 2) throw new ArgumentException($"Expected {pis.Count - 2} curve definitions (one per interior PI).", nameof(curves));
        for (int i = 1; i < pis.Count; i++)
            if (Vec2.Distance(pis[i - 1], pis[i]) < 1e-9) throw new ArgumentException($"PIs {i - 1} and {i} coincide.", nameof(pis));

        var elements = new List<HorizontalElement>();
        var keys = new List<KeyStation> { new("Start", startStation, pis[0]) };
        var data = new List<CurveData>();
        Vec2 cur = pis[0];
        double station = startStation;
        int curveNo = 0;

        for (int i = 1; i < pis.Count - 1; i++)
        {
            var def = curves[i - 1];
            double azIn = Azimuth(pis[i - 1], pis[i]);
            double azOut = Azimuth(pis[i], pis[i + 1]);
            double delta = Math.IEEERemainder(azOut - azIn, 2 * Math.PI);
            if (Math.Abs(delta) < 1e-9) continue; // collinear PI: no curve
            if (Math.Abs(Math.Abs(delta) - Math.PI) < 1e-9) throw new ArgumentException($"PI {i} reverses direction.", nameof(pis));
            if (!(def.Radius > 0)) throw new ArgumentException($"Curve at PI {i} needs a positive radius.", nameof(curves));
            if (def.SpiralIn < 0 || def.SpiralOut < 0) throw new ArgumentException($"Spiral lengths at PI {i} must be non-negative.", nameof(curves));
            int turn = delta > 0 ? 1 : -1;
            double D = Math.Abs(delta), R = def.Radius;
            var (p1, k1, th1) = SpiralShift(R, def.SpiralIn);
            var (p2, k2, th2) = SpiralShift(R, def.SpiralOut);
            double arcAngle = D - th1 - th2;
            if (arcAngle < -1e-12)
                throw new ArgumentException($"Spirals at PI {i} are too long for Δ = {D * 180 / Math.PI:F3}°: increase the radius or shorten the spirals.", nameof(curves));
            arcAngle = Math.Max(0, arcAngle);
            double t1 = (R + p2 - (R + p1) * Math.Cos(D)) / Math.Sin(D) + k1;
            double t2 = (R + p1 - (R + p2) * Math.Cos(D)) / Math.Sin(D) + k2;
            var ts = pis[i] - HorizontalElement.Tangent(azIn) * t1;
            double tanLen = Vec2.Dot(ts - cur, HorizontalElement.Tangent(azIn));
            if (tanLen < -1e-6) throw new ArgumentException($"Curve at PI {i} overlaps the previous curve or the start (tangent {tanLen:F3} m).", nameof(curves));
            if (Vec2.Distance(pis[i], pis[i + 1]) < t2 - 1e-6 && i == pis.Count - 2)
                throw new ArgumentException($"Curve at PI {i} runs past the last PI.", nameof(curves));
            if (tanLen > 1e-9)
            {
                elements.Add(new TangentElement(station, cur, azIn, tanLen));
                station += tanLen;
            }
            curveNo++;
            bool spiral = def.SpiralIn > 0 || def.SpiralOut > 0;
            var pos = elements.Count > 0 ? elements[^1].EndPoint : cur;
            double az = azIn;
            keys.Add(new KeyStation(spiral ? $"TS{curveNo}" : $"PC{curveNo}", station, pos));
            if (def.SpiralIn > 0)
            {
                var s = new SpiralElement(station, pos, az, def.SpiralIn, R, turn, true);
                elements.Add(s);
                station += s.Length; pos = s.EndPoint; az = s.EndAzimuth;
                keys.Add(new KeyStation($"SC{curveNo}", station, pos));
            }
            double lc = R * arcAngle;
            if (lc > 1e-9)
            {
                var a = new ArcElement(station, pos, az, lc, R, turn);
                elements.Add(a);
                station += lc; pos = a.EndPoint; az = a.EndAzimuth;
                if (def.SpiralOut > 0) keys.Add(new KeyStation($"CS{curveNo}", station, pos));
            }
            if (def.SpiralOut > 0)
            {
                var s = new SpiralElement(station, pos, az, def.SpiralOut, R, turn, false);
                elements.Add(s);
                station += s.Length; pos = s.EndPoint; az = s.EndAzimuth;
            }
            keys.Add(new KeyStation(spiral ? $"ST{curveNo}" : $"PT{curveNo}", station, pos));

            // Geometric self-check: the curve must end on the outgoing tangent.
            var expected = pis[i] + HorizontalElement.Tangent(azOut) * t2;
            if (Vec2.Distance(expected, pos) > 1e-6 * Math.Max(1, R))
                throw new InvalidOperationException($"Curve construction at PI {i} closed with an error of {Vec2.Distance(expected, pos):E3} m.");
            pos = expected;
            double ext = (R + (p1 + p2) / 2) / Math.Cos(D / 2) - R;
            data.Add(new CurveData(i, delta, R, def.SpiralIn, def.SpiralOut, t1, t2, lc, ext, p1, p2));
            cur = pos;
        }

        double azLast = Azimuth(pis[^2], pis[^1]);
        double last = Vec2.Dot(pis[^1] - cur, HorizontalElement.Tangent(azLast));
        if (last < -1e-6) throw new ArgumentException("The last curve runs past the final PI.", nameof(curves));
        if (last > 1e-9)
        {
            elements.Add(new TangentElement(station, cur, azLast, last));
            station += last;
        }
        if (elements.Count == 0) throw new ArgumentException("The alignment has zero length.", nameof(pis));
        keys.Add(new KeyStation("End", station, elements[^1].EndPoint));
        return new HorizontalAlignment(elements, keys, data);
    }

    /// <summary>Spiral shift p, abscissa of the shifted PC k and spiral angle θ_s for a spiral of length <paramref name="ls"/> (m) on radius <paramref name="r"/>.</summary>
    public static (double P, double K, double Theta) SpiralShift(double r, double ls)
    {
        if (ls <= 0) return (0, 0, 0);
        double th = ls / (2 * r);
        var (x, y) = SpiralElement.ClothoidSeries(ls, r * ls);
        return (y - r * (1 - Math.Cos(th)), x - r * Math.Sin(th), th);
    }

    /// <summary>Grid azimuth (radians clockwise from north) from <paramref name="a"/> to <paramref name="b"/>.</summary>
    public static double Azimuth(Vec2 a, Vec2 b)
    {
        double az = Math.Atan2(b.X - a.X, b.Y - a.Y);
        return az < 0 ? az + 2 * Math.PI : az;
    }

    /// <summary>Element containing <paramref name="station"/> (clamped to the alignment).</summary>
    public HorizontalElement ElementAt(double station)
    {
        int i = Array.BinarySearch(_starts, station);
        if (i < 0) i = ~i - 1;
        return _elements[Math.Clamp(i, 0, _elements.Length - 1)];
    }

    /// <summary>Point at <paramref name="station"/> (m), clamped to the alignment.</summary>
    public Vec2 PointAt(double station)
    {
        var e = ElementAt(station);
        return e.PointAt(station - e.StartStation);
    }

    /// <summary>Azimuth in radians at <paramref name="station"/>.</summary>
    public double AzimuthAt(double station)
    {
        var e = ElementAt(station);
        return e.AzimuthAt(station - e.StartStation);
    }

    /// <summary>Signed curvature (1/m) at <paramref name="station"/>.</summary>
    public double CurvatureAt(double station)
    {
        var e = ElementAt(station);
        return e.CurvatureAt(station - e.StartStation);
    }

    /// <summary>Point at <paramref name="station"/> offset by <paramref name="offset"/> metres (+ right of the direction of stationing).</summary>
    public Vec2 PointAt(double station, double offset) =>
        PointAt(station) + HorizontalElement.RightNormal(AzimuthAt(station)) * offset;

    /// <summary>
    /// Station and offset (+ right) of the closest alignment point to <paramref name="point"/>,
    /// with the distance to it (m). Found by sampling then Newton refinement per element.
    /// </summary>
    public (double Station, double Offset, double Distance) StationOffset(Vec2 point)
    {
        double bestD = double.PositiveInfinity, bestSt = StartStation;
        foreach (var e in _elements)
        {
            int n = Math.Max(8, (int)Math.Ceiling(e.Length / 2.0));
            double bs = 0, bd = double.PositiveInfinity;
            for (int k = 0; k <= n; k++)
            {
                double s = e.Length * k / n;
                double d = Vec2.DistanceSquared(e.PointAt(s), point);
                if (d < bd) { bd = d; bs = s; }
            }
            for (int it = 0; it < 30; it++)
            {
                var p = e.PointAt(bs);
                double az = e.AzimuthAt(bs);
                var diff = p - point;
                double f = Vec2.Dot(diff, HorizontalElement.Tangent(az));
                double fp = 1 + e.CurvatureAt(bs) * Vec2.Dot(diff, HorizontalElement.RightNormal(az));
                if (Math.Abs(fp) < 1e-6) fp = 1;
                double ns = Math.Clamp(bs - f / fp, 0, e.Length);
                bool done = Math.Abs(ns - bs) < 1e-10;
                bs = ns;
                if (done) break;
            }
            double dist = Vec2.Distance(e.PointAt(bs), point);
            if (dist < bestD) { bestD = dist; bestSt = e.StartStation + bs; }
        }
        var cp = PointAt(bestSt);
        double off = Vec2.Dot(point - cp, HorizontalElement.RightNormal(AzimuthAt(bestSt)));
        return (bestSt, off, bestD);
    }

    /// <summary>Station table at a regular <paramref name="interval"/> (m), always including key stations.</summary>
    public IReadOnlyList<AlignmentPoint> Sample(double interval)
    {
        if (!(interval > 0)) throw new ArgumentOutOfRangeException(nameof(interval));
        var stations = new SortedSet<double>();
        double first = Math.Ceiling(StartStation / interval) * interval;
        for (double s = first; s < EndStation; s += interval) stations.Add(Math.Round(s, 9));
        foreach (var k in KeyStations) stations.Add(Math.Round(k.Station, 9));
        stations.Add(StartStation);
        stations.Add(EndStation);
        var list = new List<AlignmentPoint>(stations.Count);
        foreach (var s in stations)
        {
            var e = ElementAt(s);
            double ls = s - e.StartStation;
            list.Add(new AlignmentPoint(s, e.PointAt(ls), e.AzimuthAt(ls), e.CurvatureAt(ls)));
        }
        return list;
    }

    /// <summary>
    /// 3D centreline polyline sampled every <paramref name="interval"/> m; Z from
    /// <paramref name="elevation"/> (e.g. <see cref="VerticalAlignment.Elevation"/>), or 0.
    /// </summary>
    public Polyline3 ToPolyline3(double interval, Func<double, double>? elevation = null)
    {
        var pts = Sample(interval);
        var v = new Vec3[pts.Count];
        for (int i = 0; i < v.Length; i++) v[i] = pts[i].Point.ToVec3(elevation?.Invoke(pts[i].Station) ?? 0);
        return new Polyline3(v);
    }
}
