# Template proyek

[English](../en/templates.md) | Bahasa Indonesia

Paket `CivilEngineering.Templates` menambahkan tiga starter ke `dotnet new`.

| Nama pendek | Yang dibuat | Paket utama |
|---|---|---|
| `cenet-console` | Aplikasi console yang menganalisis balok baja dengan kombinasi SNI 1727 dan memeriksanya terhadap SNI 1729 | `Core`, `Structural` |
| `cenet-blazor` | Aplikasi web Blazor yang membuka berkas IFC, menghitung clash, serta menampilkan tabel kuantitas dan grafik | `BIM`, `Visualization` |
| `cenet-avalonia` | Aplikasi desktop Avalonia 12 (tema Fluent, MVVM) dengan kalkulator balok interaktif | `Structural`, CommunityToolkit.Mvvm |

## Pasang

Dari nuget.org, setelah paketnya diterbitkan:

```bash
dotnet new install CivilEngineering.Templates
```

Dari build lokal repositori ini:

```bash
dotnet pack CivilEngineering.Net.slnx -c Release
dotnet new install artifacts/packages/CivilEngineering.Templates.0.2.0.nupkg
```

Tampilkan daftarnya dengan `dotnet new list cenet`.

## Membuat dan menjalankan proyek

```bash
dotnet new cenet-console -n MyBeam
dotnet run --project MyBeam

dotnet new cenet-blazor -n SiteViewer
dotnet run --project SiteViewer

dotnet new cenet-avalonia -n BeamDesk
dotnet run --project BeamDesk
```

Aplikasi console mencetak:

```text
Combination        Mmax (kN.m)     Vmax (kN)
1.4D                     52.49         34.99
1.2D + 1.6L             131.39         87.59

WF 350x175: Flexure (major axis): ratio 0.675 OK (SNI 1729:2020 / AISC 360-16 F2)
Live load deflection 7.5 mm, limit L/360 = 16.7 mm
```

## Opsi

| Opsi | Arti | Bawaan |
|---|---|---|
| `-n`, `--name` | Nama proyek dan root namespace | Nama folder |
| `--CenetVersion` | Versi paket CivilEngineering.Net | `0.2.0` |
| `--skipRestore` | Tidak melakukan restore setelah proyek dibuat | `false` |

## Sebelum paket ada di nuget.org

Proyek hasil template mereferensikan paket versi 0.2.0 yang sudah ada di nuget.org. Untuk memakai paket buatan Anda sendiri, letakkan `nuget.config` ini di folder tempat Anda membuat proyek, **sebelum** menjalankan `dotnet new`:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="cenet-local" value="C:\path\to\CivilEngineering.Net\artifacts\packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
```

## Hapus

```bash
dotnet new uninstall CivilEngineering.Templates
```

## Untuk pembuat template

Source-nya ada di `templates/CivilEngineering.Templates/content`. Setiap folder adalah proyek biasa dengan `.template.config/template.json`. Berkas `Directory.*` di `content` mencegah proyek mewarisi pengaturan repositori, dan tidak ikut dipaketkan. Naikkan nilai bawaan `CenetVersion` bersamaan dengan versi paket.

Untuk menguji perubahan, buat paketnya, pasang, buat setiap template **di luar** repositori, lalu build.
