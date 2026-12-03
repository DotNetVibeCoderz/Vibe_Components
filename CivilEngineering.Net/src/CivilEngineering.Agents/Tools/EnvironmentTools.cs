using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.AI.Tools;
using CivilEngineering.Environment;
using CivilEngineering.Environment.Rating;
using CivilEngineering.Environment.Solar;
using CivilEngineering.Environment.Thermal;
using static CivilEngineering.Agents.Tools.ToolJson;

namespace CivilEngineering.Agents.Tools;

/// <summary>Environment tools: solar position, OTTV (SNI 6389) and GREENSHIP scoring.</summary>
public static class EnvironmentTools
{
    private static readonly string[] Orientations = Enum.GetNames<FacadeOrientation>();

    /// <summary>Creates the tools.</summary>
    public static IReadOnlyList<Tool> Create() =>
    [
        EngineeringTool.Create("environment_solar_position",
            "Solar altitude and azimuth for a place and local time (NOAA algorithm), with sunrise, solar noon and sunset. Azimuth is clockwise from north.",
            JsonSchema.Object()
                .Number("latitude", "Latitude in degrees, south negative", minimum: -90, maximum: 90)
                .Number("longitude", "Longitude in degrees, east positive", minimum: -180, maximum: 180)
                .String("date", "Local date, yyyy-MM-dd")
                .String("time", "Local time, HH:mm (default 12:00)", required: false)
                .Number("utc_offset_hours", "Time zone offset (WIB 7, WITA 8, WIT 9; default 7)", required: false, minimum: -12, maximum: 14),
            Solar),

        EngineeringTool.Create("environment_ottv",
            "Overall thermal transfer value of a building envelope to SNI 6389 (limit 35 W/m2), with the conduction and solar share of each facade.",
            JsonSchema.Object().ArrayOfObjects("facades", JsonSchema.Object()
                .String("orientation", "Facade orientation", enumValues: Orientations)
                .Number("gross_area_m2", "Wall area including glazing, m2", minimum: 0)
                .Number("glazing_area_m2", "Glazing area, m2", minimum: 0)
                .Number("wall_u", "Wall U-value, W/(m2 K) (default 2.43, plastered brick)", required: false, minimum: 0)
                .Number("glazing_u", "Glazing U-value, W/(m2 K) (default 5.8, single glass)", required: false, minimum: 0)
                .Number("absorptance", "Solar absorptance of the wall surface, 0 to 1 (default 0.6)", required: false, minimum: 0, maximum: 1)
                .Number("shading_coefficient", "Shading coefficient of glass and external shading, 0 to 1 (default 0.5)", required: false, minimum: 0, maximum: 1)
                .Number("wall_mass_kg_m2", "Wall mass per area, kg/m2 (default 300)", required: false, minimum: 0),
                "One entry per facade"),
            OttvTool),

        EngineeringTool.Create("environment_greenship",
            "GREENSHIP New Building v1.2 score and rating (Bronze, Silver, Gold, Platinum) from awarded points per credit. Call with list_credits true to see the credit codes.",
            JsonSchema.Object()
                .Object("points", JsonSchema.Object("Points per credit code, e.g. {\"EEC1\": 12, \"WAC1\": 6}").AllowAdditionalProperties(), required: false)
                .Array("prerequisites_met", "string", "Met prerequisites, e.g. [\"ASD P\", \"EEC P1\"]; omit to assume that all are met", required: false)
                .Boolean("list_credits", "Return the credit catalogue instead of a score", required: false),
            Greenship),
    ];

