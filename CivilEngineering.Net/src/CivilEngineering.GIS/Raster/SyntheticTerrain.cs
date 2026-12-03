namespace CivilEngineering.GIS.Raster;

/// <summary>Parameters of <see cref="SyntheticTerrain.Generate(SyntheticTerrainOptions)"/>.</summary>
/// <param name="Columns">Number of columns.</param>
/// <param name="Rows">Number of rows.</param>
/// <param name="CellSize">Cell size in metres.</param>
/// <param name="Seed">Random seed; identical seeds give the same DEM.</param>
/// <param name="BaseElevation">Elevation of the outlet region, metres.</param>
/// <param name="Relief">Amplitude of the fractal hills, metres.</param>
/// <param name="RegionalSlope">Regional tilt rising from south to north (m/m).</param>
/// <param name="ValleyDepth">Depth of the meandering main valley, metres (0 for none).</param>
/// <param name="Octaves">Number of fractal noise octaves.</param>
/// <param name="FeatureSize">Wavelength of the largest noise octave, metres.</param>
/// <param name="OriginX">Lower-left X.</param>
/// <param name="OriginY">Lower-left Y.</param>
/// <param name="Epsg">Optional EPSG code to tag the grid with.</param>
public sealed record SyntheticTerrainOptions(
    int Columns = 200, int Rows = 200, double CellSize = 10, int Seed = 42,
    double BaseElevation = 100, double Relief = 60, double RegionalSlope = 0.02, double ValleyDepth = 25,
    int Octaves = 5, double FeatureSize = 800, double OriginX = 0, double OriginY = 0, int? Epsg = null);

/// <summary>
/// Deterministic synthetic DEM generator for demos and tests: fractal (fBm) value noise on a regional slope,
/// carved by a meandering north–south valley so that flow routing produces a realistic drainage network.
/// Uses an integer hash (not <see cref="Random"/>), so output does not depend on the runtime random number generator.
/// </summary>
public static class SyntheticTerrain
{
    /// <summary>Generates a DEM (metres) with default options.</summary>
    public static RasterGrid Generate(int columns = 200, int rows = 200, double cellSize = 10, int seed = 42) =>
        Generate(new SyntheticTerrainOptions(columns, rows, cellSize, seed));

    /// <summary>Generates a DEM (metres).</summary>
    public static RasterGrid Generate(SyntheticTerrainOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        if (o.Octaves < 1) throw new ArgumentException("Octaves must be at least 1.", nameof(o));
        if (!(o.FeatureSize > 0)) throw new ArgumentException("FeatureSize must be positive.", nameof(o));
        double width = o.Columns * o.CellSize, height = o.Rows * o.CellSize;
        uint seed = unchecked((uint)o.Seed * 2654435761u + 0x9E3779B9u);
        double phase = Hash01(seed, 7, 13) * 2 * Math.PI;
        var g = RasterGrid.FromFunction(o.Columns, o.Rows, o.OriginX, o.OriginY, o.CellSize, (x, y) =>
        {
            double lx = x - o.OriginX, ly = y - o.OriginY;
            double noise = 0, amp = 1, freq = 1 / o.FeatureSize, norm = 0;
            for (int k = 0; k < o.Octaves; k++)
            {
                noise += amp * ValueNoise(lx * freq, ly * freq, seed + (uint)k * 1013u);
                norm += amp;
                amp *= 0.5;
                freq *= 2;
            }
            noise /= norm; // in [0, 1]
            double z = o.BaseElevation + o.RegionalSlope * ly + o.Relief * noise;
            if (o.ValleyDepth > 0)
            {
                double cx = width * (0.5 + 0.18 * Math.Sin(2 * Math.PI * ly / Math.Max(height, 1) * 1.3 + phase));
                double halfWidth = Math.Max(width * 0.12, 3 * o.CellSize);
                double t = (lx - cx) / halfWidth;
                z -= o.ValleyDepth * Math.Exp(-t * t);
            }
            return z;
        }, o.Epsg);
        return g;
    }

    private static double ValueNoise(double x, double y, uint seed)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        double tx = x - x0, ty = y - y0;
        double sx = tx * tx * (3 - 2 * tx), sy = ty * ty * (3 - 2 * ty);
        double v00 = Hash01(seed, x0, y0), v10 = Hash01(seed, x0 + 1, y0);
        double v01 = Hash01(seed, x0, y0 + 1), v11 = Hash01(seed, x0 + 1, y0 + 1);
        double a = v00 + (v10 - v00) * sx;
        double b = v01 + (v11 - v01) * sx;
        return a + (b - a) * sy;
    }

    private static double Hash01(uint seed, int x, int y)
    {
        unchecked
        {
            uint h = seed ^ ((uint)x * 0x27d4eb2du) ^ ((uint)y * 0x165667b1u);
            h ^= h >> 15; h *= 0x85ebca6bu;
            h ^= h >> 13; h *= 0xc2b2ae35u;
            h ^= h >> 16;
            return h / (double)uint.MaxValue;
        }
    }
}
