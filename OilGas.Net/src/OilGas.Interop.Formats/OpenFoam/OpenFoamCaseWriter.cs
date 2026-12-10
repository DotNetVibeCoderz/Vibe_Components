using System.Globalization;
using System.Text;
using OilGas.CFD;

namespace OilGas.Interop.Formats.OpenFoam;

/// <summary>Single-block 2D structured mesh (one cell thick, front/back <c>empty</c>) written as a blockMeshDict.</summary>
/// <param name="Nx">Cells along x.</param>
/// <param name="Ny">Cells along y.</param>
/// <param name="LengthX">Domain length x (mesh units).</param>
/// <param name="LengthY">Domain length y (mesh units).</param>
/// <param name="Thickness">Extrusion thickness (mesh units).</param>
/// <param name="ConvertToMeters">blockMesh scale factor.</param>
public sealed record OpenFoamMesh2D(int Nx, int Ny, double LengthX, double LengthY, double Thickness = 0.01, double ConvertToMeters = 1)
{
    /// <summary>Number of cells.</summary>
    public int CellCount => Nx * Ny;
}

/// <summary>Lid-driven cavity case for <c>icoFoam</c> (laminar, incompressible, kinematic pressure).</summary>
/// <param name="Mesh">Mesh (side length in metres when ConvertToMeters = 1).</param>
/// <param name="LidVelocityMs">Lid velocity, m/s.</param>
/// <param name="KinematicViscosityM2s">Kinematic viscosity ν, m²/s.</param>
/// <param name="EndTimeS">End time, s.</param>
/// <param name="DeltaTS">Time step, s.</param>
/// <param name="WriteInterval">Write every N time steps.</param>
/// <param name="InitialVelocity">Optional cell-centred initial velocity (m/s, row-major j·Nx + i).</param>
/// <param name="InitialPressure">Optional cell-centred initial kinematic pressure (m²/s²).</param>
public sealed record CavityCaseSetup(OpenFoamMesh2D Mesh, double LidVelocityMs, double KinematicViscosityM2s, double EndTimeS, double DeltaTS,
    int WriteInterval = 20, VectorField2D? InitialVelocity = null, Field2D? InitialPressure = null)
{
    /// <summary>Reynolds number U·L/ν.</summary>
    public double Reynolds => LidVelocityMs * Mesh.LengthX * Mesh.ConvertToMeters / KinematicViscosityM2s;
}

/// <summary>
/// 2D single-phase Darcy pressure case for <c>laplacianFoam</c>: the field <c>T</c> holds pressure (Pa) and the steady state of
/// ∂p/∂t = D∇²p is the Laplace solution with fixed-pressure / no-flow sides. laplacianFoam uses a uniform coefficient, so the
/// permeability is written separately (<c>0/K</c>, m²) for post-processing or custom solvers.
/// </summary>
/// <param name="Mesh">Mesh (metres).</param>
/// <param name="PermeabilityMd">Cell permeability, mD (row-major, Nx·Ny) or a single value.</param>
/// <param name="ViscosityCP">Fluid viscosity, cP (used for the mobility reported in transportProperties comments).</param>
/// <param name="LeftPressureKPa">Fixed pressure on x = 0 (null = no-flow).</param>
/// <param name="RightPressureKPa">Fixed pressure on x = Lx.</param>
/// <param name="BottomPressureKPa">Fixed pressure on y = 0.</param>
/// <param name="TopPressureKPa">Fixed pressure on y = Ly.</param>
/// <param name="InitialPressureKPa">Optional initial pressure per cell (e.g. an OilGas.CFD solution).</param>
public sealed record DarcyCaseSetup(OpenFoamMesh2D Mesh, double[] PermeabilityMd, double ViscosityCP = 1.0, double? LeftPressureKPa = null,
    double? RightPressureKPa = null, double? BottomPressureKPa = null, double? TopPressureKPa = null, double[]? InitialPressureKPa = null);

