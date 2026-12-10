using OilGas.CFD;
using OilGas.Interop.Formats.OpenFoam;
using Xunit;

namespace OilGas.Interop.Tests;

public class OpenFoamTests
{
    [Fact]
    public void LidDrivenCavity_WritesIcoFoamCase()
    {
        var ns = NavierStokes2D.LidDrivenCavity(8, 10);
        ns.Run(0.5);
        var setup = OpenFoamCaseWriter.CavityFromSolver(ns, lengthM: 0.1, lidVelocityMs: 1, includeSolution: true);
        Assert.Equal(0.01, setup.KinematicViscosityM2s, 12);
        Assert.Equal(10, setup.Reynolds, 9);
        var dir = Directory.CreateTempSubdirectory("oilgas-foam-cavity-");
        try
        {
            var files = OpenFoamCaseWriter.WriteLidDrivenCavity(dir.FullName, setup);
            foreach (var f in new[] { "system/blockMeshDict", "system/controlDict", "system/fvSchemes", "system/fvSolution",
                                      "constant/transportProperties", "0/U", "0/p", "Allrun" })
            {
                Assert.Contains(f, files);
                Assert.True(File.Exists(Path.Combine(dir.FullName, f)), f);
            }
            string Read(string f) => File.ReadAllText(Path.Combine(dir.FullName, f));
            Assert.Contains("application     icoFoam;", Read("system/controlDict"));
            var bm = Read("system/blockMeshDict");
            Assert.Contains("hex (0 1 2 3 4 5 6 7) (8 8 1)", bm);
            Assert.Contains("movingWall", bm); Assert.Contains("empty", bm);
            Assert.Contains("(0.1 0.1 0)", bm);
            Assert.Contains("nu              [0 2 -1 0 0 0 0] 0.01;", Read("constant/transportProperties"));
            var u = Read("0/U");
            Assert.Contains("nonuniform List<vector>", u);
            Assert.Contains("\n64\n(", u);
            Assert.Contains("uniform (1 0 0)", u);
            Assert.Contains("PISO", Read("system/fvSolution"));
            Assert.Contains("FoamFile", Read("0/p"));
            Assert.DoesNotContain("\r", Read("0/p"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void DarcyModel_WritesLaplacianFoamCase()
    {
        int nx = 6, ny = 4;
        var k = Enumerable.Range(0, nx * ny).Select(i => 100.0 + 10 * i).ToArray();
        var model = new DarcyFlow2D(nx, ny, 300, 200, k, 2.0) { LeftPressureKPa = 20000, RightPressureKPa = 15000 };
        var sol = model.Solve();
        var setup = OpenFoamCaseWriter.DarcyFromModel(model, k, sol);
        var dir = Directory.CreateTempSubdirectory("oilgas-foam-darcy-");
        try
        {
            var files = OpenFoamCaseWriter.WriteDarcyLaplacian(dir.FullName, setup);
            Assert.Contains("0/T", files); Assert.Contains("0/K", files);
            string Read(string f) => File.ReadAllText(Path.Combine(dir.FullName, f));
            Assert.Contains("application     laplacianFoam;", Read("system/controlDict"));
            var t = Read("0/T");
            Assert.Contains("uniform 20000000;", t);
            Assert.Contains("uniform 15000000;", t);
            Assert.Contains("zeroGradient", t);               // top/bottom no-flow
            Assert.Contains("nonuniform List<scalar>", t);    // initial pressure from the OilGas solution
            var kf = Read("0/K");
            Assert.Contains($"\n{nx * ny}\n(", kf);
            var bm = Read("system/blockMeshDict");
            Assert.Contains("(6 4 1)", bm);
            Assert.Contains("type patch;", bm); Assert.Contains("type wall;", bm);
            Assert.Contains("DT              [0 2 -1 0 0 0 0] 1;", Read("constant/transportProperties"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void DarcyCase_WithoutFixedPressure_IsRejected()
    {
        var setup = new DarcyCaseSetup(new OpenFoamMesh2D(2, 2, 1, 1), [100]);
        Assert.Throws<ArgumentException>(() => OpenFoamCaseWriter.WriteDarcyLaplacian(Path.GetTempPath(), setup));
    }
}
