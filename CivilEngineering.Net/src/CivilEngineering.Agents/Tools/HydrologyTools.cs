using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.AI.Tools;
using CivilEngineering.Hydrology.Hydraulics;
using CivilEngineering.Hydrology.Rainfall;
using CivilEngineering.Hydrology.Runoff;
using static CivilEngineering.Agents.Tools.ToolJson;

namespace CivilEngineering.Agents.Tools;

/// <summary>Hydrology tools: rainfall frequency analysis, IDF, rational method and Manning hydraulics.</summary>
public static class HydrologyTools
{
    /// <summary>Creates the tools.</summary>
    public static IReadOnlyList<Tool> Create() =>
    [
        EngineeringTool.Create("hydrology_frequency_analysis",
            "Frequency analysis of annual maximum daily rainfall (SNI 2415:2016): fits Normal, Log-Normal, Gumbel and Log-Pearson III, tests them with Smirnov-Kolmogorov and returns design rainfall per return period.",
            JsonSchema.Object()
                .Array("annual_maxima_mm", "number", "Annual maximum rainfall in mm, one value per year (10 or more years recommended)", minItems: 5, maxItems: 1000)
                .Array("return_periods", "number", "Return periods in years (default 2, 5, 10, 25, 50, 100)", required: false, maxItems: 20),
            Frequency),

        EngineeringTool.Create("hydrology_idf",
            "Rainfall intensity-duration-frequency with the Mononobe formula I = R24/24 (24/t)^(2/3). Give r24_mm for one curve, or annual_maxima_mm to derive R24 by Gumbel for each return period.",
            JsonSchema.Object()
                .Number("r24_mm", "Design 24-hour rainfall R24 in mm", required: false, minimum: 0)
                .Array("annual_maxima_mm", "number", "Annual maximum daily rainfall in mm", required: false, minItems: 5, maxItems: 1000)
                .Array("return_periods", "number", "Return periods in years, used with annual_maxima_mm", required: false, maxItems: 20)
                .Array("durations_min", "number", "Durations in minutes (default 5 to 1440)", required: false, maxItems: 50),
            IdfCurves),

        EngineeringTool.Create("hydrology_rational",
            "Peak design discharge by the rational method Q = 0.278 C I A. Give intensity_mm_h, or r24_mm with tc_min, or r24_mm with channel_length_m and slope (Kirpich time of concentration, Mononobe intensity).",
            JsonSchema.Object()
                .Number("runoff_coefficient", "Runoff coefficient C", minimum: 0, maximum: 1)
                .Number("area_ha", "Catchment area in hectares (1 km2 = 100 ha)", minimum: 0)
                .Number("intensity_mm_h", "Rainfall intensity for the time of concentration, mm/h", required: false, minimum: 0)
                .Number("r24_mm", "24-hour design rainfall in mm", required: false, minimum: 0)
                .Number("tc_min", "Time of concentration in minutes", required: false, minimum: 0)
                .Number("channel_length_m", "Main channel length in m", required: false, minimum: 0)
                .Number("slope", "Average channel slope, m/m", required: false, minimum: 0),
            Rational),

        EngineeringTool.Create("hydrology_channel_sizing",
            "Sizes a drain for a design discharge with Manning's equation: standard circular pipe/culvert, rectangular channel, or best hydraulic trapezoidal channel with freeboard.",
            JsonSchema.Object()
                .Number("discharge_m3_s", "Design discharge in m3/s", minimum: 0)
                .Number("slope", "Bed slope, m/m", minimum: 0)
                .Number("manning_n", "Manning roughness n (default 0.015 concrete; earth 0.025)", required: false, minimum: 0.005, maximum: 0.3)
                .String("shape", "Section shape (default rectangular)", required: false, enumValues: ["rectangular", "trapezoidal", "circular"])
                .Number("side_slope", "Trapezoidal side slope, horizontal per 1 vertical (default 1)", required: false, minimum: 0, maximum: 10)
                .Number("width_to_depth", "Rectangular width/depth ratio (default 2)", required: false, minimum: 0.1, maximum: 50)
                .Number("max_depth_ratio", "Circular maximum depth/diameter (default 0.8)", required: false, minimum: 0.1, maximum: 0.938),
            Sizing),

        EngineeringTool.Create("hydrology_manning_flow",
            "Uniform flow in a given channel by Manning's equation. Give depth_m to get the discharge, or discharge_m3_s to get the normal depth. Also returns velocity, Froude number and critical depth.",
            JsonSchema.Object()
                .String("shape", "Section shape (default rectangular)", required: false, enumValues: ["rectangular", "trapezoidal", "circular"])
                .Number("width_m", "Bottom width, or diameter for circular, in m", minimum: 0)
                .Number("side_slope", "Trapezoidal side slope, horizontal per 1 vertical (default 1)", required: false, minimum: 0, maximum: 10)
                .Number("slope", "Bed slope, m/m", minimum: 0)
                .Number("manning_n", "Manning roughness n (default 0.015)", required: false, minimum: 0.005, maximum: 0.3)
                .Number("depth_m", "Flow depth in m", required: false, minimum: 0)
                .Number("discharge_m3_s", "Discharge in m3/s", required: false, minimum: 0),
            Manning),
    ];

