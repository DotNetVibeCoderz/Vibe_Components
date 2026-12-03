using CivilEngineering.Core.Mathematics;
using CivilEngineering.Transport.Alignment;

namespace CivilEngineering.Transport.Earthwork;

/// <summary>
/// Symmetric road cross-section template. Slopes are decimals (negative = falling away from the
/// centreline); side slopes are horizontal run per unit rise (e.g. 2.0 = 1V:2H).
/// </summary>
/// <param name="LaneWidth">Lane width in metres.</param>
/// <param name="LanesPerSide">Number of lanes each side of the centreline.</param>
/// <param name="CrossSlope">Lane cross slope (e.g. −0.02).</param>
/// <param name="ShoulderWidth">Shoulder width in metres.</param>
/// <param name="ShoulderSlope">Shoulder slope (e.g. −0.04).</param>
/// <param name="CutSlope">Cut side slope H:V (e.g. 1.0).</param>
/// <param name="FillSlope">Fill side slope H:V (e.g. 2.0).</param>
/// <param name="MaxSlopeWidth">Maximum horizontal width searched for the catch point in metres.</param>
public sealed record CrossSectionTemplate(
    double LaneWidth = 3.5,
    int LanesPerSide = 1,
    double CrossSlope = -0.02,
    double ShoulderWidth = 1.5,
    double ShoulderSlope = -0.04,
    double CutSlope = 1.0,
    double FillSlope = 2.0,
    double MaxSlopeWidth = 200)
{
    /// <summary>Half width from centreline to the shoulder hinge in metres.</summary>
    public double HalfWidth => LaneWidth * LanesPerSide + ShoulderWidth;

    internal void Validate()
    {
        if (!(LaneWidth > 0) || LanesPerSide < 1) throw new ArgumentException("Template needs at least one lane of positive width.");
        if (ShoulderWidth < 0) throw new ArgumentException("Shoulder width must be non-negative.");
        if (!(CutSlope > 0) || !(FillSlope > 0)) throw new ArgumentException("Side slopes must be positive (H:V).");
        if (!(MaxSlopeWidth > 0)) throw new ArgumentException("Maximum slope width must be positive.");
    }
}

/// <summary>Ground surface sampled on a regular grid with bilinear interpolation.</summary>
public sealed class GroundGrid
{
    private readonly double[] _z;

    /// <summary>Creates a grid of <paramref name="columns"/> × <paramref name="rows"/> nodes (row-major, index = row·columns + column) with spacing in metres.</summary>
    public GroundGrid(Vec2 origin, double spacing, int columns, int rows, double[] elevations)
    {
        ArgumentNullException.ThrowIfNull(elevations);
        if (!(spacing > 0) || columns < 2 || rows < 2) throw new ArgumentException("Grid needs at least 2 × 2 nodes and positive spacing.");
        if (elevations.Length != columns * rows) throw new ArgumentException("Elevation count must equal columns × rows.", nameof(elevations));
        Origin = origin; Spacing = spacing; Columns = columns; Rows = rows;
        _z = (double[])elevations.Clone();
    }

    /// <summary>Samples a function on a grid.</summary>
    public static GroundGrid FromFunction(Vec2 origin, double spacing, int columns, int rows, Func<double, double, double> ground)
    {
        ArgumentNullException.ThrowIfNull(ground);
        var z = new double[columns * rows];
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < columns; i++) z[j * columns + i] = ground(origin.X + i * spacing, origin.Y + j * spacing);
        return new GroundGrid(origin, spacing, columns, rows, z);
    }

    /// <summary>Lower-left node position (m).</summary>
    public Vec2 Origin { get; }
    /// <summary>Node spacing (m).</summary>
    public double Spacing { get; }
    /// <summary>Nodes along X.</summary>
    public int Columns { get; }
    /// <summary>Nodes along Y.</summary>
    public int Rows { get; }

    /// <summary>Bilinearly interpolated elevation (m) at (x, y); clamped to the grid edge outside it.</summary>
    public double Elevation(double x, double y)
    {
        double fx = Math.Clamp((x - Origin.X) / Spacing, 0, Columns - 1);
        double fy = Math.Clamp((y - Origin.Y) / Spacing, 0, Rows - 1);
        int i = Math.Min((int)fx, Columns - 2), j = Math.Min((int)fy, Rows - 2);
        double tx = fx - i, ty = fy - j;
        double z00 = _z[j * Columns + i], z10 = _z[j * Columns + i + 1], z01 = _z[(j + 1) * Columns + i], z11 = _z[(j + 1) * Columns + i + 1];
        return (z00 * (1 - tx) + z10 * tx) * (1 - ty) + (z01 * (1 - tx) + z11 * tx) * ty;
    }
}

