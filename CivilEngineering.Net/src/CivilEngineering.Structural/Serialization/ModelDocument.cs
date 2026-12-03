using System.Text.Json.Serialization;

namespace CivilEngineering.Structural.Serialization;

/// <summary>JSON document of a structural model (SI units: m, N, Pa, kg). See <see cref="StructuralModelJson"/>.</summary>
public sealed class ModelDocument
{
    /// <summary>Model name.</summary>
    public string? Name { get; set; }
    /// <summary>Informative unit note; values are always SI.</summary>
    public string? Units { get; set; } = "SI (m, N, Pa, kg)";
    /// <summary>Materials.</summary>
    public List<MaterialDocument> Materials { get; set; } = [];
    /// <summary>Sections.</summary>
    public List<SectionDocument> Sections { get; set; } = [];
    /// <summary>Nodes.</summary>
    public List<NodeDocument> Nodes { get; set; } = [];
    /// <summary>Members.</summary>
    public List<MemberDocument> Members { get; set; } = [];
    /// <summary>Load cases.</summary>
    public List<LoadCaseDocument> LoadCases { get; set; } = [];
    /// <summary>Nodal loads.</summary>
    public List<NodalLoadDocument> NodalLoads { get; set; } = [];
    /// <summary>Member loads.</summary>
    public List<MemberLoadDocument> MemberLoads { get; set; } = [];
    /// <summary>Explicit combinations.</summary>
    public List<CombinationDocument> Combinations { get; set; } = [];
    /// <summary>Automatic code combinations (added after the explicit ones).</summary>
    public AutoCombinationDocument? AutoCombinations { get; set; }
    /// <summary>Additional nodal masses.</summary>
    public List<NodalMassDocument> Masses { get; set; } = [];
    /// <summary>Four-node shells (0.2; omitted when empty).</summary>
    public List<ShellDocument>? Shells { get; set; }
    /// <summary>Uniform shell pressures (0.2).</summary>
    public List<ShellLoadDocument>? ShellLoads { get; set; }
    /// <summary>Rigid floor diaphragms (0.2).</summary>
    public List<DiaphragmDocument>? Diaphragms { get; set; }
    /// <summary>Plastic hinges for pushover analysis (0.2).</summary>
    public List<HingeDocument>? Hinges { get; set; }
}

/// <summary>Material entry. <c>type</c>: steel | concrete | elastic. Steel may give <c>grade</c> ("BJ 41", "A992").</summary>
public sealed class MaterialDocument
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "elastic";
    public string? Grade { get; set; }
    /// <summary>Young's modulus (Pa).</summary>
    public double? E { get; set; }
    /// <summary>Poisson's ratio.</summary>
    public double? Nu { get; set; }
    /// <summary>Shear modulus (Pa); overrides ν.</summary>
    public double? G { get; set; }
    /// <summary>Density (kg/m³).</summary>
    public double? Density { get; set; }
    /// <summary>Yield stress (Pa).</summary>
    public double? Fy { get; set; }
    /// <summary>Tensile strength (Pa).</summary>
    public double? Fu { get; set; }
    /// <summary>Concrete strength f'c (Pa).</summary>
    public double? Fc { get; set; }
}

/// <summary>
/// Section entry: either <c>catalog</c> (e.g. "WF 300x150"), a parametric <c>shape</c> (rectangle b,h | circle d |
/// pipe d,t | hollow-rectangle b,h,t | i d,bf,tf,tw,r | polygon points) or explicit properties (A, Iy, Iz, J, …).
/// </summary>
public sealed class SectionDocument
{
    public string Name { get; set; } = "";
    public string? Catalog { get; set; }
    public string? Shape { get; set; }
    public double? B { get; set; }
    public double? H { get; set; }
    public double? D { get; set; }
    public double? T { get; set; }
    public double? Bf { get; set; }
    public double? Tf { get; set; }
    public double? Tw { get; set; }
    public double? R { get; set; }
    /// <summary>Polygon outline [[z, y], …] in metres for shape "polygon".</summary>
    public List<double[]>? Points { get; set; }
    public double? A { get; set; }
    public double? Iy { get; set; }
    public double? Iz { get; set; }
    public double? J { get; set; }
    public double? Avy { get; set; }
    public double? Avz { get; set; }
    public double? Sy { get; set; }
    public double? Sz { get; set; }
    public double? Zy { get; set; }
    public double? Zz { get; set; }
    public double? Cw { get; set; }
}

