# Struktur

[English](../en/structural.md) | Bahasa Indonesia

`CivilEngineering.Structural` menganalisis rangka 3D (portal dan rangka batang) serta memeriksa elemen baja dan beton terhadap standar Indonesia dan internasional.

```bash
dotnet add package CivilEngineering.Structural
```

Blok kode di halaman ini membentuk satu program. [samples/PortalFrameDesign](../../samples/PortalFrameDesign/Program.cs) adalah versi yang lebih panjang.

## Konvensi

- Satuannya m, N, Pa, dan kg. Sumbu Z global mengarah ke atas, jadi beban gravitasi bernilai negatif pada `GlobalZ`.
- Sumbu lokal x berjalan dari titik I ke titik J. Balok mendatar memiliki sumbu lokal y ke atas, sehingga gravitasi melenturkannya terhadap sumbu lokal z.
- `Iz` adalah sumbu mayor (kuat), sama dengan Ix dalam notasi AISC.
- Pada diagram, N tarik bernilai positif dan momen `Mz` positif berarti lentur ke bawah (sagging).

## Standar

| Standar | Cakupan |
|---|---|
| SNI 1727:2020 / ASCE 7-16 | Kombinasi beban kekuatan, §2.3.1 dan §2.3.6 |
| SNI 1726:2019 | Spektrum desain §6.2–6.4, kategori desain §6.5, gaya lateral ekivalen §7.8, analisis spektrum respons §7.9.1, simpangan antar tingkat §7.12.1 |
| SNI 2847:2019 / ACI 318-19 | Lentur balok §22.3, tulangan minimum §9.6.1.2, geser satu arah §22.5, spasi sengkang §9.7.6.2.2, P–M kolom §22.4 |
| SNI 1729:2020 / AISC 360-16 | Tarik D2, tekan E3, E4, dan E7, lentur F2, F3, dan F6, geser G2.1, gaya kombinasi H1-1 (LRFD/DFBT) |
| EN 1993-1-1:2005 | Tekuk lentur §6.3.1 |
| EN 1998-1:2004 | Perpindahan target pushover, Lampiran B (metode N2) |
| FEMA 356 / ASCE 41-17 | Kurva sendi plastis dan kriteria penerimaan, FEMA 356 Tabel 5-6 |

## Menyusun dan menganalisis portal

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

var model = new StructuralModel("Portal frame");
model.AddMaterial(Material.SteelGrade("BJ 41"));
model.AddSection(SteelShapes.Get("H 300x300"));
model.AddSection(SteelShapes.Get("WF 400x200"));

model.AddNode("A", 0, 0, 0, Restraint.Fixed);
model.AddNode("B", 0, 0, 4, Restraint.Parse("010101"));    // in-plane frame: Uy, Rx, Rz held
model.AddNode("C", 6, 0, 4, Restraint.Parse("010101"));
model.AddNode("D", 6, 0, 0, Restraint.Fixed);
model.AddMember("C1", "A", "B", "BJ 41", "H 300x300");
model.AddMember("C2", "D", "C", "BJ 41", "H 300x300");
model.AddMember("B1", "B", "C", "BJ 41", "WF 400x200");

model.AddLoadCase("D", LoadType.Dead, selfWeight: 1);
model.AddLoadCase("L", LoadType.Live);
model.AddUniformLoad("D", "B1", -20e3);
model.AddUniformLoad("L", "B1", -15e3);

AnalysisResults results = model.Analyze();
NodeReaction reaction = results["D"].Reaction("A");
MemberDiagram beam = results["L"].Diagram("B1");
Console.WriteLine($"Vertical reaction {reaction.Force.Z / 1e3:F1} kN, Mz max {beam.Extremes(ForceComponent.Mz).Max / 1e3:F1} kN.m");
Console.WriteLine($"Balanced: {results["D"].Equilibrium.IsBalanced}, solver: {results.Solver}");
```

`Frame2D` dan `ContinuousBeam` adalah builder yang lebih ringkas untuk masalah bidang, seperti pada halaman [Memulai](getting-started.md). Mask tumpuan berurutan Ux, Uy, Uz, Rx, Ry, Rz, dengan 1 berarti terkekang.

## Beban gempa

```csharp
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Seismic;

