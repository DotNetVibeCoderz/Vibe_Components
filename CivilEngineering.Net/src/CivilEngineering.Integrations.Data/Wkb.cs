using System.Buffers.Binary;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Features;

namespace CivilEngineering.Integrations.Data;

/// <summary>
/// Well-Known Binary (OGC 06-103r4 Simple Features Access §8.2) and PostGIS Extended WKB (EWKB) for the 2D GIS
/// geometries. Writing produces little-endian ISO/OGC WKB, or EWKB with the SRID flag (0x20000000) when an SRID is given.
/// Reading accepts both byte orders, ISO Z/M/ZM type codes (1000/2000/3000 offsets) and EWKB Z/M/SRID flags; Z and M
/// values are skipped because the geometries are 2D. Polygon rings are written closed, as WKB requires.
/// </summary>
public static class Wkb
{
    private const uint EwkbZ = 0x80000000, EwkbM = 0x40000000, EwkbSrid = 0x20000000;

    /// <summary>Encodes a geometry as WKB, or as EWKB carrying <paramref name="srid"/> when it is positive.</summary>
    public static byte[] Write(GeoGeometry geometry, int srid = 0)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        var w = new Writer();
        WriteGeometry(w, geometry, srid > 0 ? srid : null);
        return w.ToArray();
    }

    /// <summary>Decodes WKB or EWKB. Empty points (NaN coordinates) and empty geometries become an empty collection.</summary>
    /// <exception cref="FormatException">Truncated or unsupported data.</exception>
    public static GeoGeometry Read(ReadOnlySpan<byte> wkb) => Read(wkb, out _);

    /// <summary>Decodes WKB or EWKB and reports the EWKB SRID (0 when absent).</summary>
    public static GeoGeometry Read(ReadOnlySpan<byte> wkb, out int srid)
    {
        var r = new Reader(wkb);
        srid = 0;
        try
        {
            return ReadGeometry(ref r, ref srid) ?? new GeoGeometryCollection([]);
        }
        catch (IndexOutOfRangeException ex) { throw new FormatException("Truncated WKB.", ex); }
        catch (ArgumentOutOfRangeException ex) { throw new FormatException("Truncated WKB.", ex); }
    }

    // ------------------------------------------------------------------ writing

    private static void WriteGeometry(Writer w, GeoGeometry g, int? srid)
    {
        uint code = g.Type switch
        {
            GeoGeometryType.Point => 1,
            GeoGeometryType.LineString => 2,
            GeoGeometryType.Polygon => 3,
            GeoGeometryType.MultiPoint => 4,
            GeoGeometryType.MultiLineString => 5,
            GeoGeometryType.MultiPolygon => 6,
            _ => 7,
        };
        w.Byte(1); // little endian
        w.UInt(srid is null ? code : code | EwkbSrid);
        if (srid is { } s) w.UInt((uint)s);
        switch (g)
        {
            case GeoPoint p:
                w.Point(p.Position);
                break;
            case GeoLineString l:
                w.Points(l.Points, close: false);
                break;
            case GeoPolygon p:
                w.UInt((uint)(1 + p.Holes.Count));
                w.Points(p.Exterior, close: true);
                foreach (var h in p.Holes) w.Points(h, close: true);
                break;
            case GeoMultiPoint mp:
                w.UInt((uint)mp.Points.Count);
                foreach (var p in mp.Points) WriteGeometry(w, new GeoPoint(p), null);
                break;
            case GeoMultiLineString ml:
                w.UInt((uint)ml.Lines.Count);
                foreach (var l in ml.Lines) WriteGeometry(w, l, null);
                break;
            case GeoMultiPolygon mp:
                w.UInt((uint)mp.Polygons.Count);
                foreach (var p in mp.Polygons) WriteGeometry(w, p, null);
                break;
            case GeoGeometryCollection gc:
                w.UInt((uint)gc.Geometries.Count);
                foreach (var m in gc.Geometries) WriteGeometry(w, m, null);
                break;
        }
    }

    private sealed class Writer
    {
        private byte[] _buf = new byte[256];
        private int _len;

        private Span<byte> Take(int n)
        {
            if (_len + n > _buf.Length) Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _len + n));
            var s = _buf.AsSpan(_len, n);
            _len += n;
            return s;
        }

        public void Byte(byte b) => Take(1)[0] = b;
        public void UInt(uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Take(4), v);
        public void Double(double v) => BinaryPrimitives.WriteDoubleLittleEndian(Take(8), v);
        public void Point(Vec2 p) { Double(p.X); Double(p.Y); }

        public void Points(IReadOnlyList<Vec2> pts, bool close)
        {
            UInt((uint)(pts.Count + (close ? 1 : 0)));
            foreach (var p in pts) Point(p);
            if (close) Point(pts[0]);
        }

        public byte[] ToArray() => _buf.AsSpan(0, _len).ToArray();
    }

    // ------------------------------------------------------------------ reading

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos;
        public bool Little;

        public readonly int Remaining => _data.Length - _pos;

        public byte Byte() => _data[_pos++];

        public uint UInt()
        {
            var s = _data.Slice(_pos, 4);
            _pos += 4;
            return Little ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
        }

        public double Double()
        {
            var s = _data.Slice(_pos, 8);
            _pos += 8;
            return Little ? BinaryPrimitives.ReadDoubleLittleEndian(s) : BinaryPrimitives.ReadDoubleBigEndian(s);
        }
    }

    private static GeoGeometry? ReadGeometry(ref Reader r, ref int srid)
    {
        byte order = r.Byte();
        if (order > 1) throw new FormatException($"Invalid WKB byte order {order}.");
        r.Little = order == 1;
        uint type = r.UInt();
        int dims = 2;
        if ((type & EwkbZ) != 0) dims++;
        if ((type & EwkbM) != 0) dims++;
        if ((type & EwkbSrid) != 0) srid = (int)r.UInt();
        type &= 0x0FFFFFFF;
        uint iso = type / 1000;
        if (iso is 1 or 2) dims = 3;
        else if (iso == 3) dims = 4;
        type %= 1000;
        int extra = dims - 2;

        switch (type)
        {
            case 1:
                var p = Coord(ref r, extra);
                return double.IsNaN(p.X) && double.IsNaN(p.Y) ? null : new GeoPoint(p);
            case 2:
                var line = Coords(ref r, extra);
                return line.Length == 0 ? null : new GeoLineString(line);
            case 3:
                return ReadPolygon(ref r, extra);
            case 4:
            case 5:
            case 6:
            case 7:
                uint n = r.UInt();
                var parts = new List<GeoGeometry>((int)Math.Min(n, 1024));
                for (uint i = 0; i < n; i++)
                {
                    int ignored = 0;
                    var part = ReadGeometry(ref r, ref ignored);
                    if (part is not null) parts.Add(part);
                }
                return type switch
                {
                    4 => new GeoMultiPoint(parts.Select(g => ((GeoPoint)g).Position)),
                    5 => new GeoMultiLineString(parts.Cast<GeoLineString>()),
                    6 => new GeoMultiPolygon(parts.Cast<GeoPolygon>()),
                    _ => new GeoGeometryCollection(parts),
                };
            default:
                throw new FormatException($"Unsupported WKB geometry type {type}.");
        }
    }

    private static GeoPolygon? ReadPolygon(ref Reader r, int extra)
    {
        uint rings = r.UInt();
        if (rings == 0) return null;
        var shell = Coords(ref r, extra);
        var holes = new List<Vec2[]>();
        for (uint i = 1; i < rings; i++) holes.Add(Coords(ref r, extra));
        return new GeoPolygon(shell, holes);
    }

    private static Vec2 Coord(ref Reader r, int extra)
    {
        var v = new Vec2(r.Double(), r.Double());
        for (int i = 0; i < extra; i++) r.Double();
        return v;
    }

    private static Vec2[] Coords(ref Reader r, int extra)
    {
        uint n = r.UInt();
        if (n > (uint)(r.Remaining / (8 * (2 + extra)))) throw new FormatException("Truncated WKB.");
        var pts = new Vec2[n];
        for (int i = 0; i < pts.Length; i++) pts[i] = Coord(ref r, extra);
        return pts;
    }
}