/// <summary>Node entry; <c>restraint</c>: fixed | pinned | free | roller | roller-x | roller-y | 6-digit mask (Ux..Rz).</summary>
public sealed class NodeDocument
{
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public string? Restraint { get; set; }
    /// <summary>Spring stiffnesses [Kx, Ky, Kz, Krx, Kry, Krz] (N/m, N·m/rad).</summary>
    public double[]? Springs { get; set; }
}

/// <summary>Member entry; <c>type</c>: frame | truss; <c>releases</c>: none | pinned-start | pinned-end | pinned-both | 12-digit mask.</summary>
public sealed class MemberDocument
{
    public string Name { get; set; } = "";
    public string I { get; set; } = "";
    public string J { get; set; } = "";
    public string Material { get; set; } = "";
    public string Section { get; set; } = "";
    public string? Type { get; set; }
    public string? Releases { get; set; }
    /// <summary>Roll angle (degrees).</summary>
    public double? Roll { get; set; }
    /// <summary>Reference vector [x, y, z] for local y.</summary>
    public double[]? Reference { get; set; }
}

/// <summary>Load case; <c>type</c>: dead | superdead | live | rooflive | rain | snow | wind | earthquake | temperature | other.</summary>
public sealed class LoadCaseDocument
{
    public string Name { get; set; } = "";
    public string? Type { get; set; }
    /// <summary>Self-weight multiplier (1 = include self-weight).</summary>
    public double SelfWeight { get; set; }
}

/// <summary>Nodal load (N, N·m, global axes).</summary>
public sealed class NodalLoadDocument
{
    public string Case { get; set; } = "";
    public string Node { get; set; } = "";
    public double Fx { get; set; }
    public double Fy { get; set; }
    public double Fz { get; set; }
    public double Mx { get; set; }
    public double My { get; set; }
    public double Mz { get; set; }
}

/// <summary>
/// Member load; <c>kind</c>: uniform (w) | trapezoidal (w1, w2, start, end) | point (value, position) |
/// moment (value, position) | torque (w1, w2). <c>direction</c>: GlobalX/Y/Z or LocalX/Y/Z (default GlobalZ).
/// Positions in m from node I, or fractions when <c>relative</c>.
/// </summary>
public sealed class MemberLoadDocument
{
    public string Case { get; set; } = "";
    public string Member { get; set; } = "";
    public string Kind { get; set; } = "uniform";
    public string? Direction { get; set; }
    public double? W { get; set; }
    public double? W1 { get; set; }
    public double? W2 { get; set; }
    public double? Start { get; set; }
    public double? End { get; set; }
    public double? Value { get; set; }
    public double? Position { get; set; }
    public bool Relative { get; set; }
}

/// <summary>Explicit combination.</summary>
public sealed class CombinationDocument
{
    public string Name { get; set; } = "";
    public Dictionary<string, double> Factors { get; set; } = [];
    /// <summary>strength | service.</summary>
    public string? Kind { get; set; }
}

/// <summary>Automatic SNI 1727:2020 / ASCE 7-16 combinations.</summary>
public sealed class AutoCombinationDocument
{
    public string Code { get; set; } = "SNI1727";
    public double Sds { get; set; }
    public double Redundancy { get; set; } = 1.0;
    public bool ReducedLiveLoadFactor { get; set; }
    public bool OrthogonalSeismic { get; set; } = true;
    public bool IncludeService { get; set; }
}

