# Memulai

[English](../en/getting-started.md) | Bahasa Indonesia

## Kebutuhan

- .NET 10 SDK. Repositori ini mengunci versi 10.0.401 di `global.json` dan menerima feature band yang lebih baru.
- Opsional: toolchain Rust (`cargo`), hanya untuk membangun ulang kernel native dari source.

## Pasang paket

Pasang modul yang Anda perlukan saja. Dependensinya ikut terpasang.

```bash
dotnet new console -n MyBeam
cd MyBeam
dotnet add package CivilEngineering.Structural
```

Paket sudah tersedia di nuget.org. Untuk mencoba perubahan yang belum dirilis, buat paketnya sendiri dan pakai sebagai source lokal; lihat [Menerbitkan paket](publishing.md#memakai-paket-secara-lokal). Untuk langsung memulai aplikasi lengkap, gunakan [template proyek](templates.md).

## Program pertama

Sebuah balok baja sederhana dengan bentang 6 m memikul beban hidup 20 kN/m.

```csharp
using CivilEngineering.Core.Units;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Builders;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

Frame2D beam = ContinuousBeam.Create([6.0], Material.SteelGrade("BJ 41"), SteelShapes.Get("WF 300x150"));
beam.AddLoadCase("L", LoadType.Live);
beam.AddUniformLoadAllSpans("L", -20e3); // N/m, gravity is negative

AnalysisResults results = beam.Analyze();
MemberDiagram diagram = results["L"].Diagram(beam.Model.Members[0].Name);

Console.WriteLine($"Mmax = {diagram.MaxAbs(ForceComponent.Mz) / 1e3:F1} kN.m");
Console.WriteLine($"Deflection = {Math.Abs(diagram.MaxDeflection().Value) * 1e3:F1} mm");
```

Keluaran:

```text
Mmax = 90.0 kN.m
Deflection = 23.4 mm
```

Momennya sama dengan hitungan tangan wL²/8 = 20 × 6² / 8 = 90 kN.m.

## Satuan

Semua API menerima dan mengembalikan nilai SI (m, N, Pa, kg, s), kecuali nama atau dokumentasinya menyebutkan lain. Misalnya, `RationalMethod.PeakDischarge` menerima mm/jam dan km², sedangkan fungsi AASHTO 93 memakai psi dan inci. Gunakan `Quantity` atau `UnitConverter` di sisi masukan dan keluaran program:

```csharp
double load = Quantity.Of(800, "kgf/m").SiValue;                 // 7845.32 N/m
double stress = UnitConverter.Convert(25, "MPa", "kgf/cm2");     // 254.93

Quantity moment = Quantity.Of(120, "kN") * Quantity.Of(2.5, "m");
Console.WriteLine(moment.ToString("kN*m"));                      // 300 kN*m
Console.WriteLine(moment.ToString(UnitSystem.MKS.Moment));       // 30.5915 tf*m
```

Menjumlahkan besaran berdimensi berbeda, seperti kN dan m, menghasilkan `UnitException`.

## Membangun dari source

```bash
dotnet build CivilEngineering.Net.slnx -c Release
```

Proses build menjalankan `cargo build --release` untuk `native/cenet_native` bila `cargo` ada di PATH dan source Rust berubah. Tanpa `cargo`, build tetap berhasil dan implementasi managed yang dipakai. Untuk melewati langkah Rust secara eksplisit:

```bash
dotnet build CivilEngineering.Net.slnx -c Release -p:SkipRustBuild=true
```

Lihat [Kernel native](native.md) untuk cara library tersebut ditemukan saat program berjalan.

## Menjalankan pengujian

```bash
dotnet test CivilEngineering.Net.slnx                                    # everything
dotnet test tests/CivilEngineering.Structural.Tests                      # one module
dotnet test tests/CivilEngineering.Structural.Tests --filter "FullyQualifiedName~DesignTests"
```

## Menjalankan sampel

```bash
dotnet run --project samples/QuickStart
dotnet run --project samples/PortalFrameDesign
```

[Halaman sampel](../../samples/README.md) memuat daftar lengkapnya. Setiap sampel mencetak hasilnya, dan sebagian menulis berkas ke folder `output` di samping berkas program.

## Langkah berikutnya

- [Arsitektur](architecture.md) menjelaskan hubungan antarmodul.
- [Template proyek](templates.md) membuat aplikasi console, Blazor, atau Avalonia.
- [Indeks dokumentasi](index.md) memuat halaman setiap modul.
