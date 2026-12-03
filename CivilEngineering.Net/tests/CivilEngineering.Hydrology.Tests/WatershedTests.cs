using CivilEngineering.GIS.Raster;
using CivilEngineering.Hydrology.Watershed;

namespace CivilEngineering.Hydrology.Tests;

public class WatershedTests
{
    /// <summary>V-shaped valley draining south: z = 0.05·|x − 50.5| + 0.01·y on a 101 × 100 grid of 1 m cells.</summary>
    private static RasterGrid Valley() =>
        RasterGrid.FromFunction(101, 100, 0, 0, 1, (x, y) => 0.05 * Math.Abs(x - 50.5) + 0.01 * y);

    [Fact]
    public void FillDepressions_RemovesPitsAndKeepsDrainage()
    {
        var dem = Valley();
        dem[30, 40] -= 5; // a 5 m pit
        dem[31, 40] -= 3;
        var filled = FlowRouting.FillDepressions(dem);
        Assert.True(filled[30, 40] >= dem[30, 40] + 4.8f); // fills to the spill level of the two-cell depression
        var depth = FlowRouting.DepressionDepth(dem, filled);
        Assert.True(depth[30, 40] > 4.8f);
        Assert.Equal(0f, depth[80, 80], 1e-6f);
        // Every interior cell must now have a downstream neighbour.
        var dirs = FlowRouting.D8(filled);
        for (int r = 1; r < dem.Rows - 1; r++)
            for (int c = 1; c < dem.Columns - 1; c++)
                Assert.NotEqual((byte)0, dirs.Directions[r * dem.Columns + c]);
    }

    [Fact]
    public void D8_DirectionsOnValley()
    {
        var dirs = FlowRouting.D8(FlowRouting.FillDepressions(Valley()));
        Assert.Equal((byte)4, dirs.Directions[10 * 101 + 50]);   // valley floor flows south
        // West slope: steepest descent toward the valley axis and down-valley -> E or SE.
        byte w = dirs.Directions[10 * 101 + 20];
        Assert.True(w is 1 or 2);
        Assert.Equal((byte)0, dirs.Directions[99 * 101 + 50]);   // outlet on the south edge
        Assert.Equal(w == 2 ? Math.Sqrt(2) : 1.0, dirs.StepLength(10 * 101 + 20), 1e-12);
    }

    [Fact]
    public void Accumulation_WholeValleyDrainsToOutlet()
    {
        var dirs = FlowRouting.D8(FlowRouting.FillDepressions(Valley()));
        var acc = FlowRouting.Accumulation(dirs);
        Assert.Equal(101 * 100, acc[50, 99]);
        Assert.Equal(1f, acc[0, 0]);
        var weights = Valley().Map(_ => 2f);
        Assert.Equal(2 * 101 * 100, FlowRouting.Accumulation(dirs, weights)[50, 99]);
    }

    [Fact]
    public void Delineate_SnapsToStreamAndMeasuresCatchment()
    {
        var dirs = FlowRouting.D8(FlowRouting.FillDepressions(Valley()));
        var acc = FlowRouting.Accumulation(dirs);
        // Pour point 2 m off the channel; snapping finds the valley floor.
        var ws = Watersheds.Delineate(dirs, 52.5, 0.5, acc, snapRadius: 3);
        Assert.Equal(50, ws.OutletColumn);
        Assert.Equal(101 * 100, ws.CellCount);
        Assert.Equal(0.0101, ws.AreaKm2, 1e-12);
        Assert.NotNull(ws.Boundary);
        Assert.Equal(101 * 100, ws.Boundary!.Area, 101 * 100 * 0.03); // traced along cell edges (corners chamfered)
        Assert.True(ws.LongestFlowPathLength > 99);
        Assert.Equal(ws.Outlet, ws.LongestFlowPath[^1]);
        Assert.True(ws.LongestFlowPathSlope > 0);
        Assert.Equal(ws.MaxElevation, Valley().Statistics().Max, 0.01);

        // A sub-catchment half way up the valley holds the 50 upper rows.
        var sub = Watersheds.Delineate(dirs, 50.5, 50.5);
        Assert.Equal((int)acc[50, 49], sub.CellCount);
        Assert.True(sub.CellCount < ws.CellCount);
    }

    [Fact]
    public void Strahler_YShapedNetwork()
    {
        // Hand-built network on a 5×5 grid (row 0 = top): two sources join at (2,2) and flow south to the outlet (2,4).
        var dem = new RasterGrid(5, 5, 0, 0, 10);
        var dirsArr = new byte[25];
        void Set(int c, int r, byte d, float z) { dem[c, r] = z; dirsArr[r * 5 + c] = d; }
        Set(0, 0, 2, 10); Set(1, 1, 2, 9);   // SE, SE
        Set(4, 0, 8, 10); Set(3, 1, 8, 9);   // SW, SW
        Set(2, 2, 4, 8); Set(2, 3, 4, 7); Set(2, 4, 0, 6);
        var dirs = new FlowDirectionGrid(dem, dirsArr);
        var acc = FlowRouting.Accumulation(dirs);
        Assert.Equal(7f, acc[2, 4]);
        var net = Watersheds.ExtractStreams(dirs, acc, 1);
        Assert.Equal(2, net.MaxOrder);
        Assert.Equal(1f, net.OrderGrid[1, 1]);
        Assert.Equal(2f, net.OrderGrid[2, 2]);
        Assert.Equal(2f, net.OrderGrid[2, 4]);
        Assert.Equal(3, net.Links.Count);
        Assert.Equal(new[] { 0, 2, 1 }, net.LinkCountByOrder());
        var main = net.Links.Single(l => l.Order == 2);
        Assert.Equal(20, main.Length, 1e-9);
        Assert.Equal(7, main.UpstreamCells);
        Assert.Equal(2 * 10 * Math.Sqrt(2), net.Links.First(l => l.Order == 1).Length, 1e-9);
        Assert.Equal(3, net.ToFeatures().Count);
    }

    [Fact]
    public void SyntheticTerrain_EndToEnd()
    {
        var dem = SyntheticTerrain.Generate(120, 120, 10, seed: 3);
        var dirs = FlowRouting.D8(FlowRouting.FillDepressions(dem));
        var acc = FlowRouting.Accumulation(dirs);
        var stats = acc.Statistics();
        int maxIdx = Array.IndexOf(acc.Data, (float)stats.Max);
        var p = acc.CellCenter(maxIdx % 120, maxIdx / 120);
        var ws = Watersheds.Delineate(dirs, p.X, p.Y);
        Assert.Equal((int)stats.Max, ws.CellCount);
        var streams = Watersheds.ExtractStreams(dirs, acc, 100);
        Assert.True(streams.MaxOrder >= 2);
        Assert.True(streams.TotalLength > 0);
    }
}
