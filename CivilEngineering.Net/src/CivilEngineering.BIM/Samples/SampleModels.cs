using CivilEngineering.BIM.Ifc;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.BIM.Samples;

/// <summary>Ready-made IFC models for tests, the CLI and the galleries.</summary>
public static class SampleModels
{
    /// <summary>Grid line X coordinates of <see cref="SmallOfficeBuilding"/> (m).</summary>
    public static IReadOnlyList<double> OfficeGridX { get; } = [0, 6, 12, 18];

    /// <summary>Grid line Y coordinates of <see cref="SmallOfficeBuilding"/> (m).</summary>
    public static IReadOnlyList<double> OfficeGridY { get; } = [0, 7, 14];

    /// <summary>Floor-to-floor height of <see cref="SmallOfficeBuilding"/> (m).</summary>
    public const double OfficeStoreyHeight = 3.6;

    /// <summary>
    /// IFC4 text of a 3-storey, grid-framed concrete office (3×2 bays of 6 m × 7 m, millimetre units):
    /// 36 columns 400×400, 51 beams 300×500 framing between column faces, 4 slabs 200 mm (ground,
    /// two floors, roof), 30 perimeter walls 250 mm (Pset_WallCommon.IsExternal = true), one window per
    /// storey in the south façade (opening + filling), 3 main supply ducts, one branch duct on Level 2
    /// deliberately crossing a beam (one hard clash) and one pipe on Level 1 running 30 mm from a column
    /// face (one clearance clash at 50 mm tolerance). Base quantities, property sets, materials and colours
    /// are included. GlobalIds are deterministic.
    /// </summary>
    public static string SmallOfficeBuildingText() => BuildOffice().ToStepText();

    /// <summary>The office model parsed back through <see cref="IfcModel"/>.</summary>
    public static IfcModel SmallOfficeBuilding() => IfcModel.Parse(SmallOfficeBuildingText());

    /// <summary>Writes the office model to an .ifc file.</summary>
    public static void SaveSmallOfficeBuilding(string path) => File.WriteAllText(path, SmallOfficeBuildingText(), System.Text.Encoding.ASCII);

