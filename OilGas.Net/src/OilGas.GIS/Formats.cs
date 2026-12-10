using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace OilGas.GIS;

/// <summary>
/// GeoJSON (RFC 7946) writer and reader built on <see cref="Utf8JsonWriter"/> / <see cref="JsonDocument"/> (no reflection, AOT-safe).
/// Coordinates are written as [lon, lat].
/// </summary>
public static class GeoJson
{
    /// <summary>Serialize features as a FeatureCollection string. When <paramref name="layerName"/> is set it is written as property "layer".</summary>
    public static string Write(IEnumerable<GeoFeature> features, bool indented = false, string? layerName = null)
    {
        using var ms = new MemoryStream();
        Write(ms, features, indented, layerName);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Serialize all layers of a project into one FeatureCollection (each feature gets "layer" and "layerKind" properties).</summary>
    public static string Write(GeoProject project, bool indented = false)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
        {
            w.WriteStartObject();
            w.WriteString("type", "FeatureCollection");
            w.WriteString("name", project.Name);
            w.WriteStartArray("features");
            foreach (var l in project.Layers)
                foreach (var f in l.Features) WriteFeature(w, f, l.Name, l.Kind.ToString());
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Serialize features to a stream.</summary>
    public static void Write(Stream stream, IEnumerable<GeoFeature> features, bool indented = false, string? layerName = null)
    {
        using var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented });
        w.WriteStartObject();
        w.WriteString("type", "FeatureCollection");
        w.WriteStartArray("features");
        foreach (var f in features) WriteFeature(w, f, layerName, null);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>Write one Feature object.</summary>
    public static void WriteFeature(Utf8JsonWriter w, GeoFeature f, string? layer = null, string? layerKind = null)
    {
        w.WriteStartObject();
        w.WriteString("type", "Feature");
        w.WriteString("id", f.Id);
        w.WritePropertyName("geometry");
        WriteGeometry(w, f.Geometry);
        w.WriteStartObject("properties");
        if (layer is not null) w.WriteString("layer", layer);
        if (layerKind is not null) w.WriteString("layerKind", layerKind);
        foreach (var (k, v) in f.Properties)
        {
            switch (v)
            {
                case null: w.WriteNull(k); break;
                case string s: w.WriteString(k, s); break;
                case bool b: w.WriteBoolean(k, b); break;
                case double d: if (double.IsFinite(d)) w.WriteNumber(k, d); else w.WriteNull(k); break;
                case float fl: w.WriteNumber(k, fl); break;
                case int i: w.WriteNumber(k, i); break;
                case long l: w.WriteNumber(k, l); break;
                case decimal m: w.WriteNumber(k, m); break;
                case DateTime dt: w.WriteString(k, dt.ToString("O", CultureInfo.InvariantCulture)); break;
                case IFormattable fm: w.WriteString(k, fm.ToString(null, CultureInfo.InvariantCulture)); break;
                default: w.WriteString(k, v.ToString()); break;
            }
        }
        w.WriteEndObject();
        w.WriteEndObject();
    }

    /// <summary>Write a geometry object.</summary>
    public static void WriteGeometry(Utf8JsonWriter w, Geometry g)
    {
        w.WriteStartObject();
        switch (g)
        {
            case PointGeometry p:
                w.WriteString("type", "Point");
                w.WritePropertyName("coordinates");
                WritePos(w, p.Coordinate);
                break;
            case LineStringGeometry l:
                w.WriteString("type", "LineString");
                w.WriteStartArray("coordinates");
                foreach (var c in l.Coordinates) WritePos(w, c);
                w.WriteEndArray();
                break;
            case PolygonGeometry pg:
                w.WriteString("type", "Polygon");
                w.WriteStartArray("coordinates");
                foreach (var ring in pg.Rings)
                {
                    w.WriteStartArray();
                    foreach (var c in ring) WritePos(w, c);
                    if (ring.Length > 0 && ring[0] != ring[^1]) WritePos(w, ring[0]); // GeoJSON rings must be closed
                    w.WriteEndArray();
                }
                w.WriteEndArray();
                break;
        }
        w.WriteEndObject();
    }

    private static void WritePos(Utf8JsonWriter w, GeoPoint p)
    {
        w.WriteStartArray();
        w.WriteNumberValue(Math.Round(p.Lon, 8));
        w.WriteNumberValue(Math.Round(p.Lat, 8));
        w.WriteEndArray();
    }

    /// <summary>Parse a FeatureCollection (or single Feature) into features. Unsupported geometry types are skipped.</summary>
    public static List<GeoFeature> Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<GeoFeature>();
        var root = doc.RootElement;
        string type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
        if (type == "FeatureCollection")
        {
            int i = 0;
            foreach (var fe in root.GetProperty("features").EnumerateArray())
            {
                var f = ReadFeature(fe, i++);
                if (f is not null) list.Add(f);
            }
        }
        else if (type == "Feature")
        {
            var f = ReadFeature(root, 0);
            if (f is not null) list.Add(f);
        }
        return list;
    }