    private static double[] Series(JsonElement args)
    {
        var data = args.GetDoubleArray("annual_maxima_mm");
        if (data.Any(v => !(v > 0))) throw new ToolInputException("'annual_maxima_mm' must contain only positive rainfall depths.");
        return data;
    }

    private static double[] Periods(JsonElement args)
    {
        var t = args.GetDoubleArray("return_periods");
        if (t.Any(v => !(v > 1))) throw new ToolInputException("'return_periods' must be greater than 1 year.");
        return t.Length == 0 ? [.. FrequencyAnalysis.StandardReturnPeriods] : t;
    }

    private static string Frequency(JsonElement args)
    {
        var data = Series(args);
        var fits = FrequencyAnalysis.FitAll(data, Periods(args));
        var st = fits[0].Statistics;
        var best = fits.MinBy(f => f.KolmogorovSmirnovD)!;
        var o = new JsonObject
        {
            ["years"] = st.Count, ["mean_mm"] = Num(st.Mean), ["std_dev_mm"] = Num(st.StandardDeviation), ["skewness"] = Num(st.Skewness, 4),
            ["best_fit"] = best.Distribution.ToString(),
            ["design_rainfall_mm"] = Array(Enumerable.Range(0, best.DesignValues.Count), i =>
            {
                var row = new JsonObject { ["return_period_years"] = Num(best.DesignValues[i].ReturnPeriod) };
                foreach (var f in fits) row[f.Distribution.ToString()] = Num(f.DesignValues[i].Value, 4);
                return row;
            }),
            ["goodness_of_fit"] = Array(fits, f => new JsonObject
            {
                ["distribution"] = f.Distribution.ToString(), ["ks_d"] = Num(f.KolmogorovSmirnovD, 4), ["critical_d_5pct"] = Num(f.KolmogorovSmirnovCritical, 4), ["passes"] = f.PassesKolmogorovSmirnov,
            }),
        };
        if (data.Length < 10) o["warning"] = "Fewer than 10 years of data: the long return periods are very uncertain.";
        return Write(o);
    }

    private static string IdfCurves(JsonElement args)
    {
        bool series = args.Has("annual_maxima_mm");
        if (series == args.Has("r24_mm")) throw new ToolInputException("Give either 'r24_mm' or 'annual_maxima_mm' (not both).");
        var durations = args.GetDoubleArray("durations_min");
        if (durations.Any(d => !(d > 0))) throw new ToolInputException("'durations_min' must be positive.");
        if (durations.Length == 0) durations = [.. Idf.StandardDurationsMinutes];
        return Write(IdfJson(series ? null : args.Positive("r24_mm"), series ? Series(args) : null, series ? Periods(args) : [], durations));
    }

    private static JsonObject IdfJson(double? r24, IReadOnlyList<double>? series, IReadOnlyList<double> returnPeriods, IReadOnlyList<double> durations)
    {
        var o = new JsonObject { ["method"] = "Mononobe" };
        (string Key, double R24)[] curves;
        if (r24 is { } r)
        {
            o["r24_mm"] = Num(r);
            curves = [("intensity_mm_h", r)];
        }
        else
        {
            var fit = FrequencyAnalysis.Gumbel(series!, returnPeriods);
            o["distribution"] = "Gumbel";
            o["design_rainfall_mm"] = Array(fit.DesignValues, v => new JsonObject { ["return_period_years"] = Num(v.ReturnPeriod), ["r24_mm"] = Num(v.Value) });
            curves = [.. fit.DesignValues.Select(v => ($"T{Num(v.ReturnPeriod)}_mm_h", v.Value))];
        }
        o["intensities"] = Array(durations, d =>
        {
            var row = new JsonObject { ["duration_min"] = Num(d) };
            foreach (var c in curves) row[c.Key] = Num(Idf.Mononobe(c.R24, d / 60), 4);
            return row;
        });
        return o;
    }