// Seismic weight: 100 % dead load and 25 % live load.
var mass = new ModalOptions(Modes: 1, IncludeSelfMass: false,
    MassFromLoadCases: new Dictionary<string, double> { ["D"] = 1.0, ["L"] = 0.25 });
ModalResult modal = ModalAnalysis.Run(model, mass);

var spectrum = new Sni1726Spectrum(ss: 0.85, s1: 0.40, SiteClass.SD);
var system = SeismicDesignParameters.SpecialSteelMomentFrame(RiskCategory.II);

ElfResult elf = EquivalentLateralForce.Compute(
    spectrum, system, EquivalentLateralForce.StoreysFromModel(model, mass), modal.Modes[0].Period);
EquivalentLateralForce.ApplyToModel(model, elf, "EX", Vec3.UnitX, mass);
Console.WriteLine($"T = {modal.Modes[0].Period:F3} s, Cs = {elf.Cs:F4}, V = {elf.BaseShear / 1e3:F1} kN");

ResponseSpectrumResult rsa = ResponseSpectrumAnalysis.Run(modal, spectrum, system).ScaleTo(elf.BaseShear);
Console.WriteLine($"RSA base shear {rsa.BaseShear / 1e3:F1} kN");
```

Nilai Ss dan S1 dibaca dari peta bahaya gempa untuk lokasi proyek. Library ini tidak memuat petanya.

## Kombinasi, simpangan, dan P-Delta

```csharp
model.AddCodeCombinations(new CombinationOptions(Sds: spectrum.Sds));
results = model.Analyze();
Console.WriteLine(string.Join("\n", results.Combinations.Keys));

foreach (StoreyDrift d in StoreyDriftCheck.Check(results["EX"], axis: 0, system))
    Console.WriteLine($"{d.Level}: {d.Drift * 1e3:F1} mm of {d.Allowable * 1e3:F1} mm");

string seismic = results.Combinations.Keys.First(name => name.Contains("EX"));
PDeltaResult secondOrder = PDeltaAnalysis.Run(model, seismic);
Console.WriteLine($"Second-order amplification {secondOrder.AmplificationFactor:F3}");
```

## Desain baja

```csharp
using CivilEngineering.Structural.Design;
using CivilEngineering.Structural.Design.Steel;

var options = new SteelFrameDesignOptions(UnbracedLengthFactor: 0.5);
IReadOnlyList<MemberDesignResult> design = SteelFrameDesign.CheckAll(results, options);
foreach (MemberDesignResult m in design)
    Console.WriteLine($"{m.Member}: {m.Ratio:F2} {m.Result.Governing.Title}, {m.Combination}");

foreach (CalculationStep step in design[0].Result.Governing.Steps)
    Console.WriteLine($"  {step.Symbol} = {step.Value:G4} {step.Unit}  {step.Clause}");
```

Setiap `DesignCheck` memuat kebutuhan, kapasitas, pasal, langkah perhitungan, dan syarat detail yang tidak terpenuhi.

## Desain beton

```csharp
using CivilEngineering.Structural.Design.Concrete;

var section = new RectangularBeam(Width: 0.30, Height: 0.50, EffectiveDepth: 0.44, Fc: 25e6, Fy: 420e6,
    TensionSteel: 4 * RectangularBeam.BarArea(0.019));
Console.WriteLine(ConcreteBeamDesign.CheckFlexure(section, mu: 160e3).Summary);

StirrupDesign stirrups = ConcreteBeamDesign.DesignStirrups(section, vu: 150e3, av: 2 * RectangularBeam.BarArea(0.010), fyt: 280e6);
Console.WriteLine($"Maximum stirrup spacing {stirrups.Spacing * 1e3:F0} mm");

