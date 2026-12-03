# Menerbitkan paket

[English](../en/publishing.md) | Bahasa Indonesia

Halaman ini untuk pengelola proyek.

## Sebelum membuat paket

1. Atur `<Version>` di `Directory.Build.props`. Semua paket memakai versi yang sama.
2. Perbarui nilai bawaan `CenetVersion` dan versi paket di [template](templates.md#untuk-pembuat-template).
3. Jalankan `dotnet test CivilEngineering.Net.slnx -c Release`.
4. Pastikan `PACKAGE.md` ada di root repositori. Berkas itu menjadi readme di nuget.org, sehingga tautan gambarnya harus absolut.

## Membuat paket

```bash
dotnet pack CivilEngineering.Net.slnx -c Release
```

Paket dan paket simbol masuk ke `artifacts/packages`. Masing-masing memuat ikon, readme, dokumentasi XML, dan ekspresi lisensi MIT. Tool `cenet` dan template dibuat oleh perintah yang sama. Galeri, pengujian, dan sampel tidak dipaketkan.

## Runtime native

`dotnet pack` lokal menaruh library hasil build mesin saat ini di `runtimes/<rid>/native`. Platform lain memakai implementasi managed.

Paket rilis dibuat oleh workflow CI. Workflow membangun crate untuk win-x64, linux-x64, linux-arm64, osx-arm64 dan osx-x64, menaruh berkasnya di `native/runtimes/<rid>/native`, lalu memaketkan semuanya dengan `-p:SkipRustBuild=true`.

Periksa isinya sebelum mengirim:

```bash
unzip -l artifacts/packages/CivilEngineering.Rust.Native.0.2.0.nupkg
```

## Memakai paket secara lokal

```bash
dotnet nuget add source /full/path/to/CivilEngineering.Net/artifacts/packages --name cenet-local
dotnet add package CivilEngineering.Structural --version 0.2.0
```

NuGet menyimpan cache paket per versi. Setelah membuat ulang paket dengan versi yang sama, hapus salinan lama dari cache global (`~/.nuget/packages/civilengineering.*`), kalau tidak build lama yang tetap dipakai. `dotnet nuget remove source cenet-local` menghapus source tadi.

## Rilis

Push tag di repositori `Vibe_Components`. Workflow akan build, test, pack, lalu mengirim paket ke nuget.org dengan secret repositori `NUGET_API_KEY`.

```bash
git tag civilengineering-net-v0.2.0
git push origin civilengineering-net-v0.2.0
```

## Mengirim manual

```bash
dotnet nuget push artifacts/packages/*.nupkg --api-key <KEY> --source https://api.nuget.org/v3/index.json --skip-duplicate
```

- Ganti `<KEY>` dengan key nuget.org Anda. Simpan di penyimpanan rahasia atau secret CI. Jangan pernah melakukan commit terhadap key itu, dan jangan mencetaknya di log.
- Paket simbol (`.snupkg`) di samping paket ikut terkirim secara otomatis.
- `--skip-duplicate` memungkinkan Anda mengulang perintah setelah kegagalan sebagian.
- Hapus versi lama dari `artifacts/packages` lebih dulu, karena polanya cocok dengan semua paket di folder itu.
- Versi yang sudah terbit tidak bisa diganti, hanya bisa disembunyikan (unlist). Uji paketnya dengan [template](templates.md) sebelum mengirim.