    private static string Rational(JsonElement args)
    {
        double c = args.Positive("runoff_coefficient"), area = args.Positive("area_ha") / 100;
        var o = new JsonObject { ["formula"] = "Q = 0.278 C I A" };
        double intensity;
        if (args.Has("intensity_mm_h"))
        {
            if (args.Has("r24_mm")) throw new ToolInputException("Give either 'intensity_mm_h' or 'r24_mm' (not both).");
            intensity = args.Positive("intensity_mm_h");
        }
        else
        {
            if (!args.Has("r24_mm")) throw new ToolInputException("Give 'intensity_mm_h', or 'r24_mm' with 'tc_min' (or with 'channel_length_m' and 'slope').");
            double r24 = args.Positive("r24_mm"), tc;
            if (args.Has("tc_min")) tc = args.Positive("tc_min");
            else if (args.Has("channel_length_m") && args.Has("slope"))
            {
                tc = TimeOfConcentration.Kirpich(args.Positive("channel_length_m"), args.Positive("slope"));
                o["channel_length_m"] = Num(args.GetRequiredDouble("channel_length_m"));
                o["slope"] = Num(args.GetRequiredDouble("slope"));
                o["tc_method"] = "Kirpich";
            }
            else throw new ToolInputException("With 'r24_mm', also give 'tc_min', or 'channel_length_m' and 'slope'.");
            intensity = Idf.Mononobe(r24, tc / 60);
            o["r24_mm"] = Num(r24);
            o["tc_min"] = Num(tc, 4);
            o["intensity_method"] = "Mononobe";
        }
        o["runoff_coefficient"] = Num(c);
        o["intensity_mm_h"] = Num(intensity);
        o["area_km2"] = Num(area);
        o["peak_discharge_m3_s"] = Num(RationalMethod.PeakDischarge(c, intensity, area));
        if (area > 3) o["warning"] = "The rational method is meant for small catchments (about 300 ha or less). Use a unit hydrograph (Nakayasu, SCS) for this area.";
        return Write(o);
    }

    private static string Sizing(JsonElement args)
    {
        double q = args.Positive("discharge_m3_s"), s = args.Positive("slope"), n = args.GetDouble("manning_n", 0.015), z = args.GetDouble("side_slope", 1);
        string shape = args.GetString("shape", "rectangular")!;
        var r = shape switch
        {
            "circular" => ChannelDesign.SizeCircularPipe(q, s, n, args.GetDouble("max_depth_ratio", 0.8)),
            "trapezoidal" => ChannelDesign.SizeTrapezoidalChannel(q, s, n, z),
            _ => ChannelDesign.SizeRectangularChannel(q, s, n, args.GetDouble("width_to_depth", 2)),
        };
        var o = new JsonObject { ["shape"] = shape, ["discharge_m3_s"] = Num(q), ["slope"] = Num(s), ["manning_n"] = Num(n) };
        switch (r.Section)
        {
            case CircularSection c: o["diameter_m"] = Num(c.Diameter); o["depth_ratio"] = Num(r.DepthRatio, 3); break;
            case TrapezoidalSection t: o["bottom_width_m"] = Num(t.BottomWidth, 4); o["side_slope"] = Num(z); break;
            case RectangularSection w: o["width_m"] = Num(w.Width, 4); break;
        }
        AddFlow(o, r.Flow);
        if (shape != "circular") o["channel_height_with_freeboard_m"] = Num(r.TotalHeight, 4);
        o["capacity_full_m3_s"] = Num(r.FullCapacity, 4);
        AddVelocityAdvice(o, r.Flow);
        return Write(o);
    }

    private static string Manning(JsonElement args)
    {
        double w = args.Positive("width_m"), s = args.Positive("slope"), n = args.GetDouble("manning_n", 0.015), z = args.GetDouble("side_slope", 1);
        string shape = args.GetString("shape", "rectangular")!;
        ChannelSection section = shape switch { "circular" => new CircularSection(w), "trapezoidal" => new TrapezoidalSection(w, z), _ => new RectangularSection(w) };
        if (args.Has("depth_m") == args.Has("discharge_m3_s")) throw new ToolInputException("Give either 'depth_m' or 'discharge_m3_s' (not both).");
        SectionFlow flow;
        if (args.Has("depth_m"))
        {
            double y = args.Positive("depth_m");
            if (y >= section.MaxDepth) throw new ToolInputException($"'depth_m' must be smaller than the diameter ({ToolJson.Num(w)} m) for free-surface flow.");
            flow = OpenChannel.Analyze(section, OpenChannel.ManningDischarge(section, y, n, s), y);
        }
        else flow = OpenChannel.UniformFlow(section, args.Positive("discharge_m3_s"), n, s);
        var o = new JsonObject { ["shape"] = shape, [shape == "circular" ? "diameter_m" : "width_m"] = Num(w), ["slope"] = Num(s), ["manning_n"] = Num(n), ["discharge_m3_s"] = Num(flow.Discharge) };
        if (shape == "trapezoidal") o["side_slope"] = Num(z);
        AddFlow(o, flow);
        o["critical_depth_m"] = Num(OpenChannel.CriticalDepth(section, flow.Discharge), 4);
        AddVelocityAdvice(o, flow);
        return Write(o);
    }

    private static void AddFlow(JsonObject o, SectionFlow f)
    {
        o["normal_depth_m"] = Num(f.Depth, 4);
        o["velocity_m_s"] = Num(f.Velocity, 4);
        o["flow_area_m2"] = Num(f.Area, 4);
        o["froude"] = Num(f.Froude, 3);
        o["regime"] = f.Regime.ToString();
    }

    private static void AddVelocityAdvice(JsonObject o, SectionFlow f)
    {
        if (f.Velocity < 0.6) o["warning"] = "Velocity below about 0.6 m/s: sediment may settle.";
        else if (f.Velocity > 3) o["warning"] = "Velocity above about 3 m/s: check the lining for erosion.";
    }
}