/// <summary>Cross-section at one station.</summary>
/// <param name="Station">Station (m).</param>
/// <param name="CenterlineElevation">Design elevation at the centreline (m).</param>
/// <param name="GroundElevation">Ground elevation at the centreline (m).</param>
/// <param name="CutArea">Cut (excavation) area in m².</param>
/// <param name="FillArea">Fill (embankment) area in m².</param>
/// <param name="DesignOffsets">Design section vertices: offsets (m, + right) from left to right catch point.</param>
/// <param name="DesignElevations">Design section vertex elevations (m).</param>
/// <param name="GroundOffsets">Ground profile sample offsets (m).</param>
/// <param name="GroundElevations">Ground profile elevations (m).</param>
public sealed record CrossSection(double Station, double CenterlineElevation, double GroundElevation, double CutArea, double FillArea,
    double[] DesignOffsets, double[] DesignElevations, double[] GroundOffsets, double[] GroundElevations)
{
    /// <summary>Left catch-point offset (m, negative).</summary>
    public double LeftCatch => DesignOffsets[0];

    /// <summary>Right catch-point offset (m).</summary>
    public double RightCatch => DesignOffsets[^1];
}

/// <summary>Earthwork row between the previous station and this one.</summary>
/// <param name="Station">Station (m).</param>
/// <param name="CutArea">Cut area (m²).</param>
/// <param name="FillArea">Fill area (m²).</param>
/// <param name="CutVolume">Cut volume of the interval ending here (m³).</param>
/// <param name="FillVolume">Fill volume of the interval ending here (m³).</param>
/// <param name="CumulativeCut">Cumulative cut (m³).</param>
/// <param name="CumulativeFill">Cumulative fill (m³).</param>
/// <param name="MassOrdinate">Mass-haul ordinate: cumulative cut − shrinkage-adjusted fill (m³).</param>
public readonly record struct EarthworkStation(double Station, double CutArea, double FillArea, double CutVolume, double FillVolume, double CumulativeCut, double CumulativeFill, double MassOrdinate);

/// <summary>Volume formula.</summary>
public enum VolumeMethod
{
    /// <summary>Average end area V = L(A₁ + A₂)/2.</summary>
    AverageEndArea,
    /// <summary>Prismoidal V = L(A₁ + 4A_m + A₂)/6 with a computed middle section.</summary>
    Prismoidal,
}

/// <summary>Earthwork quantities and mass-haul diagram.</summary>
/// <param name="Method">Volume formula used for the table.</param>
/// <param name="Stations">Station table (display-ready mass-haul ordinates).</param>
/// <param name="Sections">Cross-sections at each station.</param>
/// <param name="TotalCutAverageEndArea">Total cut by average end area (m³).</param>
/// <param name="TotalFillAverageEndArea">Total fill by average end area (m³).</param>
/// <param name="TotalCutPrismoidal">Total cut by the prismoidal formula (m³).</param>
/// <param name="TotalFillPrismoidal">Total fill by the prismoidal formula (m³).</param>
/// <param name="BalancePoints">Stations where the mass ordinate crosses zero (m).</param>
public sealed record EarthworkResult(VolumeMethod Method, IReadOnlyList<EarthworkStation> Stations, IReadOnlyList<CrossSection> Sections,
    double TotalCutAverageEndArea, double TotalFillAverageEndArea, double TotalCutPrismoidal, double TotalFillPrismoidal, IReadOnlyList<double> BalancePoints);

