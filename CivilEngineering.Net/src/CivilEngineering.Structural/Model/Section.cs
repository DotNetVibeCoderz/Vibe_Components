using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Structural.Model;

/// <summary>Geometric family of a cross-section (decides which design clauses apply).</summary>
public enum SectionShape
{
    /// <summary>Solid rectangle b × h.</summary>
    Rectangle,
    /// <summary>Solid circle.</summary>
    Circle,
    /// <summary>Hollow rectangular tube (HSS / RHS / SHS).</summary>
    HollowRectangle,
    /// <summary>Circular hollow section (pipe / CHS).</summary>
    Pipe,
    /// <summary>Doubly-symmetric I / H / WF shape.</summary>
    ISection,
    /// <summary>Arbitrary polygon or user-entered properties.</summary>
    General,
}

/// <summary>
/// Cross-section properties in SI units (m, m², m⁴, m⁶) referred to the member local axes.
/// Local y is the "depth" direction (web of an I-shape, height h of a rectangle) and local z the
/// "width" direction, so <see cref="Iz"/> is the major-axis (strong) moment of inertia and
/// <see cref="Iy"/> the minor one. In AISC notation Ix = <see cref="Iz"/> and Iy = <see cref="Iy"/>.
/// </summary>
public sealed record SectionProperties
{
    /// <summary>Unique name within the model, e.g. "WF 300x150".</summary>
    public required string Name { get; init; }

    /// <summary>Shape family.</summary>
    public SectionShape Shape { get; init; } = SectionShape.General;

    /// <summary>Gross area A (m²).</summary>
    public required double A { get; init; }

    /// <summary>Minor-axis second moment of area about local y (m⁴).</summary>
    public required double Iy { get; init; }

    /// <summary>Major-axis second moment of area about local z (m⁴).</summary>
    public required double Iz { get; init; }

    /// <summary>St Venant torsion constant J (m⁴).</summary>
    public required double J { get; init; }

    /// <summary>Shear area for forces along local y (m²).</summary>
    public double Avy { get; init; }

    /// <summary>Shear area for forces along local z (m²).</summary>
    public double Avz { get; init; }

    /// <summary>Elastic section modulus about local z (major), Sx in AISC (m³).</summary>
    public double Sz { get; init; }

    /// <summary>Elastic section modulus about local y (minor) (m³).</summary>
    public double Sy { get; init; }

    /// <summary>Plastic section modulus about local z (major), Zx in AISC (m³).</summary>
    public double Zz { get; init; }

    /// <summary>Plastic section modulus about local y (minor) (m³).</summary>
    public double Zy { get; init; }

    /// <summary>Warping constant Cw (m⁶); 0 for closed or solid sections.</summary>
    public double Cw { get; init; }

    /// <summary>Overall depth along local y (m).</summary>
    public double Depth { get; init; }

    /// <summary>Overall width along local z (m).</summary>
    public double Width { get; init; }

    /// <summary>Flange thickness of I-shapes, wall thickness of hollow sections (m).</summary>
    public double FlangeThickness { get; init; }

    /// <summary>Web thickness of I-shapes, wall thickness of hollow sections (m).</summary>
    public double WebThickness { get; init; }

    /// <summary>Root fillet radius of rolled I-shapes (m).</summary>
    public double RootRadius { get; init; }

    /// <summary>Outline in local (z, y) coordinates centred on the centroid (Vec2.X = z, Vec2.Y = y), for drawing and meshing.</summary>
    public Polygon2? Outline { get; init; }

    /// <summary>Radius of gyration about local z (major), rx in AISC (m).</summary>
    public double Rz => Math.Sqrt(Iz / A);

    /// <summary>Radius of gyration about local y (minor), ry in AISC (m).</summary>
    public double Ry => Math.Sqrt(Iy / A);

    /// <summary>Mass per metre for a given density (kg/m).</summary>
    public double MassPerLength(double density) => A * density;

