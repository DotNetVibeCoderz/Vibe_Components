using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Visualization;

/// <summary>Geometry helpers for viewers (Three.js / ThreeNet galleries): solid members, deformed shapes, diagrams.</summary>
public static class StructuralMeshes
{
    /// <summary>
    /// Extrudes every member's section outline along its axis (oriented by the local axes). Members whose
    /// section has no outline are drawn as cylinders of equivalent area. One mesh per member, model order.
    /// </summary>
    public static IReadOnlyList<Mesh> Members(StructuralModel model)
    {
        var list = new List<Mesh>(model.Members.Count);
        foreach (var m in model.Members)
        {
            var a = model.GetNode(m.NodeI).Position;
            var b = model.GetNode(m.NodeJ).Position;
            var sec = model.Sections[m.Section];
            if (sec.Outline is null)
            {
                list.Add(MeshBuilder.CylinderBetween(a, b, Math.Sqrt(sec.A / Math.PI)));
                continue;
            }
            var ax = model.MemberAxes(m);
            // Profile X → local z, profile Y → local y. The frame (z, −y, x) is right-handed, so mirror Y first.
            var profile = sec.Outline.Transform(p => new Vec2(p.X, -p.Y));
            var mesh = MeshBuilder.Extrude(profile, Vec3.Distance(a, b));
            list.Add(mesh.Transform(Mat4.FromFrame(a, ax.Z, -ax.Y, ax.X)));
        }
        return list;
    }

    /// <summary>All members merged into one mesh.</summary>
    public static Mesh MergedMembers(StructuralModel model)
    {
        var all = new Mesh();
        foreach (var m in Members(model)) all.Append(m);
        return all;
    }

    /// <summary>Deformed centre-lines (one polyline per member) with displacements amplified by <paramref name="scale"/>.</summary>
    public static IReadOnlyList<Vec3[]> DeformedShape(StaticResult result, double scale, int stations = 11)
    {
        var list = new List<Vec3[]>(result.Model.Members.Count);
        for (int i = 0; i < result.Model.Members.Count; i++) list.Add(result.Diagram(i, stations, includeLoadPoints: false).DeflectedShape(scale));
        return list;
    }

    /// <summary>
    /// Force diagram as a closed outline drawn on the member: each station offset along local y (for Mz, Vy, N, T)
    /// or local z (for My, Vz) by value × <paramref name="scale"/> (m per N or N·m). Moments are drawn on the tension side.
    /// </summary>
    public static Vec3[] DiagramOutline(MemberDiagram diagram, ForceComponent component, double scale)
    {
        var v = diagram.Values(component);
        var axis = component is ForceComponent.My or ForceComponent.Vz ? diagram.Axes.Z : diagram.Axes.Y;
        double sign = component == ForceComponent.Mz ? -1 : 1; // positive Mz → tension at −y
        var pts = new List<Vec3>(v.Length + 2);
        var basePts = diagram.StationPoints();
        pts.Add(basePts[0]);
        for (int i = 0; i < v.Length; i++) pts.Add(basePts[i] + axis * (sign * v[i] * scale));
        pts.Add(basePts[^1]);
        return [.. pts];
    }

    /// <summary>Mode shape as deformed node positions (normalised so the largest translation equals <paramref name="amplitude"/> m).</summary>
    public static Vec3[] ModeShape(Dynamics.ModalResult modal, int modeIndex, double amplitude)
    {
        var mode = modal.Modes[modeIndex];
        var nodes = modal.Model.Nodes;
        var p = new Vec3[nodes.Count];
        for (int i = 0; i < p.Length; i++) p[i] = nodes[i].Position + mode.NodeTranslation(i, normalise: true) * amplitude;
        return p;
    }

    /// <summary>Section outline as a polygon for 2D drawing (local z right, local y up), or null.</summary>
    public static Polygon2? SectionOutline(SectionProperties section) => section.Outline;
}