/// <summary>
/// Cross-sections on a ground surface and earthwork volumes by average end area and the
/// prismoidal formula, with a mass-haul diagram (e.g. Wright &amp; Dixon, <i>Highway Engineering</i>,
/// ch. 9; Bina Marga earthwork practice). Curvature (eccentricity) corrections are not applied.
/// </summary>
public static class EarthworkCalculator
{
    private const double SampleStep = 0.25;

    /// <summary>
    /// Builds the design cross-section at <paramref name="station"/> on the ground function
    /// z = <paramref name="ground"/>(x, y) (m), with catch points found by stepping then bisection.
    /// </summary>
    public static CrossSection Section(HorizontalAlignment horizontal, VerticalAlignment vertical, CrossSectionTemplate template, Func<double, double, double> ground, double station)
    {
        ArgumentNullException.ThrowIfNull(horizontal);
        ArgumentNullException.ThrowIfNull(vertical);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(ground);
        template.Validate();
        var c = horizontal.PointAt(station);
        var r = HorizontalElement.RightNormal(horizontal.AzimuthAt(station));
        double zd = vertical.Elevation(station);
        double G(double o) => ground(c.X + r.X * o, c.Y + r.Y * o);

        double lanes = template.LaneWidth * template.LanesPerSide;
        double half = template.HalfWidth;
        double zLane = zd + template.CrossSlope * lanes;
        double zHinge = zLane + template.ShoulderSlope * template.ShoulderWidth;

        double right = Catch(+1), left = Catch(-1);
        double Catch(int side)
        {
            double oh = side * half;
            double gh = G(oh);
            bool fill = gh < zHinge;
            double slope = fill ? -1.0 / template.FillSlope : 1.0 / template.CutSlope;
            double F(double w) => zHinge + slope * w - G(oh + side * w); // fill: positive until catch; cut: negative until catch
            double f0 = F(0);
            if (Math.Abs(f0) < 1e-12) return oh;
            double prevW = 0, step = 0.5;
            for (double w = step; w <= template.MaxSlopeWidth + 1e-9; w += step)
            {
                double fw = F(w);
                if (Math.Sign(fw) != Math.Sign(f0) || fw == 0)
                {
                    double lo = prevW, hi = w;
                    for (int it = 0; it < 60; it++)
                    {
                        double mid = 0.5 * (lo + hi);
                        if (Math.Sign(F(mid)) == Math.Sign(f0)) lo = mid; else hi = mid;
                    }
                    return oh + side * 0.5 * (lo + hi);
                }
                prevW = w;
            }
            return oh + side * template.MaxSlopeWidth; // no daylight found within the search width
        }

        double[] dOff = [left, -half, -lanes, 0, lanes, half, right];
        double DesignZ(double o)
        {
            double a = Math.Abs(o);
            if (a <= lanes) return zd + template.CrossSlope * a;
            if (a <= half) return zLane + template.ShoulderSlope * (a - lanes);
            double w = a - half; // along the side slope from the hinge
            bool fill = G(Math.Sign(o) * half) < zHinge;
            return zHinge + (fill ? -w / template.FillSlope : w / template.CutSlope);
        }
        var dZ = new double[dOff.Length];
        for (int i = 0; i < dOff.Length; i++) dZ[i] = DesignZ(dOff[i]);

        // Integrate design − ground across the section (positive = fill).
        double cut = 0, fillA = 0;
        var gOff = new List<double>();
        var gZ = new List<double>();
        double prevO = left, prevD = dZ[0] - G(left);
        gOff.Add(left); gZ.Add(G(left));
        for (int seg = 0; seg < dOff.Length - 1; seg++)
        {
            double a = dOff[seg], b = dOff[seg + 1];
            if (b - a <= 1e-12) continue;
            int n = Math.Max(1, (int)Math.Ceiling((b - a) / SampleStep));
            for (int k = 1; k <= n; k++)
            {
                double o = a + (b - a) * k / n;
                double t = (double)k / n;
                double zdes = dZ[seg] + (dZ[seg + 1] - dZ[seg]) * t;
                double zg = G(o);
                double d = zdes - zg;
                Accumulate(prevO, prevD, o, d, ref cut, ref fillA);
                prevO = o; prevD = d;
                gOff.Add(o); gZ.Add(zg);
            }
        }
        return new CrossSection(station, zd, G(0), cut, fillA, dOff, dZ, [.. gOff], [.. gZ]);
    }

