using System.Text.Json;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Serialization;

/// <summary>
/// Reads and writes <see cref="StructuralModel"/>s as JSON (System.Text.Json source generation, trimming/AOT safe)
/// and writes analysis results. Property names are camelCase and case-insensitive on input; comments and
/// trailing commas are allowed.
/// </summary>
/// <example>
/// <code>
/// var model = StructuralModelJson.Load("portal.json");
/// var results = model.Analyze();
/// File.WriteAllText("results.json", StructuralModelJson.SerializeResults(results, diagramStations: 11));
/// </code>
/// </example>
public static class StructuralModelJson
{
    /// <summary>Parses a JSON model.</summary>
    /// <exception cref="FormatException">The document is invalid (message names the offending entity).</exception>
    public static StructuralModel Deserialize(string json)
    {
        ModelDocument? doc;
        try { doc = JsonSerializer.Deserialize(json, StructuralJsonContext.Default.ModelDocument); }
        catch (JsonException ex) { throw new FormatException($"Invalid model JSON: {ex.Message}", ex); }
        if (doc is null) throw new FormatException("The JSON document is empty.");
        return FromDocument(doc);
    }

    /// <summary>Loads a JSON model file.</summary>
    public static StructuralModel Load(string path) => Deserialize(File.ReadAllText(path));

    /// <summary>Writes a model as indented JSON.</summary>
    public static string Serialize(StructuralModel model) =>
        JsonSerializer.Serialize(ToDocument(model), StructuralJsonContext.Default.ModelDocument);

    /// <summary>Saves a model to a JSON file.</summary>
    public static void Save(StructuralModel model, string path) => File.WriteAllText(path, Serialize(model));

