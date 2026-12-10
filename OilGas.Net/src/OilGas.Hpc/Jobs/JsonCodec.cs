using System.Text.Json;
using OilGas.Numerics;

namespace OilGas.Hpc.Jobs;

/// <summary>Reflection-free JSON helpers for arrays and <see cref="Distribution"/>s (AOT/trim safe).</summary>
public static class JsonCodec
{
    /// <summary>Write a named numeric array (doubles are written in shortest round-trip form, so values survive exactly).</summary>
    public static void WriteArray(Utf8JsonWriter w, string name, ReadOnlySpan<double> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values) w.WriteNumberValue(v);
        w.WriteEndArray();
    }

    /// <summary>Write a named integer array.</summary>
    public static void WriteArray(Utf8JsonWriter w, string name, ReadOnlySpan<int> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values) w.WriteNumberValue(v);
        w.WriteEndArray();
    }

    /// <summary>Read a numeric array (null/undefined = empty).</summary>
    public static double[] ReadDoubles(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array) return [];
        var r = new double[e.GetArrayLength()];
        int i = 0;
        foreach (var x in e.EnumerateArray()) r[i++] = x.GetDouble();
        return r;
    }

    /// <summary>Read an integer array.</summary>
    public static int[] ReadInts(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array) return [];
        var r = new int[e.GetArrayLength()];
        int i = 0;
        foreach (var x in e.EnumerateArray()) r[i++] = x.GetInt32();
        return r;
    }

    /// <summary>Optional double property.</summary>
    public static double Get(JsonElement o, string name, double fallback) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

    /// <summary>Optional int property.</summary>
    public static int Get(JsonElement o, string name, int fallback) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : fallback;

    /// <summary>Optional bool property.</summary>
    public static bool Get(JsonElement o, string name, bool fallback) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : fallback;

    /// <summary>Optional string property.</summary>
    public static string? Get(JsonElement o, string name, string? fallback) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : fallback;

    /// <summary>
    /// Write a distribution as <c>{"type":"triangular","min":..,"mode":..,"max":..}</c> (types: constant, uniform, normal, lognormal, triangular).
    /// </summary>
    public static void WriteDistribution(Utf8JsonWriter w, Distribution d)
    {
        w.WriteStartObject();
        switch (d)
        {
            case Constant c: w.WriteString("type", "constant"); w.WriteNumber("value", c.Value); break;
            case UniformDist u: w.WriteString("type", "uniform"); w.WriteNumber("min", u.Min); w.WriteNumber("max", u.Max); break;
            case NormalDist n: w.WriteString("type", "normal"); w.WriteNumber("mean", n.Mean); w.WriteNumber("stdDev", n.StdDev); break;
            case LogNormalDist l: w.WriteString("type", "lognormal"); w.WriteNumber("mu", l.Mu); w.WriteNumber("sigma", l.Sigma); break;
            case TriangularDist t: w.WriteString("type", "triangular"); w.WriteNumber("min", t.Min); w.WriteNumber("mode", t.Mode); w.WriteNumber("max", t.Max); break;
            default: throw new NotSupportedException($"Distribution {d.GetType().Name} cannot be serialized.");
        }
        w.WriteEndObject();
    }

    /// <summary>Read a distribution written by <see cref="WriteDistribution"/>.</summary>
    public static Distribution ReadDistribution(JsonElement e) => e.GetProperty("type").GetString() switch
    {
        "constant" => new Constant(e.GetProperty("value").GetDouble()),
        "uniform" => new UniformDist(e.GetProperty("min").GetDouble(), e.GetProperty("max").GetDouble()),
        "normal" => new NormalDist(e.GetProperty("mean").GetDouble(), e.GetProperty("stdDev").GetDouble()),
        "lognormal" => new LogNormalDist(e.GetProperty("mu").GetDouble(), e.GetProperty("sigma").GetDouble()),
        "triangular" => new TriangularDist(e.GetProperty("min").GetDouble(), e.GetProperty("mode").GetDouble(), e.GetProperty("max").GetDouble()),
        var t => throw new NotSupportedException($"Unknown distribution type '{t}'."),
    };
}