RectangularColumn column = RectangularColumn.Symmetric(0.40, 0.40, fc: 30e6, fy: 420e6,
    barDiameter: 0.019, barsPerFace: 3, intermediateLayers: 1, coverToCentre: 0.06);
Console.WriteLine(ColumnInteraction.Compute(column).Check(pu: 1200e3, mu: 120e3).Summary);
```

## Riwayat waktu

```csharp
GroundMotion motion = GroundMotionGenerator.Synthetic(pga: 0.3 * 9.80665, seed: 7);
TimeHistoryResult history = TimeHistoryAnalysis.Run(model, motion, new TimeHistoryOptions(Axis: 0, Mass: mass));
Console.WriteLine($"Peak roof displacement {history.PeakDisplacement("B") * 1e3:F1} mm, base shear {history.PeakBaseShear / 1e3:F0} kN");
```

Rekaman gempa asli tidak disertakan. Buat `GroundMotion` dari data Anda sendiri dalam m/s².

## Deformasi geser

Secara bawaan, batang portal adalah balok Euler–Bernoulli. Aktifkan `ShearDeformation` untuk memakai balok Timoshenko dengan luas geser penampang `Avy` dan `Avz`. Ini penting untuk balok tinggi, balok perangkai, dan kolom pendek.

```csharp
AnalysisResults timoshenko = model.Analyze(new AnalysisOptions { ShearDeformation = true });
Console.WriteLine($"Eaves drift with shear deformation {timoshenko["EX"].Displacement("B").Translation.X * 1e3:F2} mm");
```

Suku kekakuannya memakai Φ = 12EI/(G·Av·L²) (Przemieniecki 1968, §5.6). Gaya ujung jepit akibat beban bentang tetap memakai balok Euler–Bernoulli, yang eksak untuk beban merata.

## Diafragma lantai kaku

Diafragma kaku membuat sekelompok titik bergerak sebagai satu benda kaku pada bidang horizontal (Ux, Uy, dan Rz). Kekangan diterapkan secara eksak dengan eliminasi: setiap diafragma mendapat titik master dengan tiga DOF. Pada analisis ragam dan riwayat waktu, titik master berada di pusat massa, sehingga massa lantai menjadi M = Σm dan I = Σm·r².

```csharp
var block = new StructuralModel("Four columns");
block.AddMaterial(Material.Concrete("fc 30", 30e6));
block.AddSection(SectionProperties.Rectangle("K400", 0.4, 0.4));
foreach (var (name, x, y) in new[] { ("1", 0.0, 0.0), ("2", 6.0, 0.0), ("3", 6.0, 5.0), ("4", 0.0, 5.0) })
{
    block.AddNode("F" + name, x, y, 0, Restraint.Fixed);
    block.AddNode("T" + name, x, y, 3.5);
    block.AddMember("K" + name, "F" + name, "T" + name, "fc 30", "K400");
    block.AddNodalMass("T" + name, 20_000);
}
block.AddDiaphragmsByElevation();                // or AddRigidDiaphragm("Roof", ["T1", "T2", "T3", "T4"])
ModalResult floor = ModalAnalysis.Run(block, new ModalOptions(Modes: 3));
Console.WriteLine(string.Join(", ", floor.Modes.Select(m => $"T{m.Number} = {m.Period:F3} s")));
```

`EquivalentLateralForce.ApplyToModel` dan `ResponseSpectrumAnalysis` bekerja tanpa perubahan pada model berdiafragma. Titik dalam diafragma tidak boleh dikekang pada Ux, Uy, atau Rz.

## Pelat dan dinding (shell)

`ShellElement` adalah shell datar empat titik dengan enam DOF per titik:

- Membrannya memakai ragam tak kompatibel (QM6) ditambah rotasi drilling.
- Pelatnya memakai formulasi Mindlin–Reissner MITC4 (Bathe dan Dvorkin 1985), sehingga pelat tipis tidak mengalami shear locking.

`ShellMesher` membuat jaring teratur untuk pelat dan dinding persegi. Bebannya berupa tekanan merata dan berat sendiri.

```csharp
using CivilEngineering.Structural.Builders;

