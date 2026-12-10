# OilGas.Geology

## Ringkasan

`OilGas.Geology` (namespace `OilGas.Geology`) membangun model struktur dan properti: permukaan 2D (`SurfaceGrid`), grid geoseluler 3D terstruktur (`GeoGrid3D`), interpolasi deterministik (IDW, ordinary kriging), analisis variogram, simulasi stokastik (SGS, SIS), operasi struktural, volumetrik, dan ekspor GRDECL Eclipse. Kedalaman selalu bernilai positif ke bawah (TVDSS), dan nilai grid disimpan dalam array `double[]` kontigu dengan urutan natural Eclipse (i tercepat, lalu j, lalu k).

## Fitur

- **Permukaan** — grid reguler dengan sampling bilinear, statistik, gradien/kemiringan (dip) dan operasi aritmetika.
- **Grid 3D** — `GeoGrid3D` dengan kedalaman batas lapisan per kolom, sel aktif, properti bernama, serta volume dan pusat sel; dibangun dari horizon dengan pelapisan **proporsional**, **follow-top** (pemancungan erosional) atau **follow-base** (onlap) dan zonasi multi-zona (properti `ZONE`).
- **Interpolasi** — IDW dan **ordinary kriging** (lingkungan bergerak, varians kriging, validasi silang leave-one-out) dengan indeks spasial berbasis bucket untuk pencarian k tetangga terdekat.
- **Variogram** — model sferis, eksponensial dan Gaussian dengan nugget, anisotropi geometris (azimut/rasio) dan vertikal; variogram eksperimental (omnidireksional atau berarah); fitting weighted least-squares (bobot Cressie) dan pemilihan model terbaik.
- **Simulasi** — **Sequential Gaussian Simulation** (transformasi normal-score, simple kriging, lintasan acak) dan **Sequential Indicator Simulation** untuk fasies, pada titik target sebarang, peta 2D, maupun grid 3D.
- **Pemodelan struktur** — permukaan dari titik tersebar, isochore dan isopach (terkoreksi dip), permukaan conformable/proporsional, throw sesar dengan profil perpindahan elips dan peluruhan drag, pemancungan erosional, koreksi residu terhadap well top.
- **Volumetrik** — GRV di atas kontak fluida dari permukaan maupun grid (sel parsial diperhitungkan proporsional), NRV, PV, HCPV, STOIIP/GIIP (m³ dan bbl).
- Ekspor **GRDECL** (SPECGRID, COORD, ZCORN, ACTNUM, properti dengan kompresi N*nilai) dan pembaca keyword sederhana.

## Mulai cepat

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

## API Utama

| Tipe / anggota | Kegunaan |
|---|---|
| `DataPoint(X, Y, Value, Z)`, `GridSpec(Nx, Ny, OriginX, OriginY, Dx, Dy)`, `GridSpec.Covering(...)` | Masukan |
| `SurfaceGrid` | `this[i,j]`, `Sample(x,y)`, `Map`, `Subtract`, `Statistics`, `Gradient`, `DipDeg`, `Clone` |
| `GeoGrid3D(nx, ny, nz, originX, originY, dx, dy)`, `FromSurfaces(top, base, nz, LayeringScheme, cellThickness)`, `FromZones(horizons, layersPerZone, …)` | Grid 3D |
| `GeoGrid3D.CellIndex / TopDepth / BottomDepth / Thickness / CellVolume / CellCenter / CellCenters / AddProperty / GetProperty / ExtractSurface` | Akses grid |
| `VariogramModel(Type, Nugget, Sill, Range, AzimuthDeg, AnisotropyRatio, VerticalRatio)` | `Gamma`, `Covariance`, `ReducedDistance` |
| `ExperimentalVariogram.Compute(points, lagSize, lagCount, …)`, `Fit(type)`, `FitBest()` | Variografi |
| `IdwInterpolator(data, power, maxNeighbors)`, `OrdinaryKriging(data, model, maxNeighbors)` | `Estimate(x,y,z)`, `ToSurface(spec)`, `OrdinaryKriging.CrossValidate` |
| `GeostatisticalSimulation.SequentialGaussian(...)`, `SequentialIndicator(...)`, `NormalScoreTransform` | Simulasi |
| `StructuralModeling.SurfaceFromPoints / AutoVariogram / Isochore / Isopach / Conformable / Proportional / ApplyFaultThrow / TruncateBelow / TieToWells`, `FaultLine` | Struktur |
| `Volumetrics.BulkRockVolumeAboveContact / FromSurfaces / FromGrid` → `VolumetricResult` | Volumetrik |
| `GrdeclWriter.Write / WriteToString / WriteKeyword`, `GrdeclReader.Parse` | GRDECL Eclipse |

**Penyederhanaan:** ZCORN memakai kedalaman batas milik masing-masing kolom (geometri corner-point "sugar-cube" dengan pilar vertikal); pemodelan sesar hanya menggeser permukaan sepanjang jejak sesar vertikal; SGS dan SIS menggunakan simple kriging tanpa variabel sekunder.

## Referensi

- Matheron, G. (1963). Principles of geostatistics. *Economic Geology* 58.
- Isaaks, E.H. & Srivastava, R.M. (1989). *An Introduction to Applied Geostatistics*. Oxford University Press.
- Deutsch, C.V. & Journel, A.G. (1998). *GSLIB: Geostatistical Software Library and User's Guide*, 2nd ed. Oxford University Press.
- Cressie, N. (1985). Fitting variogram models by weighted least squares. *Mathematical Geology* 17(5).
- Shepard, D. (1968). A two-dimensional interpolation function for irregularly-spaced data. *Proc. ACM National Conference*.
- Schlumberger, *ECLIPSE Reference Manual* — GRID section keywords (SPECGRID, COORD, ZCORN, ACTNUM).

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
