using OilGas.Numerics;

namespace OilGas.Reservoir.Simulation;

/// <summary>Block-centred Cartesian grid with natural ordering (i fastest, then j, then k downward).</summary>
public sealed class CartesianGrid
{
    /// <summary>Create a grid with per-column/row/layer cell sizes (ft) and top depth of layer 0 (ft).</summary>
    public CartesianGrid(double[] dxFt, double[] dyFt, double[] dzFt, double topDepthFt)
    {
        Dx = dxFt; Dy = dyFt; Dz = dzFt;
        Nx = dxFt.Length; Ny = dyFt.Length; Nz = dzFt.Length;
        TopDepthFt = topDepthFt;
        CellCount = Nx * Ny * Nz;
        Depth = new double[CellCount];
        double z = topDepthFt;
        for (int k = 0; k < Nz; k++)
        {
            double zc = z + Dz[k] / 2;
            for (int j = 0; j < Ny; j++)
            for (int i = 0; i < Nx; i++) Depth[Index(i, j, k)] = zc;
            z += Dz[k];
        }
    }

    /// <summary>Uniform grid.</summary>
    public static CartesianGrid Uniform(int nx, int ny, int nz, double dxFt, double dyFt, double dzFt, double topDepthFt = 5000)
    {
        static double[] F(int n, double v) { var a = new double[n]; Array.Fill(a, v); return a; }
        return new CartesianGrid(F(nx, dxFt), F(ny, dyFt), F(nz, dzFt), topDepthFt);
    }

    /// <summary>Cells in x.</summary>
    public int Nx { get; }
    /// <summary>Cells in y.</summary>
    public int Ny { get; }
    /// <summary>Cells in z (layers).</summary>
    public int Nz { get; }
    /// <summary>Total cell count.</summary>
    public int CellCount { get; }
    /// <summary>Cell sizes in x, ft.</summary>
    public double[] Dx { get; }
    /// <summary>Cell sizes in y, ft.</summary>
    public double[] Dy { get; }
    /// <summary>Layer thicknesses, ft.</summary>
    public double[] Dz { get; }
    /// <summary>Top depth of the first layer, ft.</summary>
    public double TopDepthFt { get; }
    /// <summary>Cell-centre depth, ft (positive downward).</summary>
    public double[] Depth { get; }

    /// <summary>Linear cell index.</summary>
    public int Index(int i, int j, int k) => i + j * Nx + k * Nx * Ny;

    /// <summary>(i, j, k) from a linear index.</summary>
    public (int I, int J, int K) Ijk(int c) => (c % Nx, c / Nx % Ny, c / (Nx * Ny));

    /// <summary>Bulk volume of a cell, ft³.</summary>
    public double BulkVolume(int c) { var (i, j, k) = Ijk(c); return Dx[i] * Dy[j] * Dz[k]; }
}

/// <summary>Rock properties per cell: porosity, directional permeability (mD) and pore compressibility.</summary>
public sealed class RockProperties
{
    /// <summary>Create rock properties with per-cell arrays.</summary>
    public RockProperties(double[] porosity, double[] kxMd, double[] kyMd, double[] kzMd, double compressibilityPerPsi = 4e-6, double referencePressurePsi = 3000)
    {
        Porosity = porosity; Kx = kxMd; Ky = kyMd; Kz = kzMd;
        CompressibilityPerPsi = compressibilityPerPsi; ReferencePressurePsi = referencePressurePsi;
    }

    /// <summary>Homogeneous rock (kz = kv/kh · kx).</summary>
    public static RockProperties Uniform(CartesianGrid grid, double porosity, double kxMd, double kvKhRatio = 0.1, double compressibilityPerPsi = 4e-6, double referencePressurePsi = 3000)
    {
        int n = grid.CellCount;
        static double[] F(int n, double v) { var a = new double[n]; Array.Fill(a, v); return a; }
        return new RockProperties(F(n, porosity), F(n, kxMd), F(n, kxMd), F(n, kxMd * kvKhRatio), compressibilityPerPsi, referencePressurePsi);
    }