var slabModel = new StructuralModel("Slab");
slabModel.AddMaterial(Material.Elastic("C30", 25.7e9, 0.2, 2400));
ShellMesh plate = ShellMesher.RectangularPlate(slabModel, "S", 6, 6, 12, 12, "C30", thickness: 0.15);
foreach (string node in plate.BoundaryNodes()) slabModel.SetRestraint(node, Restraint.Fixed);
slabModel.AddLoadCase("Q", LoadType.Live);
slabModel.AddLoadCase("SW", LoadType.Dead, selfWeight: 1);
foreach (string s in plate.AllShells) slabModel.AddShellPressure("Q", s, -8e3, LoadDirection.GlobalZ);

StaticResult slab = slabModel.Analyze()["Q"];
ShellStressResultants centre = slab.ShellNodalAverages()[plate.CenterNode];
Console.WriteLine($"w = {slab.Displacement(plate.CenterNode).Translation.Z * 1e3:F2} mm, Mx = {centre.Mx / 1e3:F2} kN.m/m");
ShellForces corner = slab.ShellForces(plate.Shells[0, 0]);
Console.WriteLine($"Corner element: Mxy = {corner.Center.Mxy / 1e3:F2} kN.m/m, Qx = {corner.Center.Qx / 1e3:F2} kN/m");
```

Hasil diberikan dalam sumbu lokal shell. Hasilnya berupa gaya membran Nx, Ny, Nxy (N/m), momen Mx, My, Mxy (N·m/m, positif bila sisi −z tertarik), dan geser Qx, Qy (N/m). Pengujian memeriksa shell terhadap acuan berikut:

- solusi Navier untuk pelat bertumpuan sederhana dan Tabel 35 Timoshenko dan Woinowsky-Krieger untuk pelat terjepit (w = 0,00406 dan 0,00126·qa⁴/D)
- kantilever Timoshenko untuk dinding geser

Pada tepi terjepit, baca momen tepi dari reaksi tumpuan. Di dalam satu elemen kelengkungannya konstan, sehingga momen elemen hasil ekstrapolasi tertinggal di sana.

## Pushover

`PushoverAnalysis` adalah analisis statik nonlinear dengan sendi plastis terpusat di ujung batang. Analisis berjalan dari kejadian ke kejadian: setiap langkah berakhir saat sendi berikutnya leleh atau melewati suatu batas.

- `HingeBackbone` mengikuti FEMA 356 dan ASCE 41. Sendi kaku sampai My, lalu mengeras linear hingga Mc pada rotasi plastis a, dengan rotasi batas penerimaan IO, LS, dan CP.
- `N2Method` menerapkan EN 1998-1 Lampiran B pada kurva kapasitas dan menghasilkan titik kinerja.

```csharp
using CivilEngineering.Structural.Nonlinear;

double mp = SteelShapes.Get("H 300x300").Zz * 250e6;
foreach (string c in new[] { "C1", "C2", "B1" }) model.AddHinge(c, HingeBackbone.ElasticPerfectlyPlastic(mp));
model.AddLoadCase("PUSH", LoadType.Earthquake);
model.AddNodalLoad("PUSH", "B", fx: 1e3);
model.AddNodalMass("B", 10_000);

PushoverResult push = PushoverAnalysis.Run(model, new PushoverOptions("PUSH", "B", Dof.Ux, TargetDisplacement: 0.16, GravityCase: "D"));
foreach (PushoverStep step in push.Steps)
    Console.WriteLine($"{step.ControlDisplacement * 1e3,7:F1} mm {step.BaseShear / 1e3,8:F1} kN  {step.Event}");
