namespace CivilEngineering.Visualization.Colors;

/// <summary>A colour stop: normalised position in [0, 1] and colour.</summary>
public readonly record struct ColorStop(double Position, Rgba Color);

/// <summary>A legend entry: data value (in the data's own unit) and the colour drawn for it.</summary>
public readonly record struct LegendStop(double Value, Rgba Color);

/// <summary>
/// Continuous colour map from a normalised parameter t ∈ [0, 1] to a colour, by piecewise-linear
/// interpolation between sorted stops (or an analytic function for Turbo).
/// </summary>
public sealed class ColorMap
{
    private readonly ColorStop[] _stops;
    private readonly Func<double, Rgba>? _function;

    /// <summary>Display name, e.g. "viridis".</summary>
    public string Name { get; }

    /// <summary>True for diverging maps whose midpoint (t = 0.5) is a neutral colour.</summary>
    public bool IsDiverging { get; }

    /// <summary>Stops sorted by position (sampled for analytic maps).</summary>
    public IReadOnlyList<ColorStop> Stops => _stops;

    /// <summary>Creates a map from at least two stops; positions are sorted and must lie in [0, 1].</summary>
    /// <exception cref="ArgumentException">Fewer than two stops or a position outside [0, 1].</exception>
    public ColorMap(string name, IEnumerable<ColorStop> stops, bool isDiverging = false)
    {
        ArgumentNullException.ThrowIfNull(stops);
        _stops = [.. stops];
        if (_stops.Length < 2) throw new ArgumentException("A colour map needs at least two stops.", nameof(stops));
        foreach (var s in _stops)
            if (s.Position is < 0 or > 1 || double.IsNaN(s.Position))
                throw new ArgumentException($"Stop position {s.Position} is outside [0, 1].", nameof(stops));
        Array.Sort(_stops, (a, b) => a.Position.CompareTo(b.Position));
        Name = name;
        IsDiverging = isDiverging;
    }

    private ColorMap(string name, Func<double, Rgba> function, int samples)
    {
        Name = name;
        _function = function;
        _stops = new ColorStop[samples];
        for (int i = 0; i < samples; i++)
        {
            double t = i / (double)(samples - 1);
            _stops[i] = new ColorStop(t, function(t));
        }
    }