    /// <summary>Porosity per cell.</summary>
    public double[] Porosity { get; }
    /// <summary>x-permeability per cell, mD.</summary>
    public double[] Kx { get; }
    /// <summary>y-permeability per cell, mD.</summary>
    public double[] Ky { get; }
    /// <summary>z-permeability per cell, mD.</summary>
    public double[] Kz { get; }
    /// <summary>Pore compressibility, 1/psi.</summary>
    public double CompressibilityPerPsi { get; }
    /// <summary>Reference pressure for porosity, psi.</summary>
    public double ReferencePressurePsi { get; }

    /// <summary>Copy with permeability multiplied (history matching helper).</summary>
    public RockProperties WithPermeabilityMultiplier(double mult)
    {
        static double[] M(double[] a, double m) { var r = new double[a.Length]; for (int i = 0; i < a.Length; i++) r[i] = a[i] * m; return r; }
        return new RockProperties(Porosity, M(Kx, mult), M(Ky, mult), M(Kz, mult), CompressibilityPerPsi, ReferencePressurePsi);
    }
}

/// <summary>
/// Dead-oil / water PVT: tabulated Bo(p) and μo(p) with linear interpolation; water with constant compressibility.
/// Stock-tank densities in lbm/ft³.
/// </summary>
public sealed class BlackOilPvt
{
    /// <summary>Create from oil tables and water properties.</summary>
    public BlackOilPvt(double[] pressurePsi, double[] bo, double[] muOCp, double bwRef = 1.01, double waterCompressibilityPerPsi = 3e-6,
        double muWCp = 0.5, double waterRefPressurePsi = 3000, double oilDensityLbmFt3 = 53.0, double waterDensityLbmFt3 = 64.0)
    {
        P = pressurePsi; Bo = bo; MuO = muOCp;
        BwRef = bwRef; Cw = waterCompressibilityPerPsi; MuW = muWCp; WaterRefPressure = waterRefPressurePsi;
        OilDensitySc = oilDensityLbmFt3; WaterDensitySc = waterDensityLbmFt3;
    }

    /// <summary>Simple slightly-compressible oil: Bo = Bo_ref·exp(−co·(p − pref)), constant viscosity.</summary>
    public static BlackOilPvt SlightlyCompressible(double boRef = 1.2, double oilCompressibilityPerPsi = 1e-5, double muOCp = 2.0,
        double refPressurePsi = 3000, double muWCp = 0.5)
    {
        var p = new double[] { 14.7, 1000, 2000, 3000, 4000, 5000, 6000, 8000 };
        var bo = new double[p.Length]; var mu = new double[p.Length];
        for (int i = 0; i < p.Length; i++) { bo[i] = boRef * Math.Exp(-oilCompressibilityPerPsi * (p[i] - refPressurePsi)); mu[i] = muOCp; }
        return new BlackOilPvt(p, bo, mu, 1.01, 3e-6, muWCp, refPressurePsi);
    }

    /// <summary>Table pressures, psi.</summary>
    public double[] P { get; }
    /// <summary>Oil FVF table, rb/STB.</summary>
    public double[] Bo { get; }
    /// <summary>Oil viscosity table, cP.</summary>
    public double[] MuO { get; }
    /// <summary>Water FVF at reference pressure.</summary>
    public double BwRef { get; }
    /// <summary>Water compressibility, 1/psi.</summary>
    public double Cw { get; }
    /// <summary>Water viscosity, cP.</summary>
    public double MuW { get; }
    /// <summary>Reference pressure for water properties, psi.</summary>
    public double WaterRefPressure { get; }
    /// <summary>Stock-tank oil density, lbm/ft³.</summary>
    public double OilDensitySc { get; }
    /// <summary>Stock-tank water density, lbm/ft³.</summary>
    public double WaterDensitySc { get; }

