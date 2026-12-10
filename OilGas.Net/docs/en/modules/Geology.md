# OilGas.Geology

## Overview

`OilGas.Geology` (namespace `OilGas.Geology`) builds structural and property models: 2D surfaces (`SurfaceGrid`), structured 3D geocellular grids (`GeoGrid3D`), deterministic interpolation (IDW, ordinary kriging), variogram analysis, stochastic simulation (SGS, SIS), structural operations, volumetrics and Eclipse GRDECL export. Depth is positive downward (TVDSS) throughout, and grids store values in contiguous `double[]` arrays in Eclipse natural order (i fastest, then j, then k).

## Features

- **Surfaces** — regular grids with bilinear sampling, statistics, gradients/dip and arithmetic.
- **3D grid** — `GeoGrid3D` with layer-boundary depths per column, active cells, named properties, cell volume and centre; built from horizons with **proportional**, **follow-top** (erosional truncation) or **follow-base** (onlap) layering and multi-zone zonation (`ZONE` property).
- **Interpolation** — IDW and **ordinary kriging** (moving neighbourhood, kriging variance, leave-one-out cross-validation) with a bucket spatial index for k-nearest-neighbour search.
- **Variograms** — spherical, exponential and Gaussian models with nugget, geometric (azimuth/ratio) and vertical anisotropy; experimental (omnidirectional or directional) variogram; weighted least-squares fitting (Cressie weights) and best-model selection.
- **Simulation** — **Sequential Gaussian Simulation** (normal-score transform, simple kriging, random path) and **Sequential Indicator Simulation** for facies, on scattered targets, 2D maps or 3D grids.
- **Structural modelling** — surfaces from scattered points, isochore and isopach (dip-corrected), conformable/proportional surfaces, fault throw with an elliptical displacement profile and drag decay, erosional truncation, well-tie residual correction.
- **Volumetrics** — GRV above a contact from surfaces or grids (partial cells pro-rated), NRV, PV, HCPV, STOIIP/GIIP (m³ and bbl).
- **GRDECL** export (SPECGRID, COORD, ZCORN, ACTNUM, properties with N*value compression) and a lightweight keyword reader.

## Quick start

```csharp
using OilGas.Geology;

// Well tops (X, Y, depth TVDSS m)
var tops = new List<DataPoint>
{
    new(1000, 1000, 2010), new(4000, 1200, 2045), new(2500, 2500, 1890),
    new(1200, 4000, 2030), new(3800, 3900, 2060), new(2600, 1500, 1950), new(1800, 3000, 1940),
};
var spec = GridSpec.Covering(tops, spacing: 100, margin: 500);

// Variogram analysis + ordinary kriging
var ev = ExperimentalVariogram.Compute(tops, lagSize: 600, lagCount: 6);
VariogramModel model = ev.Lag.Length >= 3 ? ev.Fit(VariogramType.Spherical)
                                          : new VariogramModel(VariogramType.Spherical, 0, 3000, 3000);
var (topSurface, krigVariance) = new OrdinaryKriging(tops, model).ToSurface(spec, "Top Reservoir");

// Structural modelling: base by isochore, fault offset, isochore map
SurfaceGrid baseSurface = StructuralModeling.Conformable(topSurface, 60, "Base Reservoir");
topSurface = StructuralModeling.ApplyFaultThrow(topSurface, new FaultLine(3000, 0, 3200, 5000), throwM: 25, downthrownSide: -1);
baseSurface = StructuralModeling.ApplyFaultThrow(baseSurface, new FaultLine(3000, 0, 3200, 5000), throwM: 25, downthrownSide: -1);
SurfaceGrid isochore = StructuralModeling.Isochore(topSurface, baseSurface);

// 3D grid, SGS porosity, volumetrics, GRDECL export
var grid = GeoGrid3D.FromSurfaces(topSurface, baseSurface, nz: 10, LayeringScheme.Proportional);
var poroData = tops.Select((p, i) => new DataPoint(p.X, p.Y, 0.18 + 0.01 * (i % 4), p.Value + 30)).ToList();
GeostatisticalSimulation.SequentialGaussian(grid, "PORO", poroData,
    new VariogramModel(VariogramType.Spherical, 0.05, 0.95, 2000, VerticalRatio: 0.02), seed: 42);
grid.AddProperty("NTG", fill: 0.8);
grid.AddProperty("SW", fill: 0.3);
VolumetricResult v = Volumetrics.FromGrid(grid, contactDepth: 2000, formationVolumeFactor: 1.25);
Console.WriteLine($"GRV {v.GrossRockVolume / 1e6:F1} Mm3, STOIIP {v.InPlaceSurfaceBarrels / 1e6:F1} MMbbl, isochore mean {isochore.Statistics().Mean:F1} m, var max {krigVariance.Statistics().Max:F0}");
GrdeclWriter.Write("model.grdecl", grid);
```

