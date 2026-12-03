using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Loads;

namespace CivilEngineering.Structural.Model;

/// <summary>
/// A 3D frame/truss model: nodes, members, materials, sections, load cases, loads, combinations and
/// extra masses. Entities are immutable records referenced by unique name; the model itself is a
/// mutable container with fluent <c>Add…</c> helpers. Units: SI (m, N, Pa, kg), global Z up.
/// </summary>
public sealed class StructuralModel
{
    private readonly List<Node> _nodes = [];
    private readonly List<Member> _members = [];
    private readonly Dictionary<string, int> _nodeIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _memberIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Material> _materials = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SectionProperties> _sections = new(StringComparer.Ordinal);
    private readonly List<LoadCase> _loadCases = [];
    private readonly List<Load> _loads = [];
    private readonly List<LoadCombination> _combinations = [];
    private readonly List<NodalMass> _masses = [];
    private readonly List<ShellElement> _shells = [];
    private readonly Dictionary<string, int> _shellIndex = new(StringComparer.Ordinal);
    private readonly List<RigidDiaphragm> _diaphragms = [];
    private readonly List<PlasticHinge> _hinges = [];

    /// <summary>Creates an empty model.</summary>
    public StructuralModel(string name = "Model") => Name = name;

    /// <summary>Model name (used in reports).</summary>
    public string Name { get; set; }

    /// <summary>Nodes in insertion order (the solver numbers DOFs in this order).</summary>
    public IReadOnlyList<Node> Nodes => _nodes;

    /// <summary>Members in insertion order.</summary>
    public IReadOnlyList<Member> Members => _members;

    /// <summary>Materials by name.</summary>
    public IReadOnlyDictionary<string, Material> Materials => _materials;

    /// <summary>Sections by name.</summary>
    public IReadOnlyDictionary<string, SectionProperties> Sections => _sections;

    /// <summary>Load cases in insertion order.</summary>
    public IReadOnlyList<LoadCase> LoadCases => _loadCases;

    /// <summary>All loads.</summary>
    public IReadOnlyList<Load> Loads => _loads;

    /// <summary>Load combinations.</summary>
    public IReadOnlyList<LoadCombination> Combinations => _combinations;

    /// <summary>Additional nodal masses for dynamic analysis.</summary>
    public IReadOnlyList<NodalMass> NodalMasses => _masses;

    /// <summary>Index of a node by name.</summary>
    public int NodeIndex(string name) =>
        _nodeIndex.TryGetValue(name, out int i) ? i : throw new KeyNotFoundException($"Node '{name}' does not exist.");

    /// <summary>Index of a member by name.</summary>
    public int MemberIndex(string name) =>
        _memberIndex.TryGetValue(name, out int i) ? i : throw new KeyNotFoundException($"Member '{name}' does not exist.");

    /// <summary>Node by name.</summary>
    public Node GetNode(string name) => _nodes[NodeIndex(name)];

    /// <summary>Member by name.</summary>
    public Member GetMember(string name) => _members[MemberIndex(name)];

    /// <summary>True when a node exists.</summary>
    public bool HasNode(string name) => _nodeIndex.ContainsKey(name);

    /// <summary>True when a member exists.</summary>
    public bool HasMember(string name) => _memberIndex.ContainsKey(name);

    /// <summary>Length of a member (m).</summary>
    public double MemberLength(Member m) => Vec3.Distance(GetNode(m.NodeI).Position, GetNode(m.NodeJ).Position);

    /// <summary>Local axes of a member.</summary>
    public LocalAxes MemberAxes(Member m) =>
        LocalAxes.Compute(GetNode(m.NodeI).Position, GetNode(m.NodeJ).Position, m.ReferenceVector, m.RollDegrees);

    /// <summary>Adds (or replaces) a material.</summary>
    public Material AddMaterial(Material material)
    {
        ArgumentNullException.ThrowIfNull(material);
        _materials[material.Name] = material;
        return material;
    }

    /// <summary>Adds (or replaces) a section.</summary>
    public SectionProperties AddSection(SectionProperties section)
    {
        ArgumentNullException.ThrowIfNull(section);
        _sections[section.Name] = section;
        return section;
    }

