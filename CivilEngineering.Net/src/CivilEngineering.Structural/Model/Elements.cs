using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Structural.Model;

/// <summary>A structural node (joint). Coordinates in metres, global Z up.</summary>
/// <param name="Name">Unique name.</param>
/// <param name="Position">Global coordinates (m).</param>
/// <param name="Restraint">Fixed DOFs.</param>
/// <param name="Springs">Elastic support springs (N/m, N·m/rad); ignored on restrained DOFs.</param>
public sealed record Node(string Name, Vec3 Position, Restraint Restraint = default, NodeSprings Springs = default);

/// <summary>Member formulation.</summary>
public enum MemberType
{
    /// <summary>3D Euler–Bernoulli beam-column (12 DOF: axial, torsion, biaxial bending).</summary>
    Frame,
    /// <summary>Axial-only bar (pin-jointed truss / cable in tension and compression).</summary>
    Truss,
}

/// <summary>
/// A frame or truss member between two nodes.
/// <para>
/// Local axes: x runs from <see cref="NodeI"/> to <see cref="NodeJ"/>. Local y is the component of the
/// reference vector perpendicular to x (default: global Z, or global X for vertical members), and
/// z = x × y. <see cref="RollDegrees"/> then rotates y and z about x. So a horizontal beam has local y up
/// (gravity bends it about local z, the strong axis Iz), and a vertical column has local y along global X.
/// </para>
/// </summary>
/// <param name="Name">Unique name.</param>
/// <param name="NodeI">Start node name.</param>
/// <param name="NodeJ">End node name.</param>
/// <param name="Material">Material name.</param>
/// <param name="Section">Section name.</param>
/// <param name="Type">Frame or truss.</param>
/// <param name="Releases">End releases (frame members only).</param>
/// <param name="RollDegrees">Rotation of the local y/z axes about local x (degrees).</param>
/// <param name="ReferenceVector">Optional global direction that local y should point towards.</param>
public sealed record Member(string Name, string NodeI, string NodeJ, string Material, string Section,
    MemberType Type = MemberType.Frame, MemberReleases Releases = default, double RollDegrees = 0, Vec3? ReferenceVector = null);

/// <summary>Additional lumped mass at a node (kg), e.g. equipment or a slab tributary mass.</summary>
/// <param name="Node">Node name.</param>
/// <param name="Mass">Translational mass (kg), applied to Ux, Uy and Uz.</param>
/// <param name="RotationalInertia">Mass moment of inertia about the vertical axis (kg·m²), applied to Rz.</param>
public sealed record NodalMass(string Node, double Mass, double RotationalInertia = 0);

/// <summary>Orthonormal local frame of a member.</summary>
/// <param name="X">Local x (along the member).</param>
/// <param name="Y">Local y.</param>
/// <param name="Z">Local z.</param>
public readonly record struct LocalAxes(Vec3 X, Vec3 Y, Vec3 Z)
{
    /// <summary>Global vector → local components.</summary>
    public Vec3 ToLocal(Vec3 g) => new(Vec3.Dot(g, X), Vec3.Dot(g, Y), Vec3.Dot(g, Z));

    /// <summary>Local components → global vector.</summary>
    public Vec3 ToGlobal(Vec3 l) => X * l.X + Y * l.Y + Z * l.Z;

    /// <summary>
    /// Computes the member axes from the end coordinates, an optional reference vector and a roll angle,
    /// following the convention documented on <see cref="Member"/>.
    /// </summary>
    public static LocalAxes Compute(Vec3 start, Vec3 end, Vec3? reference = null, double rollDegrees = 0)
    {
        Vec3 d = end - start;
        double len = d.Length;
        if (len < Core.Tolerance.Distance) throw new ArgumentException("Member has zero length.");
        Vec3 x = d / len;
        Vec3 v;
        if (reference is { } r && r.Length > 0)
        {
            v = r.Normalized();
            if (Vec3.Cross(x, v).Length < 1e-6)
                throw new ArgumentException("The reference vector is parallel to the member axis.");
        }
        else
        {
            bool vertical = Math.Sqrt(x.X * x.X + x.Y * x.Y) < 1e-3;
            v = vertical ? Vec3.UnitX : Vec3.UnitZ;
        }
        Vec3 y = (v - x * Vec3.Dot(v, x)).Normalized();
        Vec3 z = Vec3.Cross(x, y);
        if (rollDegrees != 0)
        {
            double a = rollDegrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            (y, z) = (y * c + z * s, z * c - y * s);
        }
        return new LocalAxes(x, y, z);
    }
}
