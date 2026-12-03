using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.GIS.Raster;
using CivilEngineering.Hydrology.Flood;

namespace CivilEngineering.Cluster.JobTypes;

/// <summary>
/// Monte Carlo ensemble of two-dimensional rain-on-grid flood runs
/// (<see cref="FloodModels.LocalInertial(RasterGrid, FloodModelOptions)"/>, Bates et al. 2010). Each task is one
/// realisation whose triangular storm hyetograph has a log-normal peak intensity and a uniform time to peak,
/// both drawn from <see cref="DeterministicRandom"/> seeded by (seed, realisation), so serial and distributed runs
/// give the same numbers. The aggregate is the exceedance probability map P(h_max &gt; threshold) per cell for each
/// threshold, plus the mean and the maximum of the maximum-depth maps (m).
/// </summary>
/// <remarks>
/// <para>Payload (all optional; defaults keep a run small):</para>
/// <code>
/// {
///   "realisations": 8, "seed": 1,
///   "grid": { "columns": 16, "rows": 16, "cellSize": 10, "slope": 0.005, "sideSlope": 0.02 }, // synthetic valley DEM, m
///   "dem": { "columns": 3, "rows": 2, "cellSize": 5, "originX": 0, "originY": 0, "noData": -9999, "values": [ ... ] }, // or a DEM, m, row 0 = north
///   "durationSeconds": 1800, "manningN": 0.05, "infiltrationMmPerHour": 0, "boundary": "free",
///   "rainfall": { "meanPeakMmPerHour": 60, "coefficientOfVariation": 0.3, "stormDurationSeconds": 1200,
///                 "peakFractionMin": 0.3, "peakFractionMax": 0.5 },
///   "thresholds": [0.05, 0.1]
/// }
/// </code>
/// </remarks>
public sealed class FloodMonteCarloJobType : IJobType
{
    /// <summary>Registered name.</summary>
    public const string TypeName = "flood-monte-carlo";

    /// <inheritdoc />
    public string Name => TypeName;

    /// <inheritdoc />
    public string Description => "Monte Carlo ensemble of 2D local-inertial rain-on-grid flood runs with sampled storms; exceedance probability, mean and max depth maps.";

    /// <inheritdoc />
    public IReadOnlyList<JsonNode> Partition(JsonNode payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        int n = JsonPaths.Integer(payload, "realisations", 8);
        if (n < 1 || n > 100_000) throw new ArgumentException("'realisations' must be between 1 and 100000.");
        _ = BuildDem(payload); // validates the grid
        _ = Thresholds(payload);
        var tasks = new List<JsonNode>(n);
        for (int i = 0; i < n; i++)
        {
            var input = payload.DeepClone();
            if (input is not JsonObject o) throw new ArgumentException("The payload must be a JSON object.");
            o["realisation"] = i;
            tasks.Add(o);
        }
        return tasks;
    }

