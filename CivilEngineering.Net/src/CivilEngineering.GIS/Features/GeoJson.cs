using System.Globalization;
using System.Text;
using System.Text.Json;
using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.GIS.Features;

/// <summary>
/// GeoJSON (RFC 7946) reader and writer built on System.Text.Json's DOM and <see cref="Utf8JsonWriter"/>
/// (reflection-free, AOT-safe). Accepts a FeatureCollection, a single Feature or a bare geometry. The legacy
/// 2008 "crs" member (e.g. <c>urn:ogc:def:crs:EPSG::32748</c>) is read into <see cref="FeatureCollection.Epsg"/>
/// and written when the EPSG is not 4326. Z/M ordinates are ignored on read.
/// </summary>
public static class GeoJson
{
    /// <summary>Parses GeoJSON text.</summary>
    /// <exception cref="FormatException">Malformed or unsupported GeoJSON.</exception>
    public static FeatureCollection Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return ReadRoot(doc.RootElement);
        }
        catch (JsonException ex)
        {
            throw new FormatException("Invalid JSON: " + ex.Message, ex);
        }
        catch (ArgumentException ex)
        {
            throw new FormatException("Invalid GeoJSON geometry: " + ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new FormatException("Invalid GeoJSON value: " + ex.Message, ex);
        }
    }

    /// <summary>Reads a GeoJSON file.</summary>
    public static FeatureCollection ReadFile(string path) => Read(File.ReadAllText(path));

    /// <summary>Parses a GeoJSON geometry object.</summary>
    public static GeoGeometry ReadGeometry(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseGeometry(doc.RootElement) ?? throw new FormatException("Geometry is null.");
    }

    private static FeatureCollection ReadRoot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("GeoJSON root must be an object.");
        string type = GetType(root);
        int? epsg = ParseCrs(root);
        switch (type)
        {
            case "FeatureCollection":
            {
                var fc = new FeatureCollection(epsg);
                if (root.TryGetProperty("features", out var feats))
                {
                    if (feats.ValueKind != JsonValueKind.Array) throw new FormatException("'features' must be an array.");
                    foreach (var f in feats.EnumerateArray()) fc.Add(ParseFeature(f));
                }
                return fc;
            }
            case "Feature":
                return new FeatureCollection([ParseFeature(root)], epsg);
            default:
                return new FeatureCollection([new Feature(ParseGeometry(root))], epsg);
        }
    }

    private static string GetType(JsonElement obj) =>
        obj.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString()!
            : throw new FormatException("GeoJSON object has no 'type' member.");

    private static int? ParseCrs(JsonElement root)
    {
        if (!root.TryGetProperty("crs", out var crs) || crs.ValueKind != JsonValueKind.Object) return null;
        if (!crs.TryGetProperty("properties", out var props) || !props.TryGetProperty("name", out var nameEl)) return null;
        string? name = nameEl.GetString();
        if (string.IsNullOrEmpty(name)) return null;
        if (name.Contains("CRS84", StringComparison.OrdinalIgnoreCase)) return 4326;
        int i = name.Length - 1;
        while (i >= 0 && char.IsDigit(name[i])) i--;
        return int.TryParse(name.AsSpan(i + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int code) ? code : null;
    }

    private static Feature ParseFeature(JsonElement f)
    {
        if (f.ValueKind != JsonValueKind.Object || GetType(f) != "Feature") throw new FormatException("Expected a Feature object.");
        GeoGeometry? geom = f.TryGetProperty("geometry", out var g) ? ParseGeometry(g) : null;
        string? id = null;
        if (f.TryGetProperty("id", out var idEl))
            id = idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : idEl.ValueKind == JsonValueKind.Number ? idEl.GetRawText() : null;
        var feature = new Feature(geom, null, id);
        if (f.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object)
            foreach (var p in props.EnumerateObject()) feature.Properties[p.Name] = ToValue(p.Value);
        return feature;
    }

    private static object? ToValue(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => e.Clone(),
    };

    private static GeoGeometry? ParseGeometry(JsonElement g)
    {
        if (g.ValueKind == JsonValueKind.Null) return null;
        if (g.ValueKind != JsonValueKind.Object) throw new FormatException("Geometry must be an object or null.");
        string type = GetType(g);
        if (type == "GeometryCollection")
        {
            if (!g.TryGetProperty("geometries", out var gs) || gs.ValueKind != JsonValueKind.Array)
                throw new FormatException("GeometryCollection requires a 'geometries' array.");
            return new GeoGeometryCollection(gs.EnumerateArray().Select(x => ParseGeometry(x) ?? throw new FormatException("Null member in GeometryCollection.")));
        }
        if (!g.TryGetProperty("coordinates", out var c) || c.ValueKind != JsonValueKind.Array)
            throw new FormatException($"{type} requires a 'coordinates' array.");
        return type switch
        {
            "Point" => new GeoPoint(Position(c)),
            "MultiPoint" => new GeoMultiPoint(Positions(c)),
            "LineString" => new GeoLineString(Positions(c)),
            "MultiLineString" => new GeoMultiLineString(c.EnumerateArray().Select(l => new GeoLineString(Positions(l)))),
            "Polygon" => ParsePolygon(c),
            "MultiPolygon" => new GeoMultiPolygon(c.EnumerateArray().Select(ParsePolygon)),
            _ => throw new FormatException($"Unsupported geometry type '{type}'."),
        };
    }

    private static GeoPolygon ParsePolygon(JsonElement rings)
    {
        var list = rings.EnumerateArray().Select(Positions).ToList();
        if (list.Count == 0) throw new FormatException("Polygon has no rings.");
        return new GeoPolygon(list[0], list.Skip(1));
    }

    private static Vec2 Position(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Array || p.GetArrayLength() < 2) throw new FormatException("A position needs at least two numbers.");
        return new Vec2(p[0].GetDouble(), p[1].GetDouble());
    }

    private static List<Vec2> Positions(JsonElement arr)
    {
        if (arr.ValueKind != JsonValueKind.Array) throw new FormatException("Expected an array of positions.");
        var list = new List<Vec2>(arr.GetArrayLength());
        foreach (var p in arr.EnumerateArray()) list.Add(Position(p));
        return list;
    }

    /// <summary>Serialises a feature collection to GeoJSON text. Polygon rings are written closed, exterior CCW / holes CW (RFC 7946 §3.1.6).</summary>
    public static string Write(FeatureCollection collection, bool indented = false)
    {
        ArgumentNullException.ThrowIfNull(collection);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
        {
            w.WriteStartObject();
            w.WriteString("type", "FeatureCollection");
            if (collection.Epsg is int epsg && epsg != 4326)
            {
                w.WriteStartObject("crs");
                w.WriteString("type", "name");
                w.WriteStartObject("properties");
                w.WriteString("name", $"urn:ogc:def:crs:EPSG::{epsg}");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            var bounds = collection.Bounds;
            if (!bounds.IsEmpty)
            {
                w.WriteStartArray("bbox");
                w.WriteNumberValue(bounds.Min.X); w.WriteNumberValue(bounds.Min.Y);
                w.WriteNumberValue(bounds.Max.X); w.WriteNumberValue(bounds.Max.Y);
                w.WriteEndArray();
            }
            w.WriteStartArray("features");
            foreach (var f in collection) WriteFeature(w, f);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Writes a feature collection to a file.</summary>
    public static void WriteFile(string path, FeatureCollection collection, bool indented = true) =>
        File.WriteAllText(path, Write(collection, indented));

    /// <summary>Serialises one geometry to GeoJSON text.</summary>
    public static string WriteGeometry(GeoGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) WriteGeometry(w, geometry);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteFeature(Utf8JsonWriter w, Feature f)
    {
        w.WriteStartObject();
        w.WriteString("type", "Feature");
        if (f.Id is not null) w.WriteString("id", f.Id);
        w.WritePropertyName("geometry");
        if (f.Geometry is null) w.WriteNullValue();
        else WriteGeometry(w, f.Geometry);
        w.WriteStartObject("properties");
        foreach (var (k, v) in f.Properties)
        {
            w.WritePropertyName(k);
            WriteValue(w, v);
        }
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null: w.WriteNullValue(); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case double d when double.IsFinite(d): w.WriteNumberValue(d); break;
            case double: w.WriteNullValue(); break;
            case float fl when float.IsFinite(fl): w.WriteNumberValue(fl); break;
            case int i: w.WriteNumberValue(i); break;
            case long l: w.WriteNumberValue(l); break;
            case decimal m: w.WriteNumberValue(m); break;
            case JsonElement e: e.WriteTo(w); break;
            case IFormattable fm: w.WriteStringValue(fm.ToString(null, CultureInfo.InvariantCulture)); break;
            default: w.WriteStringValue(v.ToString()); break;
        }
    }

    private static void WriteGeometry(Utf8JsonWriter w, GeoGeometry g)
    {
        w.WriteStartObject();
        w.WriteString("type", g.Type.ToString());
        switch (g)
        {
            case GeoPoint p:
                w.WritePropertyName("coordinates");
                WritePosition(w, p.Position);
                break;
            case GeoMultiPoint mp:
                w.WritePropertyName("coordinates");
                WritePositions(w, mp.Points, false);
                break;
            case GeoLineString ls:
                w.WritePropertyName("coordinates");
                WritePositions(w, ls.Points, false);
                break;
            case GeoMultiLineString mls:
                w.WriteStartArray("coordinates");
                foreach (var l in mls.Lines) WritePositions(w, l.Points, false);
                w.WriteEndArray();
                break;
            case GeoPolygon poly:
                w.WritePropertyName("coordinates");
                WritePolygon(w, poly);
                break;
            case GeoMultiPolygon mpoly:
                w.WriteStartArray("coordinates");
                foreach (var p in mpoly.Polygons) WritePolygon(w, p);
                w.WriteEndArray();
                break;
            case GeoGeometryCollection gc:
                w.WriteStartArray("geometries");
                foreach (var x in gc.Geometries) WriteGeometry(w, x);
                w.WriteEndArray();
                break;
        }
        w.WriteEndObject();
    }

    private static void WritePolygon(Utf8JsonWriter w, GeoPolygon p)
    {
        w.WriteStartArray();
        WriteRing(w, p.Exterior, ccw: true);
        foreach (var h in p.Holes) WriteRing(w, h, ccw: false);
        w.WriteEndArray();
    }

    private static void WriteRing(Utf8JsonWriter w, IReadOnlyList<Vec2> ring, bool ccw)
    {
        bool isCcw = CivilEngineering.Geometry.Primitives.Polygon2.SignedArea(ring) > 0;
        IReadOnlyList<Vec2> r = isCcw == ccw ? ring : ring.Reverse().ToArray();
        WritePositions(w, r, close: true);
    }

    private static void WritePositions(Utf8JsonWriter w, IReadOnlyList<Vec2> pts, bool close)
    {
        w.WriteStartArray();
        foreach (var p in pts) WritePosition(w, p);
        if (close && pts.Count > 0) WritePosition(w, pts[0]);
        w.WriteEndArray();
    }

    private static void WritePosition(Utf8JsonWriter w, Vec2 p)
    {
        w.WriteStartArray();
        w.WriteNumberValue(p.X);
        w.WriteNumberValue(p.Y);
        w.WriteEndArray();
    }
}