    /// <summary>Parse a GeoJSON FeatureCollection with "layer"/"layerKind" properties back into a <see cref="GeoProject"/>.</summary>
    public static GeoProject ReadProject(string json, string defaultName = "Imported")
    {
        using var doc = JsonDocument.Parse(json);
        string name = doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : defaultName;
        var proj = new GeoProject(name);
        foreach (var f in Read(json))
        {
            string ln = f.GetString("layer") ?? "Features";
            var kind = Enum.TryParse<LayerKind>(f.GetString("layerKind"), out var k) ? k : LayerKind.Other;
            var layer = proj.Layers.Find(l => l.Name == ln);
            if (layer is null) { layer = new FeatureLayer(ln, kind); proj.Layers.Add(layer); }
            f.Properties.Remove("layer"); f.Properties.Remove("layerKind");
            layer.Features.Add(f);
        }
        return proj;
    }

    private static GeoFeature? ReadFeature(JsonElement fe, int index)
    {
        if (!fe.TryGetProperty("geometry", out var ge) || ge.ValueKind != JsonValueKind.Object) return null;
        Geometry? g = ReadGeometry(ge);
        if (g is null) return null;
        string id = fe.TryGetProperty("id", out var idEl) ? (idEl.ValueKind == JsonValueKind.String ? idEl.GetString()! : idEl.GetRawText()) : $"f{index}";
        var props = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (fe.TryGetProperty("properties", out var pe) && pe.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in pe.EnumerateObject())
            {
                props[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.Number => p.Value.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => null,
                    _ => p.Value.GetRawText(),
                };
            }
        }
        return new GeoFeature(id, g, props);
    }

    /// <summary>Parse a geometry object (Point, LineString, Polygon).</summary>
    public static Geometry? ReadGeometry(JsonElement ge)
    {
        string gt = ge.GetProperty("type").GetString() ?? "";
        var c = ge.GetProperty("coordinates");
        return gt switch
        {
            "Point" => new PointGeometry(Pos(c)),
            "LineString" => new LineStringGeometry(Positions(c)),
            "Polygon" => new PolygonGeometry(c.EnumerateArray().Select(Positions).ToArray()),
            _ => null,
        };
    }

    private static GeoPoint Pos(JsonElement a) => new(a[1].GetDouble(), a[0].GetDouble());

    private static GeoPoint[] Positions(JsonElement a)
    {
        var r = new GeoPoint[a.GetArrayLength()];
        int i = 0;
        foreach (var e in a.EnumerateArray()) r[i++] = Pos(e);
        return r;
    }
}