    /// <summary>Adds a node.</summary>
    public Node AddNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (string.IsNullOrWhiteSpace(node.Name)) throw new ArgumentException("Node name is required.", nameof(node));
        if (!_nodeIndex.TryAdd(node.Name, _nodes.Count)) throw new ArgumentException($"Node '{node.Name}' already exists.", nameof(node));
        _nodes.Add(node);
        return node;
    }

    /// <summary>Adds a node at (x, y, z) metres.</summary>
    public Node AddNode(string name, double x, double y, double z, Restraint restraint = default, NodeSprings springs = default) =>
        AddNode(new Node(name, new Vec3(x, y, z), restraint, springs));

    /// <summary>Replaces the restraint of an existing node.</summary>
    public Node SetRestraint(string node, Restraint restraint)
    {
        int i = NodeIndex(node);
        _nodes[i] = _nodes[i] with { Restraint = restraint };
        return _nodes[i];
    }

    /// <summary>Replaces an existing node (same name), e.g. to change springs.</summary>
    public Node ReplaceNode(Node node)
    {
        int i = NodeIndex(node.Name);
        _nodes[i] = node;
        return node;
    }

    /// <summary>Adds a member. Its nodes, material and section must already exist.</summary>
    public Member AddMember(Member member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (string.IsNullOrWhiteSpace(member.Name)) throw new ArgumentException("Member name is required.", nameof(member));
        if (!HasNode(member.NodeI)) throw new ArgumentException($"Member '{member.Name}': node '{member.NodeI}' does not exist.", nameof(member));
        if (!HasNode(member.NodeJ)) throw new ArgumentException($"Member '{member.Name}': node '{member.NodeJ}' does not exist.", nameof(member));
        if (member.NodeI == member.NodeJ) throw new ArgumentException($"Member '{member.Name}' connects node '{member.NodeI}' to itself.", nameof(member));
        if (!_materials.ContainsKey(member.Material)) throw new ArgumentException($"Member '{member.Name}': material '{member.Material}' does not exist.", nameof(member));
        if (!_sections.ContainsKey(member.Section))
        {
            if (SteelShapes.TryGet(member.Section, out var catalogued)) _sections[member.Section] = catalogued! with { Name = member.Section };
            else throw new ArgumentException($"Member '{member.Name}': section '{member.Section}' does not exist.", nameof(member));
        }
        if (!_memberIndex.TryAdd(member.Name, _members.Count)) throw new ArgumentException($"Member '{member.Name}' already exists.", nameof(member));
        _members.Add(member);
        return member;
    }

    /// <summary>
    /// Adds a member between two nodes. A section name found in <see cref="SteelShapes"/> (e.g. "WF 300x150")
    /// is added to the model automatically.
    /// </summary>
    public Member AddMember(string name, string nodeI, string nodeJ, string material, string section,
        MemberType type = MemberType.Frame, MemberReleases releases = default, double rollDegrees = 0, Vec3? referenceVector = null) =>
        AddMember(new Member(name, nodeI, nodeJ, material, section, type, releases, rollDegrees, referenceVector));

    /// <summary>Adds a truss (axial-only) member.</summary>
    public Member AddTruss(string name, string nodeI, string nodeJ, string material, string section) =>
        AddMember(new Member(name, nodeI, nodeJ, material, section, MemberType.Truss));

    /// <summary>Adds a load case.</summary>
    public LoadCase AddLoadCase(LoadCase loadCase)
    {
        ArgumentNullException.ThrowIfNull(loadCase);
        if (_loadCases.Any(c => c.Name == loadCase.Name)) throw new ArgumentException($"Load case '{loadCase.Name}' already exists.", nameof(loadCase));
        if (_combinations.Any(c => c.Name == loadCase.Name)) throw new ArgumentException($"'{loadCase.Name}' is already a combination name.", nameof(loadCase));
        _loadCases.Add(loadCase);
        return loadCase;
    }

    /// <summary>Adds a load case; <paramref name="selfWeight"/> is the self-weight multiplier (1 = include).</summary>
    public LoadCase AddLoadCase(string name, LoadType type = LoadType.Other, double selfWeight = 0) =>
        AddLoadCase(new LoadCase(name, type, selfWeight));

    /// <summary>Load case by name, or null.</summary>
    public LoadCase? FindLoadCase(string name) => _loadCases.FirstOrDefault(c => c.Name == name);

    /// <summary>Adds a load. Its load case and target node/member must exist.</summary>
    public Load AddLoad(Load load)
    {
        ArgumentNullException.ThrowIfNull(load);
        if (FindLoadCase(load.LoadCase) is null) throw new ArgumentException($"Load case '{load.LoadCase}' does not exist.", nameof(load));
        switch (load)
        {
            case NodalLoad n when !HasNode(n.Node):
                throw new ArgumentException($"Nodal load targets unknown node '{n.Node}'.", nameof(load));
            case MemberPointLoad p when !HasMember(p.Member):
                throw new ArgumentException($"Point load targets unknown member '{p.Member}'.", nameof(load));
            case MemberDistributedLoad d when !HasMember(d.Member):
                throw new ArgumentException($"Distributed load targets unknown member '{d.Member}'.", nameof(load));
            case ShellPressureLoad s when !HasShell(s.Shell):
                throw new ArgumentException($"Shell pressure targets unknown shell '{s.Shell}'.", nameof(load));
            case ShellPressureLoad s when s.Direction is LoadDirection.LocalX or LoadDirection.LocalY:
                throw new ArgumentException("Shell pressures act along LocalZ (the normal) or a global axis.", nameof(load));
        }
        _loads.Add(load);
        return load;
    }

    /// <summary>Adds a nodal force (N) / moment (N·m) in global axes.</summary>
    public NodalLoad AddNodalLoad(string loadCase, string node, double fx = 0, double fy = 0, double fz = 0, double mx = 0, double my = 0, double mz = 0) =>
        (NodalLoad)AddLoad(new NodalLoad(loadCase, node, fx, fy, fz, mx, my, mz));

    /// <summary>Adds a uniform line load (N/m) over a whole member.</summary>
    public MemberDistributedLoad AddUniformLoad(string loadCase, string member, double w, LoadDirection direction = LoadDirection.GlobalZ) =>
        (MemberDistributedLoad)AddLoad(MemberDistributedLoad.Uniform(loadCase, member, w, direction));

    /// <summary>Adds a trapezoidal line load (N/m) between <paramref name="start"/> and <paramref name="end"/> (m from node I).</summary>
    public MemberDistributedLoad AddTrapezoidalLoad(string loadCase, string member, double w1, double w2, double start = 0, double? end = null,
        LoadDirection direction = LoadDirection.GlobalZ) =>
        (MemberDistributedLoad)AddLoad(new MemberDistributedLoad(loadCase, member, w1, w2, direction, start, end));

    /// <summary>Adds a concentrated member force (N) at <paramref name="position"/> metres from node I.</summary>
    public MemberPointLoad AddPointLoad(string loadCase, string member, double position, double magnitude, LoadDirection direction = LoadDirection.GlobalZ) =>
        (MemberPointLoad)AddLoad(new MemberPointLoad(loadCase, member, position, magnitude, direction));

    /// <summary>Adds a load combination.</summary>
    public LoadCombination AddCombination(LoadCombination combination)
    {
        ArgumentNullException.ThrowIfNull(combination);
        foreach (var c in combination.Factors.Keys)
            if (FindLoadCase(c) is null) throw new ArgumentException($"Combination '{combination.Name}' references unknown load case '{c}'.", nameof(combination));
        if (_combinations.Any(c => c.Name == combination.Name)) throw new ArgumentException($"Combination '{combination.Name}' already exists.", nameof(combination));
        if (FindLoadCase(combination.Name) is not null) throw new ArgumentException($"'{combination.Name}' is already a load case name.", nameof(combination));
        _combinations.Add(combination);
        return combination;
    }

    /// <summary>Adds a combination from (case, factor) pairs.</summary>
    public LoadCombination AddCombination(string name, params (string Case, double Factor)[] factors) =>
        AddCombination(LoadCombination.Create(name, factors));

    /// <summary>Adds the SNI 1727:2020 / ASCE 7-16 LRFD combinations for the current load cases (see <see cref="LoadCombinations"/>).</summary>
    public IReadOnlyList<LoadCombination> AddCodeCombinations(CombinationOptions? options = null)
    {
        var list = LoadCombinations.Sni1727(_loadCases, options);
        foreach (var c in list)
            if (_combinations.All(x => x.Name != c.Name)) _combinations.Add(c);
        return list;
    }

    /// <summary>Removes all combinations.</summary>
    public void ClearCombinations() => _combinations.Clear();

    /// <summary>Adds a lumped mass (kg) at a node.</summary>
    public NodalMass AddNodalMass(string node, double mass, double rotationalInertia = 0)
    {
        if (!HasNode(node)) throw new ArgumentException($"Node '{node}' does not exist.", nameof(node));
        if (mass < 0 || rotationalInertia < 0) throw new ArgumentOutOfRangeException(nameof(mass), "Masses must be non-negative.");
        var m = new NodalMass(node, mass, rotationalInertia);
        _masses.Add(m);
        return m;
    }

    /// <summary>Total structural self-weight (N) from member densities.</summary>
    public double SelfWeight()
    {
        double w = 0;
        foreach (var m in _members) w += _sections[m.Section].A * _materials[m.Material].UnitWeight * MemberLength(m);
        foreach (var s in _shells) w += ShellArea(s) * s.Thickness * _materials[s.Material].UnitWeight;
        return w;
    }

    /// <summary>Axis-aligned bounds of the nodes (m).</summary>
    public (Vec3 Min, Vec3 Max) Bounds()
    {
        if (_nodes.Count == 0) return (Vec3.Zero, Vec3.Zero);
        Vec3 min = _nodes[0].Position, max = min;
        foreach (var n in _nodes) { min = Vec3.Min(min, n.Position); max = Vec3.Max(max, n.Position); }
        return (min, max);
    }

    // ------------------------------------------------------------------ shells, diaphragms, hinges (0.2)

    /// <summary>Shell elements in insertion order.</summary>
    public IReadOnlyList<ShellElement> Shells => _shells;

    /// <summary>Rigid floor diaphragms.</summary>
    public IReadOnlyList<RigidDiaphragm> Diaphragms => _diaphragms;

    /// <summary>Plastic hinges for pushover analysis.</summary>
    public IReadOnlyList<PlasticHinge> Hinges => _hinges;

    /// <summary>True when a shell exists.</summary>
    public bool HasShell(string name) => _shellIndex.ContainsKey(name);

    /// <summary>Index of a shell by name.</summary>
    public int ShellIndex(string name) =>
        _shellIndex.TryGetValue(name, out int i) ? i : throw new KeyNotFoundException($"Shell '{name}' does not exist.");

    /// <summary>Shell by name.</summary>
    public ShellElement GetShell(string name) => _shells[ShellIndex(name)];

    /// <summary>Area of a shell (m², mid-plane of its two triangles).</summary>
    public double ShellArea(ShellElement shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        Vec3 a = GetNode(shell.Node1).Position, b = GetNode(shell.Node2).Position, c = GetNode(shell.Node3).Position, d = GetNode(shell.Node4).Position;
        return 0.5 * Vec3.Cross(c - a, d - b).Length;
    }

    /// <summary>Adds a four-node shell. Its nodes and material must exist; the thickness must be positive.</summary>
    public ShellElement AddShell(ShellElement shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        if (string.IsNullOrWhiteSpace(shell.Name)) throw new ArgumentException("Shell name is required.", nameof(shell));
        foreach (var n in shell.Nodes)
            if (!HasNode(n)) throw new ArgumentException($"Shell '{shell.Name}': node '{n}' does not exist.", nameof(shell));
        if (shell.Nodes.Distinct(StringComparer.Ordinal).Count() != 4) throw new ArgumentException($"Shell '{shell.Name}' needs four distinct nodes.", nameof(shell));
        if (!_materials.ContainsKey(shell.Material)) throw new ArgumentException($"Shell '{shell.Name}': material '{shell.Material}' does not exist.", nameof(shell));
        if (!(shell.Thickness > 0)) throw new ArgumentException($"Shell '{shell.Name}' needs a positive thickness.", nameof(shell));
        if (!_shellIndex.TryAdd(shell.Name, _shells.Count)) throw new ArgumentException($"Shell '{shell.Name}' already exists.", nameof(shell));
        _shells.Add(shell);
        return shell;
    }

    /// <summary>Adds a shell between four nodes (counter-clockwise about the intended local z).</summary>
    public ShellElement AddShell(string name, string node1, string node2, string node3, string node4, string material, double thickness) =>
        AddShell(new ShellElement(name, node1, node2, node3, node4, material, thickness));

    /// <summary>Adds a uniform shell pressure (N/m²), see <see cref="ShellPressureLoad"/>.</summary>
    public ShellPressureLoad AddShellPressure(string loadCase, string shell, double pressure, LoadDirection direction = LoadDirection.LocalZ) =>
        (ShellPressureLoad)AddLoad(new ShellPressureLoad(loadCase, shell, pressure, direction));

    /// <summary>Adds a rigid floor diaphragm over the given nodes (see <see cref="RigidDiaphragm"/>).</summary>
    public RigidDiaphragm AddRigidDiaphragm(string name, IEnumerable<string> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var list = nodes.Distinct(StringComparer.Ordinal).ToList();
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Diaphragm name is required.", nameof(name));
        if (_diaphragms.Any(d => d.Name == name)) throw new ArgumentException($"Diaphragm '{name}' already exists.", nameof(name));
        if (list.Count < 2) throw new ArgumentException($"Diaphragm '{name}' needs at least two nodes.", nameof(nodes));
        foreach (var n in list)
        {
            if (!HasNode(n)) throw new ArgumentException($"Diaphragm '{name}': node '{n}' does not exist.", nameof(nodes));
            if (_diaphragms.Any(d => d.Nodes.Contains(n))) throw new ArgumentException($"Node '{n}' already belongs to another diaphragm.", nameof(nodes));
        }
        var d = new RigidDiaphragm(name, list);
        _diaphragms.Add(d);
        return d;
    }

    /// <summary>
    /// Adds one rigid diaphragm per elevation (nodes within <paramref name="tolerance"/> metres in Z), skipping the
    /// lowest (base) level, nodes restrained in Ux, Uy or Rz, and levels with fewer than two nodes. Names are "D1", "D2", …
    /// from the bottom.
    /// </summary>
    public IReadOnlyList<RigidDiaphragm> AddDiaphragmsByElevation(double tolerance = 1e-3)
    {
        if (_nodes.Count == 0) return [];
        double baseZ = _nodes.Min(n => n.Position.Z);
        var taken = new HashSet<string>(_diaphragms.SelectMany(d => d.Nodes), StringComparer.Ordinal);
        var levels = _nodes
            .Where(n => n.Position.Z - baseZ > tolerance && !n.Restraint.Ux && !n.Restraint.Uy && !n.Restraint.Rz && !taken.Contains(n.Name))
            .GroupBy(n => (long)Math.Round((n.Position.Z - baseZ) / tolerance))
            .OrderBy(g => g.Key)
            .ToList();
        var added = new List<RigidDiaphragm>();
        int k = _diaphragms.Count;
        foreach (var g in levels)
        {
            var names = g.Select(n => n.Name).ToList();
            if (names.Count < 2) continue;
            string name;
            do name = $"D{++k}"; while (_diaphragms.Any(d => d.Name == name));
            added.Add(AddRigidDiaphragm(name, names));
        }
        return added;
    }

    /// <summary>Removes all diaphragms.</summary>
    public void ClearDiaphragms() => _diaphragms.Clear();

    /// <summary>Assigns a plastic hinge to a frame member (see <see cref="PlasticHinge"/>).</summary>
    public PlasticHinge AddHinge(PlasticHinge hinge)
    {
        ArgumentNullException.ThrowIfNull(hinge);
        if (!HasMember(hinge.Member)) throw new ArgumentException($"Hinge on unknown member '{hinge.Member}'.", nameof(hinge));
        if (GetMember(hinge.Member).Type != MemberType.Frame) throw new ArgumentException($"Hinges need a frame member; '{hinge.Member}' is a truss.", nameof(hinge));
        if (!(hinge.Backbone.YieldMoment > 0)) throw new ArgumentException($"Hinge on '{hinge.Member}' needs a positive yield moment.", nameof(hinge));
        if (hinge.Backbone.CappingMomentRatio < 1) throw new ArgumentException("Mc/My must be at least 1 (softening before point C is not supported).", nameof(hinge));
        if (_hinges.Any(h => h.Member == hinge.Member && h.Axis == hinge.Axis && (h.End == HingeEnd.Both || hinge.End == HingeEnd.Both || h.End == hinge.End)))
            throw new ArgumentException($"Member '{hinge.Member}' already has a {hinge.Axis} hinge at that end.", nameof(hinge));
        _hinges.Add(hinge);
        return hinge;
    }

    /// <summary>Adds a hinge with the given backbone at member end(s) (default: major axis, both ends).</summary>
    public PlasticHinge AddHinge(string member, HingeBackbone backbone, HingeEnd end = HingeEnd.Both, HingeAxis axis = HingeAxis.Major) =>
        AddHinge(new PlasticHinge(member, end, axis, backbone));
}