N2Result performance = N2Method.Evaluate(push, spectrum);
Console.WriteLine($"Target displacement {performance.TargetDisplacement * 1e3:F0} mm, T* = {performance.Period:F2} s");
```

Pengujian memeriksa analisis ini terhadap beban runtuh plastis. Portal terjepit runtuh pada H = 4Mp/h untuk mekanisme goyang dan pada H·h + V·L/2 = 6Mp untuk mekanisme gabungan. Balok terjepit runtuh pada P = 8Mp/L. Nilai N2 diperiksa dengan hitungan tangan.

## Simpan, muat, dan buat laporan

```csharp
using CivilEngineering.Structural.Reporting;
using CivilEngineering.Structural.Serialization;

StructuralModelJson.Save(model, "portal.json");
StructuralModel loaded = StructuralModelJson.Load("portal.json");
File.WriteAllText("report.md", new CalculationReport("Portal frame")
    .AddModel(loaded)
    .AddStaticResults(results, [seismic])
    .AddModal(modal)
    .AddSeismic(spectrum, system, elf)
    .AddSteelDesign(design, details: true)
    .ToMarkdown());
```

## Tipe utama

| Tipe | Kegunaan |
|---|---|
| `StructuralModel`, `Frame2D`, `ContinuousBeam` | Penyusunan model |
| `Material`, `SectionProperties`, `SteelShapes` | Mutu baja, beton, penampang, katalog WF dan H |
| `AnalysisResults`, `StaticResult`, `MemberDiagram`, `ResultEnvelope` | Hasil |
| `PDeltaAnalysis`, `ModalAnalysis`, `TimeHistoryAnalysis`, `Newmark` | Analisis orde kedua dan dinamik |
| `Sni1726Spectrum`, `EquivalentLateralForce`, `ResponseSpectrumAnalysis`, `StoreyDriftCheck` | Gempa |
| `SteelDesign`, `SteelFrameDesign`, `Eurocode3` | Baja |
| `ConcreteBeamDesign`, `ColumnInteraction` | Beton |
| `StructuralMeshes` | Elemen pejal, bentuk terdeformasi, dan diagram untuk viewer |
| `ShellElement`, `ShellMesher`, `ShellForces`, `ShellStressResultants` | Pelat dan dinding |
| `RigidDiaphragm` | Lantai kaku |
| `PlasticHinge`, `HingeBackbone`, `PushoverAnalysis`, `N2Method` | Pushover dan titik kinerja |

## Batasan

- Elemennya portal, rangka batang, dan shell datar empat titik. Belum ada elemen solid. Segi empat yang melengkung dianalisis pada bidang rata-ratanya. P-Delta mengabaikan kekakuan geometri shell.
- Material bersifat elastis linear, kecuali sendi momen terpusat pada analisis pushover. Sendi tidak memiliki interaksi aksial–momen dan pushover tidak memperhitungkan P-Delta. Penampang serat, kabel, dan batang khusus tarik tidak dimodelkan.
- Dengan `ShearDeformation`, beban terpusat pada bentang memakai gaya ujung jepit Euler–Bernoulli, dan diagram batang menginterpolasi lendutan dengan kurva lentur.
- `SteelFrameDesign` memperlakukan satu batang sebagai satu segmen tanpa pengaku, dikalikan `UnbracedLengthFactor`. Faktor panjang efektif adalah masukan, dengan nilai bawaan 1,0.
- Untuk profil I dengan badan nonkompak atau langsing, pasal F4 dan F5 belum diimplementasikan. Pemeriksaan melaporkan kegagalan, bukan hasil yang tidak aman.
- Sambungan, fondasi, torsi, dan kolom beton langsing (pembesaran momen) tidak didesain.
- Eurocode 3 hanya mencakup tekuk lentur.
- Matriks massanya terpusat (lumped).