    private static string Solar(JsonElement args)
    {
        if (!DateOnly.TryParseExact(args.GetRequiredString("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new ToolInputException("'date' must be a valid date in the form yyyy-MM-dd.");
        if (!TimeOnly.TryParseExact(args.GetString("time", "12:00"), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            throw new ToolInputException("'time' must be in the form HH:mm.");
        if (date.Year is < 1901 or > 2099) throw new ToolInputException("'date' must lie between 1901 and 2099.");

        var location = new GeoLocation(args.GetRequiredDouble("latitude"), args.GetRequiredDouble("longitude"), args.GetDouble("utc_offset_hours", 7));
        var p = SolarCalculator.Position(location, date.ToDateTime(time));
        var t = SolarCalculator.SunTimes(location, date);
        static JsonNode Clock(TimeSpan? x) => x is { } v ? (DateTime.UnixEpoch + v).ToString("HH:mm", CultureInfo.InvariantCulture) : "none";
        return Write(new JsonObject
        {
            ["latitude"] = Num(location.Latitude, 9), ["longitude"] = Num(location.Longitude, 9), ["utc_offset_hours"] = Num(location.UtcOffsetHours),
            ["local_time"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + time.ToString("HH:mm", CultureInfo.InvariantCulture),
            ["altitude_deg"] = Math.Round(p.Altitude, 2), ["azimuth_deg"] = Math.Round(p.Azimuth, 2),
            ["above_horizon"] = p.IsAboveHorizon, ["declination_deg"] = Math.Round(p.Declination, 2),
            ["sunrise"] = Clock(t.Sunrise), ["solar_noon"] = Clock(t.SolarNoon), ["sunset"] = Clock(t.Sunset), ["day_length_h"] = Num(t.DayLengthHours, 4),
        });
    }

    private static string OttvTool(JsonElement args)
    {
        var facades = new List<OttvFacade>();
        foreach (var f in args.GetProperty("facades").EnumerateArray())
        {
            double gross = f.Positive("gross_area_m2"), glazing = f.GetRequiredDouble("glazing_area_m2");
            if (glazing > gross) throw new ToolInputException("'glazing_area_m2' must not exceed 'gross_area_m2'.");
            facades.Add(new OttvFacade(Enum.Parse<FacadeOrientation>(f.GetRequiredString("orientation")), gross, glazing, f.GetDouble("wall_u", 2.43), f.GetDouble("glazing_u", 5.8),
                f.GetDouble("absorptance", 0.6), f.GetDouble("shading_coefficient", 0.5), f.GetDouble("wall_mass_kg_m2", 300)));
        }
        if (facades.Count == 0) throw new ToolInputException("'facades' needs at least one facade.");
        var r = Ottv.Compute(facades);
        return Write(new JsonObject
        {
            ["code"] = "SNI 6389", ["ottv_W_m2"] = Num(r.Ottv), ["limit_W_m2"] = Num(r.Limit), ["complies"] = r.Complies,
            ["facades"] = Array(r.Facades, x => new JsonObject
            {
                ["orientation"] = x.Facade.Orientation.ToString(), ["wwr"] = Num(x.WindowToWallRatio, 3), ["ottv_W_m2"] = Num(x.Ottv),
                ["wall_conduction"] = Num(x.WallConduction, 4), ["glazing_conduction"] = Num(x.GlazingConduction, 4), ["glazing_solar"] = Num(x.GlazingSolar, 4),
                ["wall_u"] = Num(x.Facade.WallU), ["glazing_u"] = Num(x.Facade.GlazingU), ["absorptance"] = Num(x.Facade.WallAbsorptance), ["shading_coefficient"] = Num(x.Facade.ShadingCoefficient),
            }),
        });
    }

    private static string Greenship(JsonElement args)
    {
        if (args.GetBoolean("list_credits", false))
            return Write(new JsonObject
            {
                ["scheme"] = GreenshipNb.SchemeName,
                ["credits"] = Array(GreenshipNb.Credits, c => new JsonObject { ["code"] = c.Code, ["name"] = c.Name, ["max_points"] = Num(c.MaxPoints), ["prerequisite"] = c.IsPrerequisite }),
            });
        if (!args.Has("points")) throw new ToolInputException("Give 'points' per credit code, or set 'list_credits' to true to see the codes.");
        var points = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in args.GetProperty("points").EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Number) throw new ToolInputException($"Points for '{p.Name}' must be a number.");
            points[p.Name] = p.Value.GetDouble();
        }
        bool assumed = !args.Has("prerequisites_met");
        var met = assumed ? GreenshipNb.PrerequisiteCodes : [.. args.GetProperty("prerequisites_met").EnumerateArray().Select(x => x.GetString()!)];
        var r = GreenshipNb.Evaluate(points, met);
        var o = new JsonObject
        {
            ["scheme"] = r.Scheme, ["points"] = Num(r.Points), ["max_points"] = Num(r.MaxPoints), ["score_percent"] = Num(r.Score, 4), ["rating"] = r.Rating,
            ["percent_to_next_level"] = Num(r.PointsToNextLevel, 4),
            ["categories"] = Array(r.Categories, c => new JsonObject { ["code"] = c.Code, ["name"] = c.Name, ["points"] = Num(c.Points), ["max"] = Num(c.MaxPoints) }),
        };
        if (r.MissingPrerequisites.Count > 0) o["missing_prerequisites"] = string.Join(", ", r.MissingPrerequisites);
        if (assumed) o["note"] = "Assumes that all eight prerequisites are met.";
        return Write(o);
    }
}