    /// <summary>Solid rectangle: width <paramref name="b"/> along local z, height <paramref name="h"/> along local y (m).</summary>
    public static SectionProperties Rectangle(string name, double b, double h)
    {
        Positive(b, nameof(b)); Positive(h, nameof(h));
        double a = Math.Max(b, h), c = Math.Min(b, h);
        // Roark: J = a·c³·[1/3 − 0.21 (c/a)(1 − c⁴/12a⁴)]
        double j = a * c * c * c * (1.0 / 3 - 0.21 * (c / a) * (1 - Math.Pow(c / a, 4) / 12));
        return new SectionProperties
        {
            Name = name, Shape = SectionShape.Rectangle, A = b * h,
            Iz = b * h * h * h / 12, Iy = h * b * b * b / 12, J = j,
            Avy = 5.0 / 6 * b * h, Avz = 5.0 / 6 * b * h,
            Sz = b * h * h / 6, Sy = h * b * b / 6, Zz = b * h * h / 4, Zy = h * b * b / 4,
            Depth = h, Width = b, Outline = Polygon2.Rectangle(b, h, new Vec2(-b / 2, -h / 2)),
        };
    }

    /// <summary>Solid circle of diameter <paramref name="d"/> (m).</summary>
    public static SectionProperties Circle(string name, double d)
    {
        Positive(d, nameof(d));
        double a = Math.PI * d * d / 4, i = Math.PI * Math.Pow(d, 4) / 64;
        return new SectionProperties
        {
            Name = name, Shape = SectionShape.Circle, A = a, Iy = i, Iz = i, J = 2 * i,
            Avy = 0.9 * a, Avz = 0.9 * a, Sy = i / (d / 2), Sz = i / (d / 2), Zy = d * d * d / 6, Zz = d * d * d / 6,
            Depth = d, Width = d, Outline = Polygon2.Circle(Vec2.Zero, d / 2, 32),
        };
    }

    /// <summary>Circular hollow section of outside diameter <paramref name="d"/> and wall <paramref name="t"/> (m).</summary>
    public static SectionProperties Pipe(string name, double d, double t)
    {
        Positive(d, nameof(d)); Positive(t, nameof(t));
        if (2 * t >= d) throw new ArgumentException("Wall thickness must be less than half the diameter.", nameof(t));
        double di = d - 2 * t;
        double a = Math.PI * (d * d - di * di) / 4, i = Math.PI * (Math.Pow(d, 4) - Math.Pow(di, 4)) / 64;
        return new SectionProperties
        {
            Name = name, Shape = SectionShape.Pipe, A = a, Iy = i, Iz = i, J = 2 * i,
            Avy = a / 2, Avz = a / 2, Sy = i / (d / 2), Sz = i / (d / 2),
            Zy = (d * d * d - di * di * di) / 6, Zz = (d * d * d - di * di * di) / 6,
            Depth = d, Width = d, FlangeThickness = t, WebThickness = t,
            Outline = new Polygon2(Polygon2.Circle(Vec2.Zero, d / 2, 32).Outer, [Polygon2.Circle(Vec2.Zero, di / 2, 32).Outer]),
        };
    }

    /// <summary>
    /// Rectangular hollow section, width <paramref name="b"/> (local z), height <paramref name="h"/> (local y),
    /// uniform wall <paramref name="t"/> (m), square corners. J from Bredt's thin-wall formula 4·Am²·t / p.
    /// </summary>
    public static SectionProperties HollowRectangle(string name, double b, double h, double t)
    {
        Positive(b, nameof(b)); Positive(h, nameof(h)); Positive(t, nameof(t));
        if (2 * t >= Math.Min(b, h)) throw new ArgumentException("Wall thickness too large for the section.", nameof(t));
        double bi = b - 2 * t, hi = h - 2 * t;
        double am = (b - t) * (h - t), p = 2 * ((b - t) + (h - t));
        return new SectionProperties
        {
            Name = name, Shape = SectionShape.HollowRectangle, A = b * h - bi * hi,
            Iz = (b * h * h * h - bi * hi * hi * hi) / 12, Iy = (h * b * b * b - hi * bi * bi * bi) / 12,
            J = 4 * am * am * t / p, Avy = 2 * h * t, Avz = 2 * b * t,
            Sz = (b * h * h * h - bi * hi * hi * hi) / (6 * h), Sy = (h * b * b * b - hi * bi * bi * bi) / (6 * b),
            Zz = b * h * h / 4 - bi * hi * hi / 4, Zy = h * b * b / 4 - hi * bi * bi / 4,
            Depth = h, Width = b, FlangeThickness = t, WebThickness = t,
            Outline = new Polygon2(Polygon2.Rectangle(b, h, new Vec2(-b / 2, -h / 2)).Outer,
                [Polygon2.Rectangle(bi, hi, new Vec2(-bi / 2, -hi / 2)).Outer.Reverse()]),
        };
    }