/// <summary>
/// Writes ready-to-run OpenFOAM case folders (<c>system/</c>, <c>constant/</c>, <c>0/</c> and an <c>Allrun</c> script) from OilGas.CFD
/// setups. Dictionaries follow the OpenFOAM (ESI v2xxx and Foundation ≤ v10) tutorial layout; both <c>transportProperties</c> and
/// <c>physicalProperties</c> are written for compatibility.
/// </summary>
public static class OpenFoamCaseWriter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const double MdToM2 = 9.869233e-16;

    /// <summary>Cavity setup from an OilGas <see cref="NavierStokes2D"/> solver: ν = U·L/Re, Co ≈ 0.5 time step, 5 lid flow-through times.</summary>
    /// <param name="ns">Solver (lid-driven cavity case).</param>
    /// <param name="lengthM">Physical side length, m.</param>
    /// <param name="lidVelocityMs">Physical lid velocity, m/s.</param>
    /// <param name="includeSolution">Write the current OilGas solution as initial U and p (scaled to physical units).</param>
    public static CavityCaseSetup CavityFromSolver(NavierStokes2D ns, double lengthM = 0.1, double lidVelocityMs = 1.0, bool includeSolution = false)
    {
        if (ns.Case != FlowCase.LidDrivenCavity) throw new ArgumentException("Solver is not a lid-driven cavity.", nameof(ns));
        double scale = lengthM / ns.LengthX;
        var mesh = new OpenFoamMesh2D(ns.Nx, ns.Ny, ns.LengthX * scale, ns.LengthY * scale, 0.1 * lengthM);
        double uRef = lidVelocityMs;
        double nu = uRef * lengthM / ns.Reynolds;
        double dx = Math.Min(mesh.LengthX / ns.Nx, mesh.LengthY / ns.Ny);
        double dt = RoundDown(0.5 * dx / uRef);
        double end = 5 * lengthM / uRef;
        int steps = (int)Math.Ceiling(end / dt);
        VectorField2D? u = null; Field2D? p = null;
        if (includeSolution)
        {
            var v = ns.Velocity();
            double lidScale = uRef / ns.LidVelocity;
            u = v with { U = v.U.Select(x => x * lidScale).ToArray(), V = v.V.Select(x => x * lidScale).ToArray() };
            var pr = ns.Pressure();
            p = pr with { Values = pr.Values.Select(x => x * lidScale * lidScale).ToArray() };
        }
        return new CavityCaseSetup(mesh, uRef, nu, dt * steps, dt, Math.Max(1, steps / 10), u, p);
    }

    /// <summary>Darcy setup from an OilGas <see cref="DarcyFlow2D"/> model (its permeability must be supplied, it is not exposed by the model).</summary>
    public static DarcyCaseSetup DarcyFromModel(DarcyFlow2D model, double[] permeabilityMd, DarcySolution? solution = null) =>
        new(new OpenFoamMesh2D(model.Nx, model.Ny, model.Nx * model.Dx, model.Ny * model.Dy, model.ThicknessM), permeabilityMd, model.ViscosityCP,
            model.LeftPressureKPa, model.RightPressureKPa, model.BottomPressureKPa, model.TopPressureKPa, solution?.PressureKPa);

    /// <summary>Write an icoFoam lid-driven cavity case; returns the relative paths written.</summary>
    public static IReadOnlyList<string> WriteLidDrivenCavity(string caseDir, CavityCaseSetup s)
    {
        var w = new CaseFiles(caseDir);
        var m = s.Mesh;
        w.Write("system/blockMeshDict", BlockMeshDict(m, [
            ("movingWall", "wall", ["(3 7 6 2)"]),
            ("fixedWalls", "wall", ["(0 4 7 3)", "(2 6 5 1)", "(1 5 4 0)"]),
            ("frontAndBack", "empty", ["(0 3 2 1)", "(4 5 6 7)"]),
        ]));
        w.Write("system/controlDict", ControlDict("icoFoam", s.EndTimeS, s.DeltaTS, s.WriteInterval));
        w.Write("system/fvSchemes", Dict("fvSchemes", """
            ddtSchemes
            {
                default         Euler;
            }

            gradSchemes
            {
                default         Gauss linear;
                grad(p)         Gauss linear;
            }

            divSchemes
            {
                default         none;
                div(phi,U)      Gauss linear;
            }

            laplacianSchemes
            {
                default         Gauss linear orthogonal;
            }

            interpolationSchemes
            {
                default         linear;
            }

            snGradSchemes
            {
                default         orthogonal;
            }
            """));
        w.Write("system/fvSolution", Dict("fvSolution", """
            solvers
            {
                p
                {
                    solver          PCG;
                    preconditioner  DIC;
                    tolerance       1e-06;
                    relTol          0.05;
                }

                pFinal
                {
                    $p;
                    relTol          0;
                }

                U
                {
                    solver          smoothSolver;
                    smoother        symGaussSeidel;
                    tolerance       1e-05;
                    relTol          0;
                }
            }

            PISO
            {
                nCorrectors     2;
                nNonOrthogonalCorrectors 0;
                pRefCell        0;
                pRefValue       0;
            }
            """));
        string nu = $"nu              [0 2 -1 0 0 0 0] {N(s.KinematicViscosityM2s)};\n";
        w.Write("constant/transportProperties", Dict("transportProperties", $"// Re = U L / nu = {N(s.Reynolds)}\ntransportModel  Newtonian;\n\n{nu}", "constant"));
        w.Write("constant/physicalProperties", Dict("physicalProperties", $"viscosityModel  constant;\n\n{nu}", "constant"));

        string uInternal = s.InitialVelocity is { } iv && iv.U.Length == m.CellCount
            ? NonUniformVectors(iv.U, iv.V)
            : "uniform (0 0 0)";
        w.Write("0/U", Field("volVectorField", "U", "[0 1 -1 0 0 0 0]", uInternal, $$"""
            movingWall
            {
                type            fixedValue;
                value           uniform ({{N(s.LidVelocityMs)}} 0 0);
            }

            fixedWalls
            {
                type            noSlip;
            }

            frontAndBack
            {
                type            empty;
            }
            """));
        string pInternal = s.InitialPressure is { } ip && ip.Values.Length == m.CellCount ? NonUniformScalars(ip.Values) : "uniform 0";
        w.Write("0/p", Field("volScalarField", "p", "[0 2 -2 0 0 0 0]", pInternal, """
            movingWall
            {
                type            zeroGradient;
            }

            fixedWalls
            {
                type            zeroGradient;
            }

            frontAndBack
            {
                type            empty;
            }
            """));
        w.Write("Allrun", "#!/bin/sh\n# Generated by OilGas.Net\ncd \"${0%/*}\" || exit 1\nblockMesh > log.blockMesh 2>&1 && icoFoam > log.icoFoam 2>&1\n");
        w.Write($"{Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(caseDir)))}.foam", "");
        return w.Written;
    }

    /// <summary>Write a laplacianFoam Darcy pressure case; returns the relative paths written.</summary>
    public static IReadOnlyList<string> WriteDarcyLaplacian(string caseDir, DarcyCaseSetup s)
    {
        var m = s.Mesh;
        int n = m.CellCount;
        var k = s.PermeabilityMd.Length == n ? s.PermeabilityMd : s.PermeabilityMd.Length == 1 ? Enumerable.Repeat(s.PermeabilityMd[0], n).ToArray()
            : throw new ArgumentException($"Expected 1 or {n} permeability values.", nameof(s));
        var sides = new (string Name, string Face, double? PKPa)[]
        {
            ("left", "(0 4 7 3)", s.LeftPressureKPa), ("right", "(2 6 5 1)", s.RightPressureKPa),
            ("bottom", "(1 5 4 0)", s.BottomPressureKPa), ("top", "(3 7 6 2)", s.TopPressureKPa),
        };
        if (sides.All(x => x.PKPa is null)) throw new ArgumentException("At least one side needs a fixed pressure for a well-posed Laplace problem.", nameof(s));

        var w = new CaseFiles(caseDir);
        var patches = sides.Select(x => (x.Name, x.PKPa is null ? "wall" : "patch", new[] { x.Face })).ToList();
        patches.Add(("frontAndBack", "empty", ["(0 3 2 1)", "(4 5 6 7)"]));
        w.Write("system/blockMeshDict", BlockMeshDict(m, patches));

        // the steady state does not depend on D; pick D = 1 m²/s and run several diffusion times L²/D
        double l = Math.Max(m.LengthX, m.LengthY) * m.ConvertToMeters;
        double end = RoundUp(2 * l * l), dt = end / 200;
        w.Write("system/controlDict", ControlDict("laplacianFoam", end, dt, 50));
        w.Write("system/fvSchemes", Dict("fvSchemes", """
            ddtSchemes
            {
                default         Euler;
            }

            gradSchemes
            {
                default         Gauss linear;
            }

            divSchemes
            {
                default         none;
            }

            laplacianSchemes
            {
                default         Gauss linear corrected;
            }

            interpolationSchemes
            {
                default         linear;
            }

            snGradSchemes
            {
                default         corrected;
            }
            """));
        w.Write("system/fvSolution", Dict("fvSolution", """
            solvers
            {
                T
                {
                    solver          PCG;
                    preconditioner  DIC;
                    tolerance       1e-10;
                    relTol          0;
                }
            }

            SIMPLE
            {
                nNonOrthogonalCorrectors 0;
            }
            """));
        double kMean = n / k.Sum(x => 1 / Math.Max(x, 1e-12)); // harmonic mean, mD
        string dtText = $"// Darcy pressure diffusion: T = p [Pa]; steady state is independent of DT.\n" +
                        $"// Harmonic-mean permeability {N(kMean)} mD, mobility k/mu = {N(kMean * MdToM2 / (s.ViscosityCP * 1e-3))} m2/(Pa s).\n" +
                        "DT              [0 2 -1 0 0 0 0] 1;\n";
        w.Write("constant/transportProperties", Dict("transportProperties", dtText, "constant"));
        w.Write("constant/physicalProperties", Dict("physicalProperties", dtText, "constant"));

        var bc = new StringBuilder();
        foreach (var (name, _, p) in sides)
        {
            bc.Append(name).Append("\n{\n");
            if (p is { } kpa) bc.Append($"    type            fixedValue;\n    value           uniform {N(kpa * 1000)};\n");
            else bc.Append("    type            zeroGradient;\n");
            bc.Append("}\n\n");
        }
        bc.Append("frontAndBack\n{\n    type            empty;\n}\n");
        double pInit = sides.Where(x => x.PKPa is not null).Average(x => x.PKPa!.Value) * 1000;
        string internalT = s.InitialPressureKPa is { } ip && ip.Length == n ? NonUniformScalars(ip.Select(x => x * 1000).ToArray()) : $"uniform {N(pInit)}";
        w.Write("0/T", Field("volScalarField", "T", "[1 -1 -2 0 0 0 0]", internalT, bc.ToString()));

        var kbc = new StringBuilder();
        foreach (var (name, _, _) in sides) kbc.Append(name).Append("\n{\n    type            zeroGradient;\n}\n\n");
        kbc.Append("frontAndBack\n{\n    type            empty;\n}\n");
        w.Write("0/K", Field("volScalarField", "K", "[0 2 0 0 0 0 0]", NonUniformScalars(k.Select(x => x * MdToM2).ToArray()), kbc.ToString()));
        w.Write("Allrun", "#!/bin/sh\n# Generated by OilGas.Net\ncd \"${0%/*}\" || exit 1\nblockMesh > log.blockMesh 2>&1 && laplacianFoam > log.laplacianFoam 2>&1\n");
        w.Write($"{Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(caseDir)))}.foam", "");
        return w.Written;
    }

    /// <summary>blockMeshDict text for a single 2D block with named patches (faces use the standard hex vertex numbering).</summary>
    public static string BlockMeshDict(OpenFoamMesh2D m, IEnumerable<(string Name, string Type, string[] Faces)> patches)
    {
        var sb = new StringBuilder();
        sb.Append($"convertToMeters {N(m.ConvertToMeters)};\n\n");
        sb.Append("vertices\n(\n");
        foreach (var z in new[] { 0.0, m.Thickness })
        {
            sb.Append($"    (0 0 {N(z)})\n    ({N(m.LengthX)} 0 {N(z)})\n    ({N(m.LengthX)} {N(m.LengthY)} {N(z)})\n    (0 {N(m.LengthY)} {N(z)})\n");
        }
        sb.Append(");\n\nblocks\n(\n");
        sb.Append($"    hex (0 1 2 3 4 5 6 7) ({m.Nx} {m.Ny} 1) simpleGrading (1 1 1)\n);\n\nedges\n(\n);\n\nboundary\n(\n");
        foreach (var (name, type, faces) in patches)
        {
            sb.Append($"    {name}\n    {{\n        type {type};\n        faces\n        (\n");
            foreach (var f in faces) sb.Append($"            {f}\n");
            sb.Append("        );\n    }\n");
        }
        sb.Append(");\n\nmergePatchPairs\n(\n);\n");
        return Dict("blockMeshDict", sb.ToString());
    }

    private static string ControlDict(string app, double end, double dt, int writeInterval) => Dict("controlDict", $"""
        application     {app};

        startFrom       startTime;

        startTime       0;

        stopAt          endTime;

        endTime         {N(end)};

        deltaT          {N(dt)};

        writeControl    timeStep;

        writeInterval   {writeInterval};

        purgeWrite      0;

        writeFormat     ascii;

        writePrecision  6;

        writeCompression off;

        timeFormat      general;

        timePrecision   6;

        runTimeModifiable true;
        """);

    private static string Header(string cls, string obj, string? location = null) =>
        "/*--------------------------------*- C++ -*----------------------------------*\\\n" +
        "  =========                 |\n" +
        "  \\\\      /  F ield         | Generated by OilGas.Net (Gravicode Studios)\n" +
        "   \\\\    /   O peration     |\n" +
        "    \\\\  /    A nd           |\n" +
        "     \\\\/     M anipulation  |\n" +
        "\\*---------------------------------------------------------------------------*/\n" +
        "FoamFile\n{\n    version     2.0;\n    format      ascii;\n" +
        $"    class       {cls};\n" + (location is null ? "" : $"    location    \"{location}\";\n") +
        $"    object      {obj};\n}}\n" +
        "// * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * //\n\n";

    private const string Footer = "\n\n// ************************************************************************* //\n";

    private static string Dict(string obj, string body, string location = "system") => Header("dictionary", obj, location) + body.TrimEnd() + Footer;

    private static string Field(string cls, string obj, string dims, string internalField, string boundary) =>
        Header(cls, obj, "0") + $"dimensions      {dims};\n\ninternalField   {internalField};\n\nboundaryField\n{{\n" +
        Indent(boundary.TrimEnd()) + "\n}" + Footer;

    private static string Indent(string s) => string.Join("\n", s.Split('\n').Select(l => l.Length == 0 ? l : "    " + l.TrimEnd('\r')));

    private static string NonUniformScalars(double[] v)
    {
        var sb = new StringBuilder($"nonuniform List<scalar> \n{v.Length}\n(\n");
        foreach (var x in v) sb.Append(N(x)).Append('\n');
        return sb.Append(')').ToString();
    }

    private static string NonUniformVectors(double[] u, double[] v)
    {
        var sb = new StringBuilder($"nonuniform List<vector> \n{u.Length}\n(\n");
        for (int i = 0; i < u.Length; i++) sb.Append('(').Append(N(u[i])).Append(' ').Append(N(v[i])).Append(" 0)\n");
        return sb.Append(')').ToString();
    }

    private static string N(double v) => v.ToString("G10", Inv);

    private static double RoundDown(double v) { double p = Math.Pow(10, Math.Floor(Math.Log10(v))); return Math.Floor(v / p) * p; }

    private static double RoundUp(double v) { double p = Math.Pow(10, Math.Floor(Math.Log10(v))); return Math.Ceiling(v / p) * p; }

    private sealed class CaseFiles(string root)
    {
        public List<string> Written { get; } = [];

        public void Write(string rel, string content)
        {
            string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content.Replace("\r\n", "\n"), new UTF8Encoding(false));
            Written.Add(rel);
        }
    }
}
