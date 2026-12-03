# Berkontribusi

[English](../en/contributing.md) | Bahasa Indonesia

Laporan bug, rumus beserta referensinya, pengujian, terjemahan, dan sampel semuanya kami sambut.

## Persiapan

1. Pasang .NET 10 SDK. Rust bersifat opsional.
2. Build dan uji seperti dijelaskan di [Memulai](getting-started.md#membangun-dari-source).
3. Baca [Arsitektur](architecture.md) sebelum menambahkan tipe atau referensi proyek.

## Aturan kode

- Proyek library hanya memakai base class library .NET. Diskusikan dulu bila perlu dependensi baru.
- Hitung dalam satuan SI. Sebutkan satuan setiap parameter dan hasil di dokumentasi XML.
- Cantumkan standar dan pasal, atau makalahnya, di dokumentasi XML setiap rumus.
- Jaga kode tetap kompatibel dengan trimming dan AOT: tanpa serialisasi berbasis refleksi.
- Gunakan span, pooling, dan loop paralel bila pengukuran menunjukkan manfaatnya.
- Kernel native memerlukan cadangan managed dengan hasil yang sama.
- Gagal dengan exception yang jelas, atau laporkan masalahnya di dalam hasil. Jangan mengembalikan pendekatan secara diam-diam.

## Pengujian

Setiap modul memiliki proyek xUnit di `tests/`. Rumus baru memerlukan pengujian terhadap contoh terpublikasi, hitungan tangan, atau solusi eksak. Tuliskan sumber nilai acuannya di komentar.

```bash
dotnet test tests/CivilEngineering.Hydrology.Tests
dotnet test tests/CivilEngineering.Hydrology.Tests --filter "FullyQualifiedName~RunoffTests"
```

## Dokumentasi

- Setiap halaman tersedia dalam bahasa Inggris (`docs/en`) dan Indonesia (`docs/id`) dengan nama berkas dan struktur yang sama. Ubah keduanya.
- Blok kode di kedua bahasa harus identik dan bisa dikompilasi. Di halaman modul, blok C# membentuk satu program dari atas ke bawah.
- Tulis batasan secermat fiturnya.
- Bila alur kerja berubah, perbarui proyek terkait di `samples/`.

## Sampel dan template

Sampel adalah proyek mandiri yang mereferensikan proyek source. Sampel tidak ada di dalam solution, jadi build sendiri:

```bash
dotnet run --project samples/QuickStart
```

Lihat [Template proyek](templates.md#untuk-pembuat-template) untuk cara menguji template.

## Pull request

- Satu topik untuk setiap pull request.
- Jelaskan latar belakang teknik dan referensi yang Anda pakai.
- Pastikan solution dapat dibangun tanpa peringatan baru dan semua pengujian lulus.
- Jangan sertakan rahasia, dokumen standar berlisensi, atau data klien.

Kontribusi dirilis di bawah lisensi MIT proyek ini.