## Key API

| Type / member | Purpose |
|---|---|
| `DataPoint(X, Y, Value, Z)`, `GridSpec(Nx, Ny, OriginX, OriginY, Dx, Dy)`, `GridSpec.Covering(...)` | Inputs |
| `SurfaceGrid` | `this[i,j]`, `Sample(x,y)`, `Map`, `Subtract`, `Statistics`, `Gradient`, `DipDeg`, `Clone` |
| `GeoGrid3D(nx, ny, nz, originX, originY, dx, dy)`, `FromSurfaces(top, base, nz, LayeringScheme, cellThickness)`, `FromZones(horizons, layersPerZone, …)` | 3D grid |
| `GeoGrid3D.CellIndex / TopDepth / BottomDepth / Thickness / CellVolume / CellCenter / CellCenters / AddProperty / GetProperty / ExtractSurface` | Grid access |
| `VariogramModel(Type, Nugget, Sill, Range, AzimuthDeg, AnisotropyRatio, VerticalRatio)` | `Gamma`, `Covariance`, `ReducedDistance` |
| `ExperimentalVariogram.Compute(points, lagSize, lagCount, …)`, `Fit(type)`, `FitBest()` | Variography |
| `IdwInterpolator(data, power, maxNeighbors)`, `OrdinaryKriging(data, model, maxNeighbors)` | `Estimate(x,y,z)`, `ToSurface(spec)`, `OrdinaryKriging.CrossValidate` |
| `GeostatisticalSimulation.SequentialGaussian(...)`, `SequentialIndicator(...)`, `NormalScoreTransform` | Simulation |
| `StructuralModeling.SurfaceFromPoints / AutoVariogram / Isochore / Isopach / Conformable / Proportional / ApplyFaultThrow / TruncateBelow / TieToWells`, `FaultLine` | Structure |
| `Volumetrics.BulkRockVolumeAboveContact / FromSurfaces / FromGrid` → `VolumetricResult` | Volumetrics |
| `GrdeclWriter.Write / WriteToString / WriteKeyword`, `GrdeclReader.Parse` | Eclipse GRDECL |

**Simplifications:** ZCORN uses each column's own boundary depths (blocky "sugar-cube" corner-point geometry with vertical pillars); fault modelling offsets surfaces along vertical fault traces only; SGS and SIS use simple kriging without a secondary variable.

## References

- Matheron, G. (1963). Principles of geostatistics. *Economic Geology* 58.
- Isaaks, E.H. & Srivastava, R.M. (1989). *An Introduction to Applied Geostatistics*. Oxford University Press.
- Deutsch, C.V. & Journel, A.G. (1998). *GSLIB: Geostatistical Software Library and User's Guide*, 2nd ed. Oxford University Press.
- Cressie, N. (1985). Fitting variogram models by weighted least squares. *Mathematical Geology* 17(5).
- Shepard, D. (1968). A two-dimensional interpolation function for irregularly-spaced data. *Proc. ACM National Conference*.
- Schlumberger, *ECLIPSE Reference Manual* — GRID section keywords (SPECGRID, COORD, ZCORN, ACTNUM).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