    private static IfcBuilder BuildOffice()
    {
        var b = new IfcBuilder("Small Office", IfcLengthUnit.Millimetre, deterministic: true, siteName: "Gravicode Campus", buildingName: "Office Block A");
        var xs = OfficeGridX;
        var ys = OfficeGridY;
        const double h = OfficeStoreyHeight, slabT = 0.2, col = 0.4, beamW = 0.3, beamD = 0.5, wallT = 0.25;
        var colProfile = new IfcProfile.Rectangle(col, col);
        var beamProfile = new IfcProfile.Rectangle(beamW, beamD);
        double half = col / 2;
        var footprint = Polygon2.Rectangle(xs[^1] - xs[0] + col, ys[^1] - ys[0] + col, new Vec2(xs[0] - half, ys[0] - half));

        var storeys = new List<IfcHandle>();
        for (int s = 0; s < 3; s++) storeys.Add(b.AddStorey($"Level {s + 1}", s * h));

        for (int s = 0; s < 3; s++)
        {
            var st = storeys[s];
            var slab = b.AddSlab(st, footprint, slabT, 0, $"Floor slab L{s + 1}", "Concrete", s == 0 ? "BASESLAB" : "FLOOR");
            b.AddPropertySet(slab, "Pset_SlabCommon", new Dictionary<string, object?> { ["IsExternal"] = s == 0, ["LoadBearing"] = true, ["Reference"] = "SL-200" });
            if (s == 2)
            {
                var roof = b.AddSlab(st, footprint, slabT, h, "Roof slab", "Concrete", "ROOF");
                b.AddPropertySet(roof, "Pset_SlabCommon", new Dictionary<string, object?> { ["IsExternal"] = true, ["LoadBearing"] = true, ["Reference"] = "RF-200" });
            }

            double top = h - slabT; // underside of the slab above
            int c = 0;
            foreach (double y in ys)
                foreach (double x in xs)
                {
                    var column = b.AddColumn(st, new Vec2(x, y), colProfile, top, $"C{++c}-L{s + 1}", "Concrete");
                    b.AddPropertySet(column, "Pset_ColumnCommon", new Dictionary<string, object?> { ["LoadBearing"] = true, ["IsExternal"] = x == xs[0] || x == xs[^1] || y == ys[0] || y == ys[^1], ["Reference"] = "C400x400" });
                }

            double beamZ = top - beamD / 2;
            int bm = 0;
            foreach (double y in ys)
                for (int i = 0; i + 1 < xs.Count; i++)
                    AddBeam(b, st, new Vec3(xs[i] + half, y, beamZ), new Vec3(xs[i + 1] - half, y, beamZ), beamProfile, $"BX{++bm}-L{s + 1}");
            foreach (double x in xs)
                for (int j = 0; j + 1 < ys.Count; j++)
                    AddBeam(b, st, new Vec3(x, ys[j] + half, beamZ), new Vec3(x, ys[j + 1] - half, beamZ), beamProfile, $"BY{++bm}-L{s + 1}");

            // Perimeter walls between column faces, up to the beam soffit.
            double wallH = top - beamD;
            int w = 0;
            IfcHandle? southFirst = null;
            foreach (double y in new[] { ys[0], ys[^1] })
                for (int i = 0; i + 1 < xs.Count; i++)
                {
                    var wall = Wall(b, st, new Vec2(xs[i] + half, y), new Vec2(xs[i + 1] - half, y), wallT, wallH, $"W{++w}-L{s + 1}");
                    if (y == ys[0] && i == 0) southFirst = wall;
                }
            foreach (double x in new[] { xs[0], xs[^1] })
                for (int j = 0; j + 1 < ys.Count; j++)
                    Wall(b, st, new Vec2(x, ys[j] + half), new Vec2(x, ys[j + 1] - half), wallT, wallH, $"W{++w}-L{s + 1}");

            // One window per storey in the first south wall bay (opening + filling).
            var window = b.AddWindow(southFirst!, 1.8, 0.9, 2.0, 1.4, $"Window S1-L{s + 1}");
            b.AddPropertySet(window, "Pset_WindowCommon", new Dictionary<string, object?> { ["IsExternal"] = true, ["ThermalTransmittance"] = IfcMeasure.ThermalTransmittance(1.4) });

            // Main supply duct along X in the middle of the first bay row, below the beams.
            double ductZ = top - beamD - 0.3; // centre 0.3 m below beam soffit (duct 0.3 high)
            var duct = b.AddDuct(st, new Vec3(1.0, 3.5, ductZ), new Vec3(17.0, 3.5, ductZ), new IfcProfile.HollowRectangle(0.4, 0.3, 0.002), $"Supply duct L{s + 1}");
            b.AddPropertySet(duct, "Pset_DuctSegmentTypeCommon", new Dictionary<string, object?> { ["Shape"] = "RECTANGULAR", ["Reference"] = "SA-400x300" });

            if (s == 1)
            {
                // Deliberate clash: branch duct along Y at beam level, crossing the X-beam on grid line B (y = 7).
                var branch = b.AddDuct(st, new Vec3(9.0, 1.0, top - 0.4), new Vec3(9.0, 13.0, top - 0.4), new IfcProfile.HollowRectangle(0.3, 0.25, 0.002), "Branch duct L2 (clash)");
                b.AddPropertySet(branch, "Pset_DuctSegmentTypeCommon", new Dictionary<string, object?> { ["Shape"] = "RECTANGULAR", ["Reference"] = "SA-300x250" });
            }
            if (s == 0)
            {
                // Pipe running 30 mm from the face of the column at grid 2/B (x = 6 m): a clearance clash at 50 mm.
                double r = 0.05;
                var pipe = b.AddPipe(st, new Vec3(xs[1] + half + 0.03 + r, 1.0, 1.5), new Vec3(xs[1] + half + 0.03 + r, 13.0, 1.5), 2 * r, "Chilled water pipe L1");
                b.AddPropertySet(pipe, "Pset_PipeSegmentTypeCommon", new Dictionary<string, object?> { ["NominalDiameter"] = IfcMeasure.Length(0.1), ["Reference"] = "CHW-DN100" });
            }
        }
        return b;
    }

    private static void AddBeam(IfcBuilder b, IfcHandle storey, Vec3 start, Vec3 end, IfcProfile profile, string name)
    {
        var beam = b.AddBeam(storey, start, end, profile, name, "Concrete");
        b.AddPropertySet(beam, "Pset_BeamCommon", new Dictionary<string, object?> { ["LoadBearing"] = true, ["Span"] = IfcMeasure.Length(Vec3.Distance(start, end)), ["Reference"] = "B300x500" });
    }

    private static IfcHandle Wall(IfcBuilder b, IfcHandle storey, Vec2 start, Vec2 end, double t, double height, string name)
    {
        var wall = b.AddWall(storey, start, end, t, height, name, "Brick");
        b.AddPropertySet(wall, "Pset_WallCommon", new Dictionary<string, object?> { ["IsExternal"] = true, ["LoadBearing"] = false, ["Reference"] = "EW-250", ["FireRating"] = "REI60" });
        return wall;
    }
}
