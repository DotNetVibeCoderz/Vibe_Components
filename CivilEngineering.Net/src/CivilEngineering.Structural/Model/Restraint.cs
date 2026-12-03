namespace CivilEngineering.Structural.Model;

/// <summary>The six degrees of freedom of a 3D frame node, in solver order.</summary>
public enum Dof
{
    /// <summary>Translation along global X (m).</summary>
    Ux = 0,
    /// <summary>Translation along global Y (m).</summary>
    Uy = 1,
    /// <summary>Translation along global Z (m), Z is up.</summary>
    Uz = 2,
    /// <summary>Rotation about global X (rad).</summary>
    Rx = 3,
    /// <summary>Rotation about global Y (rad).</summary>
    Ry = 4,
    /// <summary>Rotation about global Z (rad).</summary>
    Rz = 5,
}

/// <summary>Support condition of a node: <c>true</c> means the DOF is fixed (zero displacement).</summary>
public readonly record struct Restraint(bool Ux, bool Uy, bool Uz, bool Rx, bool Ry, bool Rz)
{
    /// <summary>No restraint.</summary>
    public static Restraint Free => default;

    /// <summary>All six DOFs fixed (built-in / encastré support).</summary>
    public static Restraint Fixed => new(true, true, true, true, true, true);

    /// <summary>Translations fixed, rotations free (pin / hinge).</summary>
    public static Restraint Pinned => new(true, true, true, false, false, false);

    /// <summary>Vertical (Z) translation fixed only: a roller on horizontal ground.</summary>
    public static Restraint RollerZ => new(false, false, true, false, false, false);

    /// <summary>Restraint of a single DOF.</summary>
    public bool this[Dof dof] => this[(int)dof];

    /// <summary>Restraint of a DOF by index 0–5 (Ux…Rz).</summary>
    public bool this[int dof] => dof switch
    {
        0 => Ux, 1 => Uy, 2 => Uz, 3 => Rx, 4 => Ry, 5 => Rz,
        _ => throw new ArgumentOutOfRangeException(nameof(dof)),
    };

    /// <summary>True when at least one DOF is restrained.</summary>
    public bool IsSupported => Ux || Uy || Uz || Rx || Ry || Rz;

    /// <summary>Union of two restraints.</summary>
    public Restraint Or(Restraint other) =>
        new(Ux || other.Ux, Uy || other.Uy, Uz || other.Uz, Rx || other.Rx, Ry || other.Ry, Rz || other.Rz);

    /// <summary>Six-character mask such as <c>"111000"</c> (1 = fixed) in Ux…Rz order.</summary>
    public string ToMask() => string.Concat(Ux ? '1' : '0', Uy ? '1' : '0', Uz ? '1' : '0', Rx ? '1' : '0', Ry ? '1' : '0', Rz ? '1' : '0');

    /// <summary>
    /// Parses <c>fixed</c>, <c>pinned</c>, <c>free</c>, <c>roller</c> (= roller-z), <c>roller-x</c>, <c>roller-y</c>
    /// or a six-character 0/1 mask in Ux…Rz order.
    /// </summary>
    public static Restraint Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Free;
        string t = text.Trim().ToLowerInvariant();
        switch (t)
        {
            case "fixed": case "fix": case "jepit": return Fixed;
            case "pinned": case "pin": case "hinge": case "sendi": return Pinned;
            case "free": case "none": return Free;
            case "roller": case "roller-z": case "rol": return RollerZ;
            case "roller-x": return new(true, false, false, false, false, false);
            case "roller-y": return new(false, true, false, false, false, false);
        }
        if (t.Length == 6 && t.All(c => c is '0' or '1'))
            return new(t[0] == '1', t[1] == '1', t[2] == '1', t[3] == '1', t[4] == '1', t[5] == '1');
        throw new FormatException($"Unknown restraint '{text}'. Use fixed, pinned, free, roller, roller-x, roller-y or a 6-digit mask like 111000.");
    }
}