    /// <summary>
    /// Doubly-symmetric rolled or welded I/H/WF shape: depth <paramref name="d"/>, flange width
    /// <paramref name="bf"/>, flange thickness <paramref name="tf"/>, web thickness <paramref name="tw"/> and
    /// root radius <paramref name="r"/> (m). Area and inertias include the four root fillets (as in the
    /// JIS G 3192 / SNI tables); J = Σ b·t³/3 and Cw = Iy·h₀²/4 with h₀ = d − tf (AISC Design Guide 9).
    /// </summary>
    public static SectionProperties ISection(string name, double d, double bf, double tf, double tw, double r = 0)
    {
        Positive(d, nameof(d)); Positive(bf, nameof(bf)); Positive(tf, nameof(tf)); Positive(tw, nameof(tw));
        if (2 * tf >= d) throw new ArgumentException("Flanges thicker than the section depth.", nameof(tf));
        double hw = d - 2 * tf;
        // Fillet: area (1 − π/4)·r², centroid 0.2234·r from each face of the corner.
        double af = (1 - Math.PI / 4) * r * r, e = r * (10 - 3 * Math.PI) / (12 - 3 * Math.PI);
        double a = 2 * bf * tf + hw * tw + 4 * af;
        double yf = d / 2 - tf - e, zf = tw / 2 + e;
        double iz = (bf * d * d * d - (bf - tw) * hw * hw * hw) / 12 + 4 * af * yf * yf;
        double iy = 2 * tf * bf * bf * bf / 12 + hw * tw * tw * tw / 12 + 4 * af * zf * zf;
        double j = (2 * bf * tf * tf * tf + hw * tw * tw * tw) / 3;
        double h0 = d - tf;
        double zz = bf * tf * (d - tf) + tw * hw * hw / 4 + 4 * af * yf;
        double zy = tf * bf * bf / 2 + hw * tw * tw / 4 + 4 * af * zf;
        var outline = new Polygon2(
        [
            new(-bf / 2, -d / 2), new(bf / 2, -d / 2), new(bf / 2, -d / 2 + tf), new(tw / 2, -d / 2 + tf),
            new(tw / 2, d / 2 - tf), new(bf / 2, d / 2 - tf), new(bf / 2, d / 2), new(-bf / 2, d / 2),
            new(-bf / 2, d / 2 - tf), new(-tw / 2, d / 2 - tf), new(-tw / 2, -d / 2 + tf), new(-bf / 2, -d / 2 + tf),
        ]);
        return new SectionProperties
        {
            Name = name, Shape = SectionShape.ISection, A = a, Iz = iz, Iy = iy, J = j,
            Avy = d * tw, Avz = 5.0 / 3 * bf * tf,
            Sz = iz / (d / 2), Sy = iy / (bf / 2), Zz = zz, Zy = zy, Cw = iy * h0 * h0 / 4,
            Depth = d, Width = bf, FlangeThickness = tf, WebThickness = tw, RootRadius = r, Outline = outline,
        };
    }