/// <summary>Nodal mass (kg, kg·m²).</summary>
public sealed class NodalMassDocument
{
    public string Node { get; set; } = "";
    public double Mass { get; set; }
    public double RotationalInertia { get; set; }
}

/// <summary>Results document written by <see cref="StructuralModelJson.SerializeResults"/>.</summary>
public sealed class ResultsDocument
{
    public string? Model { get; set; }
    public string? Solver { get; set; }
    public int Equations { get; set; }
    public List<string> AutoRestrainedDofs { get; set; } = [];
    public List<ResultSetDocument> Results { get; set; } = [];
}

/// <summary>Results of one case or combination.</summary>
public sealed class ResultSetDocument
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "case";
    public double ForceResidual { get; set; }
    public double MomentResidual { get; set; }
    public string? MaxDisplacementNode { get; set; }
    public double MaxDisplacement { get; set; }
    public List<NodeValuesDocument> Displacements { get; set; } = [];
    public List<NodeValuesDocument> Reactions { get; set; } = [];
    public List<MemberForcesDocument> Members { get; set; } = [];
}

/// <summary>Six values at a node (Ux..Rz or Fx..Mz).</summary>
public sealed class NodeValuesDocument
{
    public string Node { get; set; } = "";
    public double[] Values { get; set; } = [];
}

/// <summary>Member end forces (local) and an optional sampled diagram.</summary>
public sealed class MemberForcesDocument
{
    public string Member { get; set; } = "";
    public double[] I { get; set; } = [];
    public double[] J { get; set; } = [];
    public DiagramDocument? Diagram { get; set; }
}

/// <summary>Sampled member diagram.</summary>
public sealed class DiagramDocument
{
    public double[] X { get; set; } = [];
    public double[] N { get; set; } = [];
    public double[] Vy { get; set; } = [];
    public double[] Vz { get; set; } = [];
    public double[] T { get; set; } = [];
    public double[] My { get; set; } = [];
    public double[] Mz { get; set; } = [];
    public double[] Uy { get; set; } = [];
    public double[] Uz { get; set; } = [];
}

/// <summary>Shell entry: four corner nodes (counter-clockwise about the local z axis), material and thickness (m).</summary>
public sealed class ShellDocument
{
    public string Name { get; set; } = "";
    /// <summary>Corner node names (4).</summary>
    public string[] Nodes { get; set; } = [];
    public string Material { get; set; } = "";
    /// <summary>Thickness (m).</summary>
    public double Thickness { get; set; }
}

/// <summary>Uniform pressure on a shell (N/m²); direction LocalZ (normal, default) or GlobalX/Y/Z.</summary>
public sealed class ShellLoadDocument
{
    public string Case { get; set; } = "";
    public string Shell { get; set; } = "";
    /// <summary>Pressure (N/m²).</summary>
    public double Pressure { get; set; }
    public string? Direction { get; set; }
}

/// <summary>Rigid diaphragm: its nodes move rigidly in the XY plane.</summary>
public sealed class DiaphragmDocument
{
    public string Name { get; set; } = "";
    public string[] Nodes { get; set; } = [];
}

/// <summary>
/// Plastic hinge: member, end (i, j, both), axis (major, minor), yield moment My (N·m), optional Mc/My, a, io, ls, cp (rad).
/// </summary>
public sealed class HingeDocument
{
    public string Member { get; set; } = "";
    public string? End { get; set; }
    public string? Axis { get; set; }
    /// <summary>Yield moment (N·m).</summary>
    public double My { get; set; }
    public double? McMy { get; set; }
    public double? A { get; set; }
    public double? Io { get; set; }
    public double? Ls { get; set; }
    public double? Cp { get; set; }
}

/// <summary>Source-generated (AOT-safe) serializer context.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ModelDocument))]
[JsonSerializable(typeof(ResultsDocument))]
internal sealed partial class StructuralJsonContext : JsonSerializerContext;