/// <summary>
/// Elastic support springs at a node: translational stiffness in N/m and rotational stiffness in
/// N·m/rad, along / about the global axes (e.g. a pile head or a soil subgrade modulus × tributary area).
/// </summary>
public readonly record struct NodeSprings(double Kx = 0, double Ky = 0, double Kz = 0, double Krx = 0, double Kry = 0, double Krz = 0)
{
    /// <summary>Spring stiffness of a DOF by index 0–5.</summary>
    public double this[int dof] => dof switch
    {
        0 => Kx, 1 => Ky, 2 => Kz, 3 => Krx, 4 => Kry, 5 => Krz,
        _ => throw new ArgumentOutOfRangeException(nameof(dof)),
    };

    /// <summary>True when any stiffness is non-zero.</summary>
    public bool Any => Kx != 0 || Ky != 0 || Kz != 0 || Krx != 0 || Kry != 0 || Krz != 0;
}

/// <summary>
/// End releases of a frame member in local axes: a released DOF transmits no force (for example a
/// moment release makes a pinned connection). Released DOFs are removed by static condensation.
/// </summary>
public readonly record struct MemberReleases(
    bool AxialI = false, bool ShearYI = false, bool ShearZI = false, bool TorsionI = false, bool MomentYI = false, bool MomentZI = false,
    bool AxialJ = false, bool ShearYJ = false, bool ShearZJ = false, bool TorsionJ = false, bool MomentYJ = false, bool MomentZJ = false)
{
    /// <summary>Fully rigid connections at both ends.</summary>
    public static MemberReleases None => default;

    /// <summary>Both bending moments released at end I (pinned start).</summary>
    public static MemberReleases PinnedStart => new(MomentYI: true, MomentZI: true);

    /// <summary>Both bending moments released at end J (pinned end).</summary>
    public static MemberReleases PinnedEnd => new(MomentYJ: true, MomentZJ: true);

    /// <summary>Bending moments released at both ends (a pin-ended frame member; torsion stays connected).</summary>
    public static MemberReleases PinnedBothEnds => new(MomentYI: true, MomentZI: true, MomentYJ: true, MomentZJ: true);

    /// <summary>Release flag of local element DOF 0–11 (I: 0–5, J: 6–11, order Fx, Fy, Fz, Mx, My, Mz).</summary>
    public bool this[int localDof] => localDof switch
    {
        0 => AxialI, 1 => ShearYI, 2 => ShearZI, 3 => TorsionI, 4 => MomentYI, 5 => MomentZI,
        6 => AxialJ, 7 => ShearYJ, 8 => ShearZJ, 9 => TorsionJ, 10 => MomentYJ, 11 => MomentZJ,
        _ => throw new ArgumentOutOfRangeException(nameof(localDof)),
    };

    /// <summary>True when any DOF is released.</summary>
    public bool Any
    {
        get
        {
            for (int i = 0; i < 12; i++) if (this[i]) return true;
            return false;
        }
    }

    /// <summary>Twelve-character 0/1 mask in local DOF order (I then J).</summary>
    public string ToMask()
    {
        Span<char> c = stackalloc char[12];
        for (int i = 0; i < 12; i++) c[i] = this[i] ? '1' : '0';
        return new string(c);
    }

    /// <summary>
    /// Parses <c>none</c>, <c>pinned-start</c>, <c>pinned-end</c>, <c>pinned-both</c> or a 12-character mask
    /// (local DOF order Fx, Fy, Fz, Mx, My, Mz at I then at J).
    /// </summary>
    public static MemberReleases Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return None;
        string t = text.Trim().ToLowerInvariant();
        switch (t)
        {
            case "none": case "rigid": return None;
            case "pinned-start": case "pinned-i": return PinnedStart;
            case "pinned-end": case "pinned-j": return PinnedEnd;
            case "pinned-both": case "pinned": return PinnedBothEnds;
        }
        if (t.Length == 12 && t.All(c => c is '0' or '1'))
        {
            bool B(int i) => t[i] == '1';
            return new(B(0), B(1), B(2), B(3), B(4), B(5), B(6), B(7), B(8), B(9), B(10), B(11));
        }
        throw new FormatException($"Unknown releases '{text}'. Use none, pinned-start, pinned-end, pinned-both or a 12-digit mask.");
    }
}
