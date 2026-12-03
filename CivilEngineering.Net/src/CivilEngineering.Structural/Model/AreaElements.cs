namespace CivilEngineering.Structural.Model;

/// <summary>
/// Four-node flat shell (membrane + Mindlin–Reissner plate, 6 DOF per node) between nodes numbered
/// counter-clockwise when seen from the side the local z axis points to.
/// <para>
/// Local axes: z is the normal (d₁₃ × d₂₄ of the diagonals), x points from node 1 towards node 2 projected onto
/// the mid-plane, y = z × x. Membrane forces, moments and shears are reported in these axes. A warped quadrilateral
/// is analysed on its mid-plane projection.
/// </para>
/// </summary>
/// <param name="Name">Unique name.</param>
/// <param name="Node1">First corner node.</param>
/// <param name="Node2">Second corner node.</param>
/// <param name="Node3">Third corner node.</param>
/// <param name="Node4">Fourth corner node.</param>
/// <param name="Material">Material name (E, ν from E/G, density).</param>
/// <param name="Thickness">Thickness t (m).</param>
public sealed record ShellElement(string Name, string Node1, string Node2, string Node3, string Node4, string Material, double Thickness)
{
    /// <summary>The four corner node names in order.</summary>
    public IReadOnlyList<string> Nodes => [Node1, Node2, Node3, Node4];
}

/// <summary>
/// Rigid floor diaphragm: the listed nodes move together in the horizontal (global XY) plane as a rigid body
/// (Ux, Uy and Rz constrained; Uz, Rx, Ry stay free, so slabs can still bend out of plane).
/// <para>
/// The constraint is applied exactly by elimination: each diaphragm has a master (reference) point with three
/// DOFs (Ux, Uy, Rz) and every node's in-plane DOFs follow u = Uₘ − (y − yₘ)·Rzₘ, v = Vₘ + (x − xₘ)·Rzₘ,
/// rz = Rzₘ (Wilson, "Three-Dimensional Static and Dynamic Analysis of Structures", 3rd ed., §8.2; ETABS/SAP2000
/// diaphragm constraint). The master point is the node centroid for static analysis and the centre of mass for
/// modal and time-history analysis, so the master mass matrix is diagonal (M = Σm, Iz = Σm·r² + ΣIz).
/// </para>
/// </summary>
/// <param name="Name">Unique name (e.g. "Level 2").</param>
/// <param name="Nodes">Constrained nodes (at least two); none may be restrained in Ux, Uy or Rz.</param>
public sealed record RigidDiaphragm(string Name, IReadOnlyList<string> Nodes);

/// <summary>Bending axis of a lumped plastic hinge in member local axes.</summary>
public enum HingeAxis
{
    /// <summary>Moment about local z (Mz, major axis of a beam with local y up): FEMA 356 "M3".</summary>
    Major,
    /// <summary>Moment about local y (My, minor axis): FEMA 356 "M2".</summary>
    Minor,
}

/// <summary>Member end carrying a hinge.</summary>
public enum HingeEnd
{
    /// <summary>At node I.</summary>
    I,
    /// <summary>At node J.</summary>
    J,
    /// <summary>At both ends.</summary>
    Both,
}

/// <summary>Performance state of a hinge on its backbone (FEMA 356 / ASCE 41 generalized curve, Fig. 6-1).</summary>
public enum HingeState
{
    /// <summary>Elastic (A–B).</summary>
    Elastic,
    /// <summary>Yielded, plastic rotation below immediate occupancy (B–IO).</summary>
    Yielded,
    /// <summary>Between immediate occupancy and life safety (IO–LS).</summary>
    ImmediateOccupancy,
    /// <summary>Between life safety and collapse prevention (LS–CP).</summary>
    LifeSafety,
    /// <summary>Between collapse prevention and the ultimate point C (CP–C).</summary>
    CollapsePrevention,
    /// <summary>Beyond point C: strength lost (the analysis stops here unless asked to continue).</summary>
    Failed,
}

/// <summary>
/// Moment–plastic-rotation backbone of a rigid-plastic hinge (FEMA 356 §5.5.2 / ASCE 41-17 Fig. 7-4, "type 1"
/// curve): rigid up to the yield moment My (point B), then linear to Mc at plastic rotation <see cref="A"/>
/// (point C). Acceptance criteria IO, LS and CP are plastic rotations (rad). Symmetric in both directions.
/// </summary>
/// <param name="YieldMoment">My (N·m, &gt; 0), e.g. the plastic moment Zp·fy of a steel section.</param>
/// <param name="CappingMomentRatio">Mc/My at point C (1 = elastic–perfectly plastic).</param>
/// <param name="A">Plastic rotation at C, "a" (rad); infinity for an unbounded plateau.</param>
/// <param name="ImmediateOccupancy">IO plastic rotation (rad).</param>
/// <param name="LifeSafety">LS plastic rotation (rad).</param>
/// <param name="CollapsePrevention">CP plastic rotation (rad).</param>
public sealed record HingeBackbone(double YieldMoment, double CappingMomentRatio = 1, double A = double.PositiveInfinity,
    double ImmediateOccupancy = double.PositiveInfinity, double LifeSafety = double.PositiveInfinity, double CollapsePrevention = double.PositiveInfinity)
{
    /// <summary>Post-yield moment–rotation slope (Mc − My)/a (N·m/rad), 0 for a plateau.</summary>
    public double PlasticSlope => double.IsPositiveInfinity(A) || A <= 0 ? 0 : (CappingMomentRatio - 1) * YieldMoment / A;

    /// <summary>Elastic–perfectly plastic hinge (bilinear with a flat plateau), no rotation limit.</summary>
    public static HingeBackbone ElasticPerfectlyPlastic(double yieldMoment) => new(yieldMoment);

    /// <summary>Bilinear hinge with hardening up to Mc = ratio·My at plastic rotation <paramref name="a"/>.</summary>
    public static HingeBackbone Bilinear(double yieldMoment, double capping, double a) => new(yieldMoment, capping, a);

    /// <summary>
    /// FEMA 356 Table 5-6 steel beam, flexure, compact section (b/2tf ≤ 52/√Fye, h/tw ≤ 418/√Fye):
    /// a = 9θy, IO = 1θy, LS = 6θy, CP = 8θy (primary members). Strain hardening is represented by Mc/My = 1.1 at point C;
    /// change it with a <c>with</c> expression when a different hardening is wanted. θy = Z·Fye·Lb / 6EIb (FEMA 356
    /// eq. 5-1) is supplied by the caller.
    /// </summary>
    /// <param name="plasticMoment">Mp = Z·Fye (N·m).</param>
    /// <param name="yieldRotation">θy (rad), FEMA 356 eq. 5-1.</param>
    public static HingeBackbone Fema356SteelBeam(double plasticMoment, double yieldRotation) =>
        new(plasticMoment, 1.1, 9 * yieldRotation, yieldRotation, 6 * yieldRotation, 8 * yieldRotation);
}

/// <summary>Lumped plastic hinge assigned to a frame member end for nonlinear static (pushover) analysis.</summary>
/// <param name="Member">Frame member name.</param>
/// <param name="End">Member end(s).</param>
/// <param name="Axis">Bending axis.</param>
/// <param name="Backbone">Moment–rotation backbone.</param>
public sealed record PlasticHinge(string Member, HingeEnd End, HingeAxis Axis, HingeBackbone Backbone);