    /// <summary>Colour for a normalised parameter (clamped to [0, 1]; NaN maps to transparent).</summary>
    public Rgba Map(double t)
    {
        if (double.IsNaN(t)) return Rgba.Transparent;
        t = Math.Clamp(t, 0, 1);
        if (_function is not null) return _function(t);
        if (t <= _stops[0].Position) return _stops[0].Color;
        if (t >= _stops[^1].Position) return _stops[^1].Color;
        int lo = 0, hi = _stops.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >>> 1;
            if (_stops[mid].Position <= t) lo = mid; else hi = mid;
        }
        var a = _stops[lo];
        var b = _stops[hi];
        double span = b.Position - a.Position;
        return Rgba.Lerp(a.Color, b.Color, span <= 0 ? 0 : (t - a.Position) / span);
    }

    /// <summary>Colour for <paramref name="value"/> scaled linearly from [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public Rgba Map(double value, double min, double max) =>
        Map(max > min ? (value - min) / (max - min) : 0.5);

    /// <summary>Precomputes a 256-entry lookup table for fast per-pixel mapping.</summary>
    public Rgba[] ToLookupTable(int size = 256)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 2);
        var lut = new Rgba[size];
        for (int i = 0; i < size; i++) lut[i] = Map(i / (double)(size - 1));
        return lut;
    }

    /// <summary>
    /// Evenly spaced legend stops over [<paramref name="min"/>, <paramref name="max"/>] (inclusive),
    /// in the data's unit.
    /// </summary>
    public IReadOnlyList<LegendStop> LegendStops(double min, double max, int count = 5)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        var result = new LegendStop[count];
        for (int i = 0; i < count; i++)
        {
            double t = i / (double)(count - 1);
            double v = min + (max - min) * t;
            result[i] = new LegendStop(v, Map(t));
        }
        return result;
    }

    /// <summary>Reversed copy of the map.</summary>
    public ColorMap Reversed() =>
        new(Name + "_r", _stops.Select(s => new ColorStop(1 - s.Position, s.Color)), IsDiverging);

    /// <summary>Perceptually uniform sequential map (matplotlib "viridis"), dark purple → yellow.</summary>
    public static ColorMap Viridis { get; } = new("viridis", Hex(
        "#440154", "#482475", "#414487", "#355f8d", "#2a788e", "#21918c", "#22a884", "#44bf70", "#7ad151", "#bddf26", "#fde725"));

    /// <summary>
    /// Google "Turbo" rainbow map (polynomial approximation by Mikhailov/Du), suited to
    /// fine-detail scalar fields such as stress or depth.
    /// </summary>
    public static ColorMap Turbo { get; } = new("turbo", TurboFunction, 33);

    /// <summary>Terrain map (matplotlib "terrain"): deep water → shore → lowland green → highland brown → snow.</summary>
    public static ColorMap Terrain { get; } = new("terrain",
    [
        new(0.00, Rgba.FromFloats(0.2, 0.2, 0.6)),
        new(0.15, Rgba.FromFloats(0.0, 0.6, 1.0)),
        new(0.25, Rgba.FromFloats(0.0, 0.8, 0.4)),
        new(0.50, Rgba.FromFloats(1.0, 1.0, 0.6)),
        new(0.75, Rgba.FromFloats(0.5, 0.36, 0.33)),
        new(1.00, Rgba.FromFloats(1.0, 1.0, 1.0)),
    ]);

    /// <summary>Moreland "cool-warm" diverging map: blue → neutral grey (t = 0.5) → red.</summary>
    public static ColorMap CoolWarm { get; } = new("coolwarm", Hex(
        "#3b4cc0", "#5977e3", "#7b9ff9", "#9ebeff", "#c0d4f5", "#dddcdc", "#f2cbb7", "#f7ac8e", "#ee8468", "#d65244", "#b40426"), isDiverging: true);

    /// <summary>Single-hue sequential blue ramp (light → dark), for magnitudes on a light background.</summary>
    public static ColorMap Blues { get; } = new("blues", Hex(
        "#cce3fd", "#9dc8f7", "#6aabf1", "#338ced", "#2370cd", "#1757ac", "#0e3d7e"));

    /// <summary>Linear grey ramp (black → white), for hillshades.</summary>
    public static ColorMap Grayscale { get; } = new("grayscale", [new(0, Rgba.Black), new(1, Rgba.White)]);

    /// <summary>Looks up a built-in map by case-insensitive name (viridis, turbo, terrain, coolwarm, blues, grayscale).</summary>
    /// <exception cref="ArgumentException">Unknown name.</exception>
    public static ColorMap ByName(string name) => name.ToLowerInvariant() switch
    {
        "viridis" => Viridis,
        "turbo" => Turbo,
        "terrain" => Terrain,
        "coolwarm" or "cool-warm" => CoolWarm,
        "blues" => Blues,
        "gray" or "grey" or "grayscale" or "greyscale" => Grayscale,
        _ => throw new ArgumentException($"Unknown colour map '{name}'.", nameof(name)),
    };

    private static ColorStop[] Hex(params string[] colors)
    {
        var stops = new ColorStop[colors.Length];
        for (int i = 0; i < colors.Length; i++) stops[i] = new ColorStop(i / (double)(colors.Length - 1), Rgba.FromHex(colors[i]));
        return stops;
    }

    private static Rgba TurboFunction(double t)
    {
        double r = 0.13572138 + t * (4.61539260 + t * (-42.66032258 + t * (132.13108234 + t * (-152.94239396 + t * 59.28637943))));
        double g = 0.09140261 + t * (2.19418839 + t * (4.84296658 + t * (-14.18503333 + t * (4.27729857 + t * 2.82956604))));
        double b = 0.10667330 + t * (12.64194608 + t * (-60.58204836 + t * (110.36276771 + t * (-89.90310912 + t * 27.34824973))));
        return Rgba.FromFloats(r, g, b);
    }
}