    /// <summary>Oil FVF at pressure.</summary>
    public double OilFvf(double p) => Interp.Linear(P, Bo, p);
    /// <summary>Oil viscosity at pressure.</summary>
    public double OilViscosity(double p) => Interp.Linear(P, MuO, p);
    /// <summary>Oil compressibility co = −(1/Bo)·dBo/dp.</summary>
    public double OilCompressibility(double p) { double h = 1.0; return -(OilFvf(p + h) - OilFvf(p - h)) / (2 * h * OilFvf(p)); }
    /// <summary>Water FVF: Bw = Bw_ref·exp(−cw·(p − pref)).</summary>
    public double WaterFvf(double p) => BwRef * Math.Exp(-Cw * (p - WaterRefPressure));
    /// <summary>Oil gradient at reservoir conditions, psi/ft.</summary>
    public double OilGradient(double p) => OilDensitySc / OilFvf(p) / 144.0;
    /// <summary>Water gradient at reservoir conditions, psi/ft.</summary>
    public double WaterGradient(double p) => WaterDensitySc / WaterFvf(p) / 144.0;
}

/// <summary>Well type.</summary>
public enum SimWellType
{
    /// <summary>Producer.</summary>
    Producer,
    /// <summary>Water injector.</summary>
    WaterInjector,
}

/// <summary>Well control mode.</summary>
public enum SimWellControl
{
    /// <summary>Surface rate control (liquid STB/d for producers, water STB/d for injectors) with BHP limit.</summary>
    Rate,
    /// <summary>Bottom-hole pressure control.</summary>
    Bhp,
}

/// <summary>A vertical well completed in layers KTop..KBottom of column (I, J).</summary>
/// <param name="Name">Well name.</param>
/// <param name="Type">Producer or water injector.</param>
/// <param name="I">Column index i (0-based).</param>
/// <param name="J">Row index j (0-based).</param>
/// <param name="KTop">Top completed layer.</param>
/// <param name="KBottom">Bottom completed layer.</param>
/// <param name="Control">Control mode.</param>
/// <param name="TargetRateStbPerDay">Target surface rate (liquid for producers, water for injectors).</param>
/// <param name="BhpPsi">BHP target (BHP control) or limit (min for producers, max for injectors).</param>
/// <param name="WellboreRadiusFt">Wellbore radius.</param>
/// <param name="Skin">Skin factor.</param>
public sealed record SimWell(string Name, SimWellType Type, int I, int J, int KTop, int KBottom, SimWellControl Control,
    double TargetRateStbPerDay, double BhpPsi, double WellboreRadiusFt = 0.25, double Skin = 0);

/// <summary>Linearized inflow of a well (surface units): q ≈ ProductivityIndex·(AverageBlockPressurePsia − p_wf).</summary>
public readonly record struct WellInflow(string WellName, double ProductivityIndex, double AverageBlockPressurePsia, double WaterCut,
    double BhpPsia, double OilRateStbPerDay, double WaterRateStbPerDay, SimWellControl ActiveControl)
{
    /// <summary>Liquid rate (STB/d) at a given flowing bottom-hole pressure.</summary>
    public double LiquidRateAt(double pwfPsia) => Math.Max(0, ProductivityIndex * (AverageBlockPressurePsia - pwfPsia));
}

/// <summary>Simulation numerical options.</summary>
public sealed record SimulationOptions(double InitialDtDays = 1, double MaxDtDays = 30, double MinDtDays = 1e-4, double MaxSaturationChange = 0.05,
    double MaxPressureChangePsi = 500, double SolverTolerance = 1e-9, int MaxSolverIterations = 5000);

/// <summary>Per-well rates at a time step (surface units).</summary>
public readonly record struct WellReport(string Name, double OilRateStbPerDay, double WaterRateStbPerDay, double WaterCut, double InjectionRateStbPerDay,
    double CumulativeOilStb, double CumulativeWaterStb, double CumulativeInjectionStb, double BhpPsi, SimWellControl ActiveControl);

/// <summary>Time-step output: pressure and saturation arrays, well and field rates.</summary>
public sealed record TimeStepReport(int Step, double TimeDays, double DtDays, double[] PressurePsi, double[] WaterSaturation, WellReport[] Wells,
    int SolverIterations, double FieldOilRateStbPerDay, double FieldWaterRateStbPerDay, double FieldWaterCut, double FieldCumulativeOilStb,
    double FieldCumulativeWaterStb, double AveragePressurePsi);