    private static void Accumulate(double o1, double d1, double o2, double d2, ref double cut, ref double fill)
    {
        double w = o2 - o1;
        if (d1 >= 0 && d2 >= 0) fill += 0.5 * (d1 + d2) * w;
        else if (d1 <= 0 && d2 <= 0) cut -= 0.5 * (d1 + d2) * w;
        else
        {
            double x = w * d1 / (d1 - d2); // zero crossing distance from o1
            if (d1 > 0) { fill += 0.5 * d1 * x; cut += 0.5 * -d2 * (w - x); }
            else { cut += 0.5 * -d1 * x; fill += 0.5 * d2 * (w - x); }
        }
    }

    /// <summary>
    /// Earthwork between <paramref name="startStation"/> and <paramref name="endStation"/> at
    /// <paramref name="interval"/> m. The mass ordinate is Σ(cut − fill × <paramref name="fillShrinkageFactor"/>)
    /// using the volumes of <paramref name="method"/> (factor &gt; 1 when compacted fill needs more cut).
    /// </summary>
    public static EarthworkResult Compute(HorizontalAlignment horizontal, VerticalAlignment vertical, CrossSectionTemplate template,
        Func<double, double, double> ground, double startStation, double endStation, double interval,
        VolumeMethod method = VolumeMethod.Prismoidal, double fillShrinkageFactor = 1.0)
    {
        if (!(endStation > startStation)) throw new ArgumentException("End station must exceed start station.", nameof(endStation));
        if (!(interval > 0)) throw new ArgumentOutOfRangeException(nameof(interval));
        if (!(fillShrinkageFactor > 0)) throw new ArgumentOutOfRangeException(nameof(fillShrinkageFactor));
        var st = new List<double>();
        for (double s = startStation; s < endStation - 1e-9; s += interval) st.Add(s);
        st.Add(endStation);

        var sections = new CrossSection[st.Count];
        Parallel.For(0, st.Count, i => sections[i] = Section(horizontal, vertical, template, ground, st[i]));
        var mids = new CrossSection[st.Count];
        Parallel.For(1, st.Count, i => mids[i] = Section(horizontal, vertical, template, ground, 0.5 * (st[i - 1] + st[i])));

        var rows = new List<EarthworkStation>(st.Count);
        double cc = 0, cf = 0, mass = 0, aeaC = 0, aeaF = 0, priC = 0, priF = 0;
        var balance = new List<double>();
        rows.Add(new EarthworkStation(st[0], sections[0].CutArea, sections[0].FillArea, 0, 0, 0, 0, 0));
        for (int i = 1; i < st.Count; i++)
        {
            double l = st[i] - st[i - 1];
            var a = sections[i - 1];
            var b = sections[i];
            var m = mids[i];
            double vcA = l * (a.CutArea + b.CutArea) / 2, vfA = l * (a.FillArea + b.FillArea) / 2;
            double vcP = l * (a.CutArea + 4 * m.CutArea + b.CutArea) / 6, vfP = l * (a.FillArea + 4 * m.FillArea + b.FillArea) / 6;
            aeaC += vcA; aeaF += vfA; priC += vcP; priF += vfP;
            double vc = method == VolumeMethod.Prismoidal ? vcP : vcA;
            double vf = method == VolumeMethod.Prismoidal ? vfP : vfA;
            cc += vc; cf += vf;
            double prevMass = mass;
            mass += vc - vf * fillShrinkageFactor;
            if (prevMass != 0 && Math.Sign(prevMass) != Math.Sign(mass))
                balance.Add(st[i - 1] + l * prevMass / (prevMass - mass));
            rows.Add(new EarthworkStation(st[i], b.CutArea, b.FillArea, vc, vf, cc, cf, mass));
        }
        return new EarthworkResult(method, rows, sections, aeaC, aeaF, priC, priF, balance);
    }
}
