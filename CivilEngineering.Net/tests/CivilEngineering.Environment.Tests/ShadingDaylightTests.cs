using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment.Daylight;
using CivilEngineering.Environment.Shading;
using CivilEngineering.Environment.Solar;
using CivilEngineering.Geometry.Meshes;

namespace CivilEngineering.Environment.Tests;

public class ShadingTests
{
    // 10 × 10 × 20 m tower with its south-west corner at the origin.
    private static ObstructionScene Tower() => new(MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(10, 10, 20)));

    [Fact]
    public void Raycast_hits_the_box_face_at_the_right_distance()
    {
        var scene = Tower();
        Assert.Equal(12, scene.TriangleCount);
        var d = scene.Raycast(new Vec3(5, -15, 5), Vec3.UnitY);
        Assert.NotNull(d);
        Assert.Equal(15, d!.Value, 9);
        Assert.Null(scene.Raycast(new Vec3(5, -15, 25), Vec3.UnitY));
        Assert.False(scene.IsOccluded(new Vec3(5, -15, 5), Vec3.UnitY, maxDistance: 10));
    }

    [Fact]
    public void Shadow_of_tower_with_sun_at_45_degrees_south_extends_20_m_north()
    {
        // Sun due south at 45° altitude: the 20 m tower casts a 20 m shadow northwards (y from 10 to 30).
        var sun = SolarCalculator.DirectionFromAngles(45, 180);
        var grid = new AnalysisGrid(new Vec2(-10, -10), 1, 30, 50);
        var mask = ShadowAnalysis.ShadowMask(Tower(), grid, sun);
        Assert.Equal(1, mask[15, 30]);   // (5.5, 20.5): inside the shadow
        Assert.Equal(1, mask[15, 39]);   // (5.5, 29.5): near the tip
        Assert.Equal(0, mask[15, 41]);   // (5.5, 31.5): beyond the tip
        Assert.Equal(0, mask[15, 5]);    // (5.5, −4.5): south side, sunlit
        Assert.Equal(0, mask[2, 30]);    // (−7.5, 20.5): beside the shadow
        var offset = ShadowAnalysis.ShadowOffset(20, sun);
        Assert.Equal(0, offset.X, 9);
        Assert.Equal(20, offset.Y, 9);
    }

    [Fact]
    public void Sun_hours_without_obstacles_equal_day_length_and_tower_reduces_them()
    {
        var loc = GeoLocation.Jakarta;
        var date = new DateOnly(2024, 6, 21);
        var grid = new AnalysisGrid(new Vec2(-20, -20), 2, 25, 25);
        var open = ShadowAnalysis.SunHours(new ObstructionScene([]), grid, loc, date, stepMinutes: 5);
        double dayLength = SolarCalculator.SunTimes(loc, date).DayLengthHours;
        Assert.Equal(dayLength, open.Max, 0.15);
        Assert.Equal(open.Min, open.Max, 9);

        var withTower = ShadowAnalysis.SunHours(Tower(), grid, loc, date, stepMinutes: 5);
        Assert.True(withTower.Mean < open.Mean);
        // In June at 6°S the sun is in the north; the point just south of the tower loses the most sun.
        Assert.True(withTower[12, 8] < withTower[12, 16]); // (5, −3) vs (5, 13)
        var hourly = ShadowAnalysis.HourlyShadedFraction(Tower(), grid, loc, date);
        Assert.Equal(24, hourly.Length);
        Assert.True(double.IsNaN(hourly[0]));
        Assert.InRange(hourly[12], 0.0, 0.5);
    }
}

public class DaylightTests
{
    [Fact]
    public void Bre_average_daylight_factor_hand_calculation()
    {
        // 5 × 4 × 3 m room: A = 2(20 + 15 + 12) = 94 m²; DF = 0.7·4·80·1/(94·(1 − 0.25)) = 3.1773 %.
        double area = DaylightFactor.RoomSurfaceArea(5, 4, 3);
        Assert.Equal(94, area, 12);
        double df = DaylightFactor.BreAverage(new BreRoomInput(4, 0.7, 80, area, 0.5));
        Assert.Equal(224.0 / 70.5, df, 1e-9);
        Assert.Equal(90 - 25, DaylightFactor.SkyAngleForObstruction(Math.Tan(25 * Math.PI / 180) * 20, 20), 9);
    }

    [Fact]
    public void Unobstructed_sky_components_match_cie_overcast_theory()
    {
        // Horizontal unobstructed = 100 %; vertical unobstructed VSC = 39.6 % (BRE 209, CIE overcast sky).
        Assert.Equal(100, SkyDaylight.SkyComponent(null, Vec3.Zero, Vec3.UnitZ), 1e-9);
        Assert.Equal(39.6, SkyDaylight.VerticalSkyComponent(null, Vec3.Zero, 180), 0.3);
    }

    [Fact]
    public void Vsc_behind_a_25_degree_obstruction_is_about_27_percent()
    {
        // BRE 209 §2.2: a continuous obstruction subtending 25° above the horizontal leaves a VSC of ≈ 27 %.
        double h = Math.Tan(25 * Math.PI / 180) * 20;
        var wall = MeshBuilder.Box(new Vec3(-2000, -21, 0), new Vec3(4000, 1, h)); // 4 km long wall, 20 m south of the window
        var scene = new ObstructionScene(wall);
        double vsc = SkyDaylight.VerticalSkyComponent(scene, new Vec3(0, 0, 0), 180, 60, 180);
        Assert.Equal(27, vsc, 1.0);
    }

    [Fact]
    public void Daylight_grid_drops_near_obstruction()
    {
        var scene = new ObstructionScene(MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(10, 10, 20)));
        var grid = new AnalysisGrid(new Vec2(-10, -10), 2, 15, 15, 0.85);
        var df = SkyDaylight.Grid(scene, grid, transmittance: 0.7);
        Assert.Equal("%", df.Unit);
        Assert.True(df.Max <= 70 + 1e-9);
        Assert.True(df[0, 0] > df[4, 7]); // corner far away vs right next to the west face
    }

    [Fact]
    public void Window_to_wall_ratio()
    {
        Assert.Equal(0.4, WindowToWallRatio.Compute(12, 30), 12);
        Assert.Equal(0.3, WindowToWallRatio.Overall([(12, 30), (6, 30)]), 12);
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowToWallRatio.Compute(31, 30));
    }
}