/// <summary>KML 2.2 export (Google Earth) with per-layer styles and ExtendedData attributes.</summary>
public static class Kml
{
    /// <summary>Export a project to a KML document string.</summary>
    public static string Write(GeoProject project)
    {
        var sb = new StringBuilder();
        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false), OmitXmlDeclaration = false };
        using (var sw = new StringWriterUtf8(sb))
        using (var w = XmlWriter.Create(sw, settings))
        {
            const string ns = "http://www.opengis.net/kml/2.2";
            w.WriteStartDocument();
            w.WriteStartElement("kml", ns);
            w.WriteStartElement("Document", ns);
            w.WriteElementString("name", ns, project.Name);
            foreach (var l in project.Layers)
            {
                w.WriteStartElement("Style", ns);
                w.WriteAttributeString("id", StyleId(l));
                string abgr = ToKmlColor(l.Color);
                w.WriteStartElement("IconStyle", ns); w.WriteElementString("color", ns, abgr); w.WriteElementString("scale", ns, "1.1"); w.WriteEndElement();
                w.WriteStartElement("LineStyle", ns); w.WriteElementString("color", ns, abgr); w.WriteElementString("width", ns, "3"); w.WriteEndElement();
                w.WriteStartElement("PolyStyle", ns); w.WriteElementString("color", ns, "55" + abgr[2..]); w.WriteEndElement();
                w.WriteEndElement();
            }
            foreach (var l in project.Layers)
            {
                w.WriteStartElement("Folder", ns);
                w.WriteElementString("name", ns, l.Name);
                foreach (var f in l.Features) WritePlacemark(w, ns, f, StyleId(l));
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndDocument();
        }
        return sb.ToString();
    }

    private static string StyleId(FeatureLayer l) => "style-" + l.Kind.ToString().ToLowerInvariant() + "-" + Math.Abs(l.Name.GetHashCode() % 10000);

    /// <summary>Convert #RRGGBB to KML aabbggrr.</summary>
    public static string ToKmlColor(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length != 6) return "ff0000ff";
        return "ff" + hex[4..6] + hex[2..4] + hex[0..2];
    }

    private static void WritePlacemark(XmlWriter w, string ns, GeoFeature f, string style)
    {
        w.WriteStartElement("Placemark", ns);
        w.WriteAttributeString("id", f.Id);
        w.WriteElementString("name", ns, f.Name);
        w.WriteElementString("styleUrl", ns, "#" + style);
        if (f.Properties.Count > 0)
        {
            w.WriteStartElement("ExtendedData", ns);
            foreach (var (k, v) in f.Properties)
            {
                w.WriteStartElement("Data", ns);
                w.WriteAttributeString("name", k);
                w.WriteElementString("value", ns, v is IFormattable fm ? fm.ToString(null, CultureInfo.InvariantCulture) : v?.ToString() ?? "");
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        switch (f.Geometry)
        {
            case PointGeometry p:
                w.WriteStartElement("Point", ns); w.WriteElementString("coordinates", ns, Coords([p.Coordinate])); w.WriteEndElement();
                break;
            case LineStringGeometry l:
                w.WriteStartElement("LineString", ns); w.WriteElementString("tessellate", ns, "1");
                w.WriteElementString("coordinates", ns, Coords(l.Coordinates)); w.WriteEndElement();
                break;
            case PolygonGeometry pg:
                w.WriteStartElement("Polygon", ns);
                for (int r = 0; r < pg.Rings.Length; r++)
                {
                    w.WriteStartElement(r == 0 ? "outerBoundaryIs" : "innerBoundaryIs", ns);
                    w.WriteStartElement("LinearRing", ns);
                    var ring = pg.Rings[r];
                    var closed = ring.Length > 0 && ring[0] != ring[^1] ? [.. ring, ring[0]] : ring;
                    w.WriteElementString("coordinates", ns, Coords(closed));
                    w.WriteEndElement(); w.WriteEndElement();
                }
                w.WriteEndElement();
                break;
        }
        w.WriteEndElement();
    }

    private static string Coords(GeoPoint[] pts)
    {
        var sb = new StringBuilder();
        foreach (var p in pts)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(p.Lon.ToString("0.########", CultureInfo.InvariantCulture)).Append(',')
              .Append(p.Lat.ToString("0.########", CultureInfo.InvariantCulture)).Append(",0");
        }
        return sb.ToString();
    }

    private sealed class StringWriterUtf8(StringBuilder sb) : StringWriter(sb, CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
