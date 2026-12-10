# Memulai

## 1. Kebutuhan
- .NET SDK 10 (Windows, Linux, atau macOS)
- Opsional: Rust stable (`rustup`) untuk mesin native. Tanpa Rust, semua kernel berjalan dengan fallback managed.

## 2. Instal paket
Pilih paket domain yang dibutuhkan; `OilGas.Core` dan `OilGas.Math` ikut terpasang otomatis.

```bash
dotnet add package OilGas.Production      # + Thermo, Physics
dotnet add package OilGas.WellLog
dotnet add package OilGas.Reservoir
dotnet add package OilGas.Visualization   # grafik, scene 3D, laporan HTML
dotnet add package OilGas.Interop.Rust    # mesin native Rust (opsional)
```

Atau mulai dari template: `dotnet new install OilGas.Templates` lalu `dotnet new oilgas-console -n StudiSaya`.

## 3. Perhitungan pertama: apakah sumur saya mengalir?
```csharp
using OilGas.Production;
using OilGas.Thermo;

var fluida = new BlackOilFluid(apiGravity: 35, gasSpecificGravity: 0.75, solutionGorScfStb: 600, temperatureF: 200);
var sumur = new WellSystem(
    new CompositeVogelIpr(3500, fluida.BubblePointPsia, 2.5), fluida,
    new TubingString(LengthFt: 8000, InnerDiameterIn: 2.441), new BeggsBrill(),
    wellheadPressurePsia: 200, wellheadTemperatureF: 100, bottomholeTemperatureF: 200, waterCut: 0.3);

var titik = sumur.Solve();
Console.WriteLine(titik.Found ? $"{titik.Rate:N0} STB/d pada {titik.FlowingPressurePsia:N0} psia" : "Perlu artificial lift");
```

## 4. Satuan
- API produksi, reservoir, dan pemboran memakai satuan lapangan migas, dengan nama satuan di nama parameter
  (`pressurePsia`, `temperatureF`, `rateStbD`).
- API proses, kilang, pipa, dan CFD memakai SI (kPa, K, m, kg/s), juga tertulis di nama parameter.
- Konversi dengan `OilGas.Core.Units`:

```csharp
using OilGas.Core.Units;
double kPa = U.Convert(1450, U.Psi, U.Kilopascal);
double bbl = 5000.0.As(U.CubicMeter).In(U.Barrel);
```

## 5. Membaca data
```csharp
var log = OilGas.WellLog.LasReader.Read("sumur.las");                 // LAS 2.0/3.0
using var segy = new OilGas.Exploration.SegyReader("lintasan.sgy");    // SEG-Y rev1/rev2
var lapangan = OilGas.GIS.GeoJson.Read(File.ReadAllText("lapangan.geojson"));
```

## 6. Memeriksa mesin native
```csharp
Console.WriteLine(OilGas.Interop.Rust.NativeEngine.IsAvailable
    ? OilGas.Interop.Rust.NativeEngine.Version
    : "fallback managed: " + OilGas.Interop.Rust.NativeEngine.LoadError);
```

## 7. Menjalankan Galeri
```bash
git clone https://github.com/DotNetVibeCoderz/Vibe_Components && cd Vibe_Components/OilGas.Net
dotnet run --project apps/OilGas.Gallery.Web
dotnet run --project apps/OilGas.Gallery.Desktop
```

Selanjutnya: [Arsitektur](Architecture.md) · [Tutorial](Tutorials.md) · [Referensi modul](README.md#referensi-modul)

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