    /// <summary>Builds a model from a document.</summary>
    public static StructuralModel FromDocument(ModelDocument doc)
    {
        var m = new StructuralModel(doc.Name ?? "Model");
        try
        {
            foreach (var x in doc.Materials) m.AddMaterial(ToMaterial(x));
            foreach (var x in doc.Sections) m.AddSection(ToSection(x));
            foreach (var x in doc.Nodes)
            {
                var springs = x.Springs is { Length: 6 } s ? new NodeSprings(s[0], s[1], s[2], s[3], s[4], s[5])
                    : x.Springs is null ? default : throw new FormatException($"Node '{x.Name}': springs need 6 values.");
                m.AddNode(new Node(x.Name, new Vec3(x.X, x.Y, x.Z), Restraint.Parse(x.Restraint), springs));
            }
            foreach (var x in doc.Members)
            {
                var type = (x.Type ?? "frame").ToLowerInvariant() switch
                {
                    "frame" or "beam" or "column" => MemberType.Frame,
                    "truss" or "bar" => MemberType.Truss,
                    _ => throw new FormatException($"Member '{x.Name}': unknown type '{x.Type}'."),
                };
                Vec3? reference = x.Reference is { Length: 3 } r ? new Vec3(r[0], r[1], r[2]) : null;
                m.AddMember(new Member(x.Name, x.I, x.J, x.Material, x.Section, type, MemberReleases.Parse(x.Releases), x.Roll ?? 0, reference));
            }
            foreach (var x in doc.LoadCases) m.AddLoadCase(x.Name, ParseEnum<LoadType>(x.Type ?? "other", $"load case '{x.Name}'"), x.SelfWeight);
            foreach (var x in doc.NodalLoads) m.AddNodalLoad(x.Case, x.Node, x.Fx, x.Fy, x.Fz, x.Mx, x.My, x.Mz);
            foreach (var x in doc.MemberLoads) m.AddLoad(ToMemberLoad(x));
            foreach (var x in doc.Combinations)
            {
                var kind = (x.Kind ?? "strength").Equals("service", StringComparison.OrdinalIgnoreCase) ? CombinationKind.Service : CombinationKind.Strength;
                m.AddCombination(new LoadCombination(x.Name, new Dictionary<string, double>(x.Factors, StringComparer.Ordinal), kind));
            }
            if (doc.AutoCombinations is { } auto)
            {
                if (!auto.Code.Replace(" ", "").Replace(":", "").StartsWith("SNI1727", StringComparison.OrdinalIgnoreCase)
                    && !auto.Code.Replace(" ", "").StartsWith("ASCE7", StringComparison.OrdinalIgnoreCase))
                    throw new FormatException($"Unknown combination code '{auto.Code}' (use SNI1727 or ASCE7).");
                m.AddCodeCombinations(new CombinationOptions(auto.Sds, auto.Redundancy, auto.ReducedLiveLoadFactor, auto.OrthogonalSeismic, auto.IncludeService));
            }
            foreach (var x in doc.Masses) m.AddNodalMass(x.Node, x.Mass, x.RotationalInertia);
            foreach (var x in doc.Shells ?? [])
            {
                if (x.Nodes.Length != 4) throw new FormatException($"Shell '{x.Name}' needs four nodes.");
                m.AddShell(x.Name, x.Nodes[0], x.Nodes[1], x.Nodes[2], x.Nodes[3], x.Material, x.Thickness);
            }
            foreach (var x in doc.ShellLoads ?? [])
                m.AddShellPressure(x.Case, x.Shell, x.Pressure, ParseEnum<LoadDirection>(x.Direction ?? "LocalZ", $"pressure on shell '{x.Shell}'"));
            foreach (var x in doc.Diaphragms ?? []) m.AddRigidDiaphragm(x.Name, x.Nodes);
            foreach (var x in doc.Hinges ?? [])
            {
                double inf = double.PositiveInfinity;
                m.AddHinge(new PlasticHinge(x.Member, ParseEnum<HingeEnd>(x.End ?? "both", $"hinge on '{x.Member}'"),
                    ParseEnum<HingeAxis>(x.Axis ?? "major", $"hinge on '{x.Member}'"),
                    new HingeBackbone(x.My, x.McMy ?? 1, x.A ?? inf, x.Io ?? inf, x.Ls ?? inf, x.Cp ?? inf)));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException)
        {
            throw new FormatException(ex.Message, ex);
        }
        return m;
    }

    /// <summary>Converts a model to its document form.</summary>
    public static ModelDocument ToDocument(StructuralModel model)
    {
        var doc = new ModelDocument { Name = model.Name };
        foreach (var mat in model.Materials.Values)
            doc.Materials.Add(new MaterialDocument
            {
                Name = mat.Name, Type = mat.Kind.ToString().ToLowerInvariant(), E = mat.E, G = mat.G, Density = mat.Density,
                Fy = mat.Fy == 0 ? null : mat.Fy, Fu = mat.Fu == 0 ? null : mat.Fu, Fc = mat.Fc == 0 ? null : mat.Fc,
            });
        foreach (var s in model.Sections.Values)
        {
            if (SteelShapes.Contains(s.Name) && SteelShapes.Get(s.Name).A == s.A)
            {
                doc.Sections.Add(new SectionDocument { Name = s.Name, Catalog = s.Name });
                continue;
            }
            doc.Sections.Add(new SectionDocument
            {
                Name = s.Name, Shape = "general", A = s.A, Iy = s.Iy, Iz = s.Iz, J = s.J, Avy = s.Avy, Avz = s.Avz,
                Sy = s.Sy, Sz = s.Sz, Zy = s.Zy, Zz = s.Zz, Cw = s.Cw,
            });
        }
        foreach (var n in model.Nodes)
            doc.Nodes.Add(new NodeDocument
            {
                Name = n.Name, X = n.Position.X, Y = n.Position.Y, Z = n.Position.Z,
                Restraint = n.Restraint.IsSupported ? n.Restraint.ToMask() : null,
                Springs = n.Springs.Any ? [n.Springs.Kx, n.Springs.Ky, n.Springs.Kz, n.Springs.Krx, n.Springs.Kry, n.Springs.Krz] : null,
            });
        foreach (var mem in model.Members)
            doc.Members.Add(new MemberDocument
            {
                Name = mem.Name, I = mem.NodeI, J = mem.NodeJ, Material = mem.Material, Section = mem.Section,
                Type = mem.Type == MemberType.Truss ? "truss" : null,
                Releases = mem.Releases.Any ? mem.Releases.ToMask() : null,
                Roll = mem.RollDegrees == 0 ? null : mem.RollDegrees,
                Reference = mem.ReferenceVector is { } r ? [r.X, r.Y, r.Z] : null,
            });
        foreach (var lc in model.LoadCases)
            doc.LoadCases.Add(new LoadCaseDocument { Name = lc.Name, Type = lc.Type.ToString().ToLowerInvariant(), SelfWeight = lc.SelfWeightFactor });
        foreach (var load in model.Loads)
        {
            switch (load)
            {
                case NodalLoad n:
                    doc.NodalLoads.Add(new NodalLoadDocument { Case = n.LoadCase, Node = n.Node, Fx = n.Fx, Fy = n.Fy, Fz = n.Fz, Mx = n.Mx, My = n.My, Mz = n.Mz });
                    break;
                case MemberPointLoad p:
                    doc.MemberLoads.Add(new MemberLoadDocument
                    {
                        Case = p.LoadCase, Member = p.Member, Kind = p.IsMoment ? "moment" : "point", Direction = p.Direction.ToString(),
                        Value = p.Magnitude, Position = p.Position, Relative = p.Relative,
                    });
                    break;
                case MemberDistributedLoad d:
                    doc.MemberLoads.Add(new MemberLoadDocument
                    {
                        Case = d.LoadCase, Member = d.Member, Kind = d.IsTorque ? "torque" : "trapezoidal", Direction = d.Direction.ToString(),
                        W1 = d.StartMagnitude, W2 = d.EndMagnitude, Start = d.Start, End = d.End, Relative = d.Relative,
                    });
                    break;
            }
        }
        foreach (var c in model.Combinations)
            doc.Combinations.Add(new CombinationDocument
            {
                Name = c.Name, Factors = new Dictionary<string, double>(c.Factors), Kind = c.Kind == CombinationKind.Service ? "service" : null,
            });
        foreach (var nm in model.NodalMasses) doc.Masses.Add(new NodalMassDocument { Node = nm.Node, Mass = nm.Mass, RotationalInertia = nm.RotationalInertia });
        if (model.Shells.Count > 0)
            doc.Shells = model.Shells.Select(s => new ShellDocument { Name = s.Name, Nodes = [.. s.Nodes], Material = s.Material, Thickness = s.Thickness }).ToList();
        var shellLoads = model.Loads.OfType<ShellPressureLoad>().ToList();
        if (shellLoads.Count > 0)
            doc.ShellLoads = shellLoads.Select(s => new ShellLoadDocument
            {
                Case = s.LoadCase, Shell = s.Shell, Pressure = s.Pressure, Direction = s.Direction == LoadDirection.LocalZ ? null : s.Direction.ToString(),
            }).ToList();
        if (model.Diaphragms.Count > 0)
            doc.Diaphragms = model.Diaphragms.Select(d => new DiaphragmDocument { Name = d.Name, Nodes = [.. d.Nodes] }).ToList();
        if (model.Hinges.Count > 0)
            doc.Hinges = model.Hinges.Select(h => new HingeDocument
            {
                Member = h.Member, End = h.End.ToString().ToLowerInvariant(), Axis = h.Axis.ToString().ToLowerInvariant(), My = h.Backbone.YieldMoment,
                McMy = h.Backbone.CappingMomentRatio == 1 ? null : h.Backbone.CappingMomentRatio,
                A = Finite(h.Backbone.A), Io = Finite(h.Backbone.ImmediateOccupancy), Ls = Finite(h.Backbone.LifeSafety), Cp = Finite(h.Backbone.CollapsePrevention),
            }).ToList();
        return doc;
    }

    /// <summary>
    /// Serializes analysis results (displacements, reactions, member end forces and, when
    /// <paramref name="diagramStations"/> &gt; 1, sampled member diagrams) as indented JSON.
    /// </summary>
    public static string SerializeResults(AnalysisResults results, int diagramStations = 0)
    {
        var doc = new ResultsDocument
        {
            Model = results.Model.Name, Solver = results.Solver, Equations = results.EquationCount,
            AutoRestrainedDofs = [.. results.AutoRestrainedDofs],
        };
        foreach (var (r, kind) in results.LoadCases.Values.Select(r => (r, "case")).Concat(results.Combinations.Values.Select(r => (r, "combination"))))
        {
            var eq = r.Equilibrium;
            var (maxNode, maxValue) = r.MaxDisplacement();
            var set = new ResultSetDocument
            {
                Name = r.Name, Kind = kind, ForceResidual = eq.ForceResidual, MomentResidual = eq.MomentResidual,
                MaxDisplacementNode = maxNode, MaxDisplacement = maxValue,
            };
            foreach (var d in r.Displacements)
                set.Displacements.Add(new NodeValuesDocument { Node = d.Node, Values = [d.Translation.X, d.Translation.Y, d.Translation.Z, d.Rotation.X, d.Rotation.Y, d.Rotation.Z] });
            foreach (var re in r.Reactions)
                set.Reactions.Add(new NodeValuesDocument { Node = re.Node, Values = [re.Force.X, re.Force.Y, re.Force.Z, re.Moment.X, re.Moment.Y, re.Moment.Z] });
            for (int i = 0; i < results.Model.Members.Count; i++)
            {
                var ef = r.EndForces(i);
                var md = new MemberForcesDocument
                {
                    Member = ef.Member,
                    I = [ef.I.Fx, ef.I.Fy, ef.I.Fz, ef.I.Mx, ef.I.My, ef.I.Mz],
                    J = [ef.J.Fx, ef.J.Fy, ef.J.Fz, ef.J.Mx, ef.J.My, ef.J.Mz],
                };
                if (diagramStations > 1)
                {
                    var dg = r.Diagram(i, diagramStations);
                    md.Diagram = new DiagramDocument { X = dg.X, N = dg.N, Vy = dg.Vy, Vz = dg.Vz, T = dg.T, My = dg.My, Mz = dg.Mz, Uy = dg.Uy, Uz = dg.Uz };
                }
                set.Members.Add(md);
            }
            doc.Results.Add(set);
        }
        return JsonSerializer.Serialize(doc, StructuralJsonContext.Default.ResultsDocument);
    }

    private static Material ToMaterial(MaterialDocument x)
    {
        string type = x.Type.ToLowerInvariant();
        Material mat;
        switch (type)
        {
            case "steel":
                mat = x.Grade is { } g ? Material.SteelGrade(g) with { Name = x.Name } : Material.Steel(x.Name, x.Fy ?? 250e6, x.Fu ?? 410e6);
                break;
            case "concrete":
                mat = Material.Concrete(x.Name, x.Fc ?? throw new FormatException($"Concrete material '{x.Name}' needs fc (Pa)."), x.Fy ?? 420e6);
                break;
            case "elastic":
            case "other":
                if (x.E is null) throw new FormatException($"Material '{x.Name}' needs E (Pa).");
                mat = Material.Elastic(x.Name, x.E.Value, x.Nu ?? 0.3, x.Density ?? 0);
                break;
            default:
                throw new FormatException($"Material '{x.Name}': unknown type '{x.Type}' (steel, concrete, elastic).");
        }
        if (x.E is { } e) mat = mat with { E = e, G = x.G ?? e / (2 * (1 + (x.Nu ?? mat.PoissonRatio))) };
        else if (x.G is { } gg) mat = mat with { G = gg };
        if (x.Density is { } rho) mat = mat with { Density = rho };
        if (x.Fy is { } fy) mat = mat with { Fy = fy };
        if (x.Fu is { } fu) mat = mat with { Fu = fu };
        return mat;
    }

    private static SectionProperties ToSection(SectionDocument x)
    {
        double Need(double? v, string what) => v ?? throw new FormatException($"Section '{x.Name}' needs '{what}'.");
        if (x.Catalog is { } cat) return SteelShapes.Get(cat) with { Name = x.Name };
        string shape = (x.Shape ?? (x.A is not null ? "general" : "")).ToLowerInvariant();
        return shape switch
        {
            "rectangle" or "rect" => SectionProperties.Rectangle(x.Name, Need(x.B, "b"), Need(x.H, "h")),
            "circle" => SectionProperties.Circle(x.Name, Need(x.D, "d")),
            "pipe" or "chs" => SectionProperties.Pipe(x.Name, Need(x.D, "d"), Need(x.T, "t")),
            "hollow-rectangle" or "rhs" or "shs" or "box" => SectionProperties.HollowRectangle(x.Name, Need(x.B, "b"), Need(x.H, "h"), Need(x.T, "t")),
            "i" or "wf" or "h" or "i-section" => SectionProperties.ISection(x.Name, Need(x.D, "d"), Need(x.Bf, "bf"), Need(x.Tf, "tf"), Need(x.Tw, "tw"), x.R ?? 0),
            "polygon" => SectionProperties.FromPolygon(x.Name,
                new Polygon2((x.Points ?? throw new FormatException($"Section '{x.Name}' needs 'points'.")).Select(p => p.Length == 2
                    ? new Vec2(p[0], p[1]) : throw new FormatException($"Section '{x.Name}': points must be [z, y] pairs."))), x.J),
            "general" => new SectionProperties
            {
                Name = x.Name, A = Need(x.A, "A"), Iy = Need(x.Iy, "Iy"), Iz = Need(x.Iz, "Iz"), J = Need(x.J, "J"),
                Avy = x.Avy ?? 0, Avz = x.Avz ?? 0, Sy = x.Sy ?? 0, Sz = x.Sz ?? 0, Zy = x.Zy ?? 0, Zz = x.Zz ?? 0, Cw = x.Cw ?? 0,
            },
            _ => throw new FormatException($"Section '{x.Name}': give 'catalog', a 'shape' (rectangle, circle, pipe, hollow-rectangle, i, polygon, general) or properties."),
        };
    }

    private static Load ToMemberLoad(MemberLoadDocument x)
    {
        var dir = ParseEnum<LoadDirection>(x.Direction ?? "GlobalZ", $"load on member '{x.Member}'");
        string what = $"{x.Kind} load on member '{x.Member}'";
        double Need(double? v, string n) => v ?? throw new FormatException($"The {what} needs '{n}'.");
        return x.Kind.ToLowerInvariant() switch
        {
            "uniform" => new MemberDistributedLoad(x.Case, x.Member, Need(x.W, "w"), x.W!.Value, dir, x.Start ?? 0, x.End, x.Relative),
            "trapezoidal" or "distributed" => new MemberDistributedLoad(x.Case, x.Member, Need(x.W1, "w1"), x.W2 ?? x.W1!.Value, dir, x.Start ?? 0, x.End, x.Relative),
            "point" => new MemberPointLoad(x.Case, x.Member, Need(x.Position, "position"), Need(x.Value, "value"), dir, false, x.Relative),
            "moment" => new MemberPointLoad(x.Case, x.Member, Need(x.Position, "position"), Need(x.Value, "value"), dir, true, x.Relative),
            "torque" => new MemberDistributedLoad(x.Case, x.Member, Need(x.W1 ?? x.W, "w1"), x.W2 ?? (x.W1 ?? x.W)!.Value, LoadDirection.LocalX,
                x.Start ?? 0, x.End, x.Relative, IsTorque: true),
            _ => throw new FormatException($"Unknown member load kind '{x.Kind}' (uniform, trapezoidal, point, moment, torque)."),
        };
    }

    private static double? Finite(double v) => double.IsFinite(v) ? v : null;

    private static T ParseEnum<T>(string text, string context) where T : struct, Enum =>
        Enum.TryParse<T>(text.Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal), true, out var v)
            ? v : throw new FormatException($"Unknown value '{text}' for {context}. Allowed: {string.Join(", ", Enum.GetNames<T>())}.");
}