    /// <inheritdoc />
    public JsonNode Execute(JsonNode taskInput, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taskInput);
        int index = JsonPaths.Integer(taskInput, "realisation", 0);
        var dem = BuildDem(taskInput);
        var storm = SampleStorm(taskInput, index);
        double duration = JsonPaths.Number(taskInput, "durationSeconds", 1800);
        double stormDuration = JsonPaths.Number(taskInput, "rainfall.stormDurationSeconds", 1200);
        if (!(stormDuration > 0)) throw new ArgumentException("'rainfall.stormDurationSeconds' must be positive.");
        double tp = storm.PeakFraction * stormDuration;
        var rain = new TimeSeries([0, tp, stormDuration], [0, storm.PeakMmPerHour, 0]);
        var boundary = (JsonPaths.String(taskInput, "boundary") ?? "free").Equals("closed", StringComparison.OrdinalIgnoreCase)
            ? FloodBoundary.Closed : FloodBoundary.FreeOutflow;
        var options = new FloodModelOptions(duration,
            ManningN: JsonPaths.Number(taskInput, "manningN", 0.05),
            Rainfall: rain,
            Boundary: boundary,
            InfiltrationMmPerHour: JsonPaths.Number(taskInput, "infiltrationMmPerHour", 0));
        cancellationToken.ThrowIfCancellationRequested();
        var result = FloodModels.LocalInertial(dem, options);
        cancellationToken.ThrowIfCancellationRequested();
        var depth = new JsonArray();
        foreach (float v in result.MaxDepth.Data) depth.Add((JsonNode)JsonValue.Create(result.MaxDepth.IsNoData(v) ? -9999.0 : v));
        double maxDepth = 0;
        foreach (float v in result.MaxDepth.Data) if (!result.MaxDepth.IsNoData(v) && v > maxDepth) maxDepth = v;
        return new JsonObject
        {
            ["realisation"] = index,
            ["peakIntensityMmPerHour"] = storm.PeakMmPerHour,
            ["timeToPeakSeconds"] = tp,
            ["rainfallVolume"] = result.RainfallVolume,
            ["outflowVolume"] = result.OutflowVolume,
            ["maxDepth"] = maxDepth,
            ["floodedArea"] = result.FloodedArea(Thresholds(taskInput)[0]),
            ["steps"] = result.Steps,
            ["maxDepthMap"] = depth,
        };
    }

    /// <inheritdoc />
    public JsonNode Aggregate(JsonNode payload, IReadOnlyList<JsonNode> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var dem = BuildDem(payload);
        var thresholds = Thresholds(payload);
        int cells = dem.Length, n = results.Count;
        var exceed = new int[thresholds.Length, cells];
        var sum = new double[cells];
        var max = new double[cells];
        var valid = new bool[cells];
        for (int c = 0; c < cells; c++) valid[c] = !dem.IsNoData(dem.Data[c]);
        double sumArea = 0, sumPeak = 0, worstDepth = 0, maxPeak = 0;
        int worstRealisation = -1;
        foreach (var r in results)
        {
            var map = JsonPaths.ReadNumbers(r["maxDepthMap"], "maxDepthMap");
            if (map.Length != cells) throw new InvalidOperationException("A realisation returned a depth map of the wrong size.");
            for (int c = 0; c < cells; c++)
            {
                if (!valid[c]) continue;
                double h = map[c];
                sum[c] += h;
                if (h > max[c]) max[c] = h;
                for (int k = 0; k < thresholds.Length; k++) if (h > thresholds[k]) exceed[k, c]++;
            }
            sumArea += JsonPaths.Number(r, "floodedArea", 0);
            double peak = JsonPaths.Number(r, "peakIntensityMmPerHour", 0);
            sumPeak += peak;
            maxPeak = Math.Max(maxPeak, peak);
            double md = JsonPaths.Number(r, "maxDepth", 0);
            if (md > worstDepth || worstRealisation < 0) { worstDepth = md; worstRealisation = JsonPaths.Integer(r, "realisation", -1); }
        }
        const double noData = -9999;
        var exceedance = new JsonArray();
        for (int k = 0; k < thresholds.Length; k++)
        {
            var p = new double[cells];
            for (int c = 0; c < cells; c++) p[c] = valid[c] ? (double)exceed[k, c] / n : noData;
            exceedance.Add((JsonNode)new JsonObject { ["threshold"] = thresholds[k], ["probability"] = JsonPaths.NumberArray(p) });
        }
        var mean = new double[cells];
        for (int c = 0; c < cells; c++) { mean[c] = valid[c] ? sum[c] / n : noData; if (!valid[c]) max[c] = noData; }
        double maxProbability = 0;
        for (int c = 0; c < cells; c++) if (valid[c]) maxProbability = Math.Max(maxProbability, (double)exceed[0, c] / n);
        return new JsonObject
        {
            ["columns"] = dem.Columns,
            ["rows"] = dem.Rows,
            ["cellSize"] = dem.CellSize,
            ["originX"] = dem.OriginX,
            ["originY"] = dem.OriginY,
            ["noData"] = noData,
            ["realisations"] = n,
            ["summary"] = new JsonObject
            {
                ["meanFloodedArea"] = n > 0 ? sumArea / n : 0,
                ["meanPeakIntensityMmPerHour"] = n > 0 ? sumPeak / n : 0,
                ["maxPeakIntensityMmPerHour"] = maxPeak,
                ["maxDepth"] = worstDepth,
                ["worstRealisation"] = worstRealisation,
                ["maxExceedanceProbability"] = maxProbability,
            },
            ["exceedance"] = exceedance,
            ["meanMaxDepth"] = JsonPaths.NumberArray(mean),
            ["maxMaxDepth"] = JsonPaths.NumberArray(max),
        };
    }

    /// <summary>Storm parameters of one realisation.</summary>
    /// <param name="PeakMmPerHour">Peak rainfall intensity, mm/h.</param>
    /// <param name="PeakFraction">Time to peak as a fraction of the storm duration.</param>
    public readonly record struct Storm(double PeakMmPerHour, double PeakFraction);

    /// <summary>Samples the storm of realisation <paramref name="index"/> of a payload (deterministic).</summary>
    public static Storm SampleStorm(JsonNode payload, int index)
    {
        ulong seed = unchecked((ulong)(long)JsonPaths.Number(payload, "seed", 1));
        var rng = new DeterministicRandom(DeterministicRandom.StreamSeed(seed, index));
        double mean = JsonPaths.Number(payload, "rainfall.meanPeakMmPerHour", 60);
        double cov = JsonPaths.Number(payload, "rainfall.coefficientOfVariation", 0.3);
        double fMin = JsonPaths.Number(payload, "rainfall.peakFractionMin", 0.3);
        double fMax = JsonPaths.Number(payload, "rainfall.peakFractionMax", 0.5);
        if (!(fMin > 0 && fMax < 1 && fMin <= fMax)) throw new ArgumentException("Peak fractions must satisfy 0 < min <= max < 1.");
        double peak = rng.NextLogNormal(mean, cov);
        double frac = rng.NextDouble(fMin, fMax);
        return new Storm(peak, frac);
    }

    private static double[] Thresholds(JsonNode payload)
    {
        var node = JsonPaths.Get(payload, "thresholds");
        var t = node is null ? [0.05, 0.1] : JsonPaths.ReadNumbers(node, "thresholds");
        if (t.Length == 0 || t.Any(x => !(x >= 0))) throw new ArgumentException("'thresholds' needs at least one non-negative depth (m).");
        return t;
    }

    /// <summary>Builds the DEM of a payload: the inline <c>dem</c>, or the synthetic valley described by <c>grid</c>.</summary>
    public static RasterGrid BuildDem(JsonNode payload)
    {
        if (JsonPaths.Get(payload, "dem") is JsonObject d)
        {
            int cols = JsonPaths.Integer(d, "columns", 0), rows = JsonPaths.Integer(d, "rows", 0);
            var values = JsonPaths.ReadNumbers(d["values"], "dem.values");
            if (cols < 2 || rows < 2 || values.Length != cols * rows)
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"'dem' needs columns, rows >= 2 and columns × rows = {cols * rows} values (got {values.Length})."));
            float nd = (float)JsonPaths.Number(d, "noData", -9999);
            return new RasterGrid(cols, rows, JsonPaths.Number(d, "originX", 0), JsonPaths.Number(d, "originY", 0),
                JsonPaths.Number(d, "cellSize", 1), nd, [.. values.Select(v => (float)v)]);
        }
        int c = JsonPaths.Integer(payload, "grid.columns", 16), r = JsonPaths.Integer(payload, "grid.rows", 16);
        double cell = JsonPaths.Number(payload, "grid.cellSize", 10);
        double slope = JsonPaths.Number(payload, "grid.slope", 0.005);
        double side = JsonPaths.Number(payload, "grid.sideSlope", 0.02);
        if (c < 2 || r < 2 || c * (long)r > 4_000_000 || !(cell > 0)) throw new ArgumentException("'grid' needs columns, rows >= 2 (at most 4 million cells) and a positive cellSize (m).");
        var data = new float[c * r];
        double centre = (c - 1) / 2.0;
        for (int row = 0; row < r; row++)
            for (int col = 0; col < c; col++)
                data[row * c + col] = (float)(10 + slope * cell * (r - 1 - row) + side * cell * Math.Abs(col - centre));
        return new RasterGrid(c, r, 0, 0, cell, -9999f, data);
    }
}
