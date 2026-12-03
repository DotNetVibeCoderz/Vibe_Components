namespace CivilEngineering.Structural.Loads;

/// <summary>Nature of a load case, used to build code load combinations (SNI 1727:2020 §2.3, ASCE 7-16 §2.3).</summary>
public enum LoadType
{
    /// <summary>Dead load D (self-weight and permanent structure).</summary>
    Dead,
    /// <summary>Superimposed dead load (finishes, partitions, services); treated as D in combinations.</summary>
    SuperDead,
    /// <summary>Live load L.</summary>
    Live,
    /// <summary>Roof live load Lr.</summary>
    RoofLive,
    /// <summary>Rain load R.</summary>
    Rain,
    /// <summary>Snow load S.</summary>
    Snow,
    /// <summary>Wind load W.</summary>
    Wind,
    /// <summary>Horizontal earthquake effect Eh (= ρ·QE).</summary>
    Earthquake,
    /// <summary>Temperature T.</summary>
    Temperature,
    /// <summary>Anything else; not used by automatic combinations.</summary>
    Other,
}

/// <summary>Direction of a member load.</summary>
public enum LoadDirection
{
    /// <summary>Member local x (axial).</summary>
    LocalX,
    /// <summary>Member local y.</summary>
    LocalY,
    /// <summary>Member local z.</summary>
    LocalZ,
    /// <summary>Global X.</summary>
    GlobalX,
    /// <summary>Global Y.</summary>
    GlobalY,
    /// <summary>Global Z (up); gravity loads are negative.</summary>
    GlobalZ,
}

/// <summary>A named load case.</summary>
/// <param name="Name">Unique name (e.g. "D", "L", "EX").</param>
/// <param name="Type">Load type for automatic combinations.</param>
/// <param name="SelfWeightFactor">
/// Multiplier of member self-weight added to this case (1 = include self-weight acting in −Z, 0 = none).
/// </param>
public sealed record LoadCase(string Name, LoadType Type = LoadType.Other, double SelfWeightFactor = 0);

/// <summary>Base type of all loads; each belongs to one load case.</summary>
/// <param name="LoadCase">Load case name.</param>
public abstract record Load(string LoadCase);

/// <summary>Concentrated force (N) and moment (N·m) at a node, global axes.</summary>
public sealed record NodalLoad(string LoadCase, string Node, double Fx = 0, double Fy = 0, double Fz = 0, double Mx = 0, double My = 0, double Mz = 0)
    : Load(LoadCase);

/// <summary>
/// Concentrated force (N) or moment (N·m, about the direction axis) on a member at <see cref="Position"/>
/// measured from node I: metres, or a fraction 0–1 of the length when <see cref="Relative"/> is true.
/// </summary>
public sealed record MemberPointLoad(string LoadCase, string Member, double Position, double Magnitude,
    LoadDirection Direction = LoadDirection.GlobalZ, bool IsMoment = false, bool Relative = false) : Load(LoadCase);

/// <summary>
/// Uniform or trapezoidal line load (N/m, per unit member length) from <see cref="Start"/> to
/// <see cref="End"/> (metres from node I, or fractions when <see cref="Relative"/>; End null = member end).
/// Magnitudes vary linearly from <see cref="StartMagnitude"/> to <see cref="EndMagnitude"/>. A line torque
/// (N·m/m) about local x is given with <see cref="LoadDirection.LocalX"/> and <see cref="IsTorque"/>.
/// </summary>
public sealed record MemberDistributedLoad(string LoadCase, string Member, double StartMagnitude, double EndMagnitude,
    LoadDirection Direction = LoadDirection.GlobalZ, double Start = 0, double? End = null, bool Relative = false, bool IsTorque = false)
    : Load(LoadCase)
{
    /// <summary>Uniform load <paramref name="w"/> (N/m) over the whole member.</summary>
    public static MemberDistributedLoad Uniform(string loadCase, string member, double w, LoadDirection direction = LoadDirection.GlobalZ) =>
        new(loadCase, member, w, w, direction);
}

/// <summary>
/// Uniform pressure (N/m², force per unit shell area) on a shell element. <see cref="LoadDirection.LocalZ"/> acts
/// along the shell normal (positive along local +z); global directions give a traction per unit area in that axis
/// (gravity loads on a horizontal slab: <see cref="LoadDirection.GlobalZ"/> with a negative value). Converted to
/// consistent nodal forces ∫Nᵢ·p dA.
/// </summary>
public sealed record ShellPressureLoad(string LoadCase, string Shell, double Pressure, LoadDirection Direction = LoadDirection.LocalZ) : Load(LoadCase);