    /// <summary>
    /// Properties of an arbitrary polygon (with holes) given in local (z, y) coordinates (m): area, centroidal
    /// inertias, elastic and approximate plastic moduli, and the St Venant approximation J ≈ A⁴ / (4π²·Ip)
    /// for compact solid sections unless <paramref name="torsionConstant"/> is supplied. Principal axes are
    /// assumed to coincide with local y/z (the product of inertia is ignored).
    /// </summary>
    public static SectionProperties FromPolygon(string name, Polygon2 polygon, double? torsionConstant = null)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        double a = polygon.Area;
        if (!(a > 0)) throw new ArgumentException("Polygon has no area.", nameof(polygon));
        var c = polygon.Centroid;
        var centred = polygon.Translate(-c);
        var (ixx, iyy, _) = centred.SecondMomentsOfArea(); // Ix = ∫Y² dA (about local z), Iy = ∫X² dA (about local y)
        var bounds = centred.Bounds;
        double ymax = Math.Max(Math.Abs(bounds.Min.Y), Math.Abs(bounds.Max.Y));
        double zmax = Math.Max(Math.Abs(bounds.Min.X), Math.Abs(bounds.Max.X));
        double j = torsionConstant ?? Math.Pow(a, 4) / (4 * Math.PI * Math.PI * (ixx + iyy));
        return new SectionProperties
        {
            Name = name, Shape = SectionShape.General, A = a, Iz = ixx, Iy = iyy, J = j,
            Avy = 5.0 / 6 * a, Avz = 5.0 / 6 * a,
            Sz = ixx / ymax, Sy = iyy / zmax,
            Zz = PlasticModulus(centred, alongY: true), Zy = PlasticModulus(centred, alongY: false),
            Depth = bounds.Max.Y - bounds.Min.Y, Width = bounds.Max.X - bounds.Min.X, Outline = centred,
        };
    }

    /// <summary>
    /// Plastic modulus by bisection of the equal-area axis and numerical integration over thin strips
    /// (400 strips, adequate for design).
    /// </summary>
    private static double PlasticModulus(Polygon2 p, bool alongY)
    {
        var b = p.Bounds;
        double lo = alongY ? b.Min.Y : b.Min.X, hi = alongY ? b.Max.Y : b.Max.X;
        const int strips = 400;
        double h = (hi - lo) / strips;
        var widths = new double[strips];
        var centres = new double[strips];
        for (int s = 0; s < strips; s++)
        {
            double t = lo + (s + 0.5) * h;
            centres[s] = t;
            widths[s] = ChordLength(p, t, alongY);
        }
        double total = 0;
        for (int s = 0; s < strips; s++) total += widths[s] * h;
        // Equal-area axis.
        double acc = 0, axis = lo;
        for (int s = 0; s < strips; s++)
        {
            double da = widths[s] * h;
            if (acc + da >= total / 2)
            {
                axis = lo + s * h + (da > 0 ? (total / 2 - acc) / widths[s] : 0);
                break;
            }
            acc += da;
        }
        double z = 0;
        for (int s = 0; s < strips; s++) z += widths[s] * h * Math.Abs(centres[s] - axis);
        return z;
    }

    private static double ChordLength(Polygon2 p, double t, bool alongY)
    {
        var xs = new List<double>();
        void Ring(IReadOnlyList<Vec2> ring)
        {
            for (int i = 0; i < ring.Count; i++)
            {
                Vec2 a = ring[i], c = ring[(i + 1) % ring.Count];
                double ta = alongY ? a.Y : a.X, tc = alongY ? c.Y : c.X;
                if ((ta <= t && tc > t) || (tc <= t && ta > t))
                {
                    double u = (t - ta) / (tc - ta);
                    xs.Add(alongY ? a.X + u * (c.X - a.X) : a.Y + u * (c.Y - a.Y));
                }
            }
        }
        Ring(p.Outer);
        foreach (var h in p.Holes) Ring(h);
        xs.Sort();
        double len = 0;
        for (int i = 0; i + 1 < xs.Count; i += 2) len += xs[i + 1] - xs[i];
        return len;
    }

    private static void Positive(double v, string name)
    {
        if (!(v > 0) || !double.IsFinite(v)) throw new ArgumentOutOfRangeException(name, "Dimension must be positive.");
    }
}
