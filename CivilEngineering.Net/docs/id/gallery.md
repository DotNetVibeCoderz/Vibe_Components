# Galeri

Galeri CivilEngineering.Net menunjukkan kemampuan framework melalui 38 contoh yang dapat dijalankan dalam sepuluh bidang rekayasa. Ubah masukan dan contoh langsung dihitung ulang; buka tab Kode untuk melihat C# yang menghasilkannya.

*Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*

[English](../en/gallery.md)

![Beranda berbahasa Indonesia dalam mode gelap](../screenshots/web-home-id-dark.png)

Galeri memiliki dua antarmuka di atas satu pustaka contoh:

| Proyek | Isi |
|---|---|
| `gallery/CivilEngineering.Gallery.Shared` | Contoh dan hasilnya, tanpa kode antarmuka. |
| `gallery/CivilEngineering.Gallery.Web` | Aplikasi web Blazor. Model 3D memakai three.js yang sudah disertakan; tidak perlu koneksi internet. |
| `gallery/CivilEngineering.Gallery.Desktop` | Aplikasi desktop Avalonia dengan contoh yang sama. |

## Menjalankan galeri web

Diperlukan .NET 10 SDK.

```bash
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Web
```

Buka <http://localhost:5280>. Gunakan konfigurasi Release: simulasi banjir dan angin beberapa kali lebih lambat dalam Debug.

## Memakainya

- **Temukan contoh** lewat potongan memanjang di beranda, bilah samping, atau pencarian. Pencarian mengenali bahasa Indonesia dan Inggris, juga standar seperti `SNI 1726`.
- **Ubah masukan** dengan penggeser atau dengan mengetik. Nilai di luar rentang dijelaskan di samping kolomnya. *Kembalikan masukan* memulihkan nilai awal.
- **Periksa model 3D**: geser untuk memutar, gulir untuk zoom, klik elemen untuk membaca propertinya. *Garis tepi* menampilkan garis luar.
- **Putar animasi** dengan tombol putar, penggeser waktu, dan tombol kecepatan.
- **Unduh** berkas IFC, DXF, GeoJSON, dan CSV pada contoh yang menyediakannya.
- **Ganti bahasa dan tema** di kanan atas. Pilihan Anda diingat.
- **Bagikan hasil**: masukan dapat ditulis pada alamat, misalnya `/sample/portal-frame?span=30&live=6`.

| | |
|---|---|
| ![DAS dan orde sungai](../screenshots/web-watershed-id.png) | ![Penampil IFC dengan properti elemen](../screenshots/web-ifc-viewer.png) |
| ![Deteksi bentrok](../screenshots/web-clash-detection.png) | ![Desain portal baja](../screenshots/web-portal-frame.png) |
| ![Jembatan rangka dalam mode gelap](../screenshots/web-truss-bridge.png) | ![Relief medan](../screenshots/web-terrain.png) |
| ![Simulasi banjir](../screenshots/web-flood.png) | ![Simulasi lalu lintas](../screenshots/web-traffic.png) |
| ![Kembaran digital jembatan dalam mode gelap](../screenshots/web-bridge-twin-dark.png) | ![Tab Kode](../screenshots/web-code.png) |

Tampilan menyesuaikan layar ponsel:

<img src="../screenshots/web-mobile.png" width="300" alt="Spektrum respons SNI 1726 pada ponsel" />

## Menjalankan galeri desktop

Galeri desktop adalah aplikasi Avalonia dengan contoh dan tampilan yang sama seperti galeri web. Model 3D digambar oleh ThreeNet, jadi diperlukan kartu grafis dengan DirectX 12, Vulkan, atau Metal; tanpa itu, setiap tampilan 3D menjelaskannya dan bagian hasil lainnya tetap tampil.

```bash
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Desktop
```

![Beranda desktop dengan potongan memanjang](../screenshots/desktop-home.png)

- **Temukan contoh** lewat potongan memanjang, bilah samping, atau pencarian (<kbd>Ctrl</kbd>+<kbd>F</kbd>). <kbd>Alt</kbd>+<kbd>Kiri</kbd> atau tombol kembali pada tetikus membuka halaman sebelumnya.
- **Ubah masukan** dengan penggeser atau dengan mengetik. Contoh dihitung ulang saat penggeser berhenti; perhitungan selalu berjalan di luar antarmuka, jadi jendela tetap responsif.
- **Periksa model 3D**: geser untuk memutar, geser kanan untuk menggeser, gulir untuk zoom, klik elemen untuk membaca propertinya. *Paskan tampilan* mengembalikan kamera; *Putar* memutar model.
- **Putar animasi** dengan tombol putar, penggeser waktu, dan tombol kecepatan.
- **Simpan** berkas IFC, DXF, GeoJSON, dan CSV pada contoh yang menyediakannya.
- **Ganti bahasa dan tema** di kanan atas. Pilihan Anda diingat.

| | |
|---|---|
| ![Penampil IFC dengan properti elemen](../screenshots/desktop-ifc-viewer.png) | ![Desain portal baja](../screenshots/desktop-portal-frame.png) |
| ![Jembatan rangka dalam 3D](../screenshots/desktop-truss-bridge.png) | ![Simulasi banjir](../screenshots/desktop-flood.png) |
| ![Kembaran digital jembatan](../screenshots/desktop-bridge-twin.png) | ![DAS dalam bahasa Indonesia, mode gelap](../screenshots/desktop-watershed-id-dark.png) |

### Memeriksa dari baris perintah

Dua opsi menjalankan jendela sungguhan tanpa ada yang memegang papan ketik:

```bash
# Buka setiap contoh dengan masukan awal, gambar setiap blok dan tampilan 3D, kunjungi tab Kode dan Tentang,
# ubah beberapa masukan, ganti bahasa dan tema. Keluar dengan kode 1 bila ada yang gagal.
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Desktop -- --smoke

# Ambil gambar satu halaman: id contoh, home, about, atau category:<slug>.
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Desktop --   --screenshot ifc-viewer docs/screenshots/desktop-ifc-viewer.png --pick 0.3,0.55 --scroll 140
```

`--screenshot` juga menerima `--dark`, `--lang id`, `--size 1440x900`, `--tab code|about`, `--pick x,y` (klik tampilan 3D pada pecahan ukurannya) dan `--scroll <px>`. Halaman ditata pada ukuran yang diminta walau layar lebih kecil, dan gambar memuat tampilan 3D. Setel `CENET_GALLERY_NO_GPU=1` untuk melihat perilaku aplikasi tanpa kartu grafis.

## Daftar contoh

| Bidang | Contoh | Id | Topik |
|---|---|---|---|
| Medan dan peta | Petakan medan dengan hillshade dan kontur | `terrain-relief` | DEM, hillshade, contours, slope |
| Medan dan peta | Konversi koordinat dan ukur jarak | `coordinate-transform` | EPSG, UTM, TM-3, GeoJSON |
| Medan dan peta | Seimbangkan galian dan timbunan lahan | `site-grading` | DEM, earthwork, cut and fill |
| Medan dan peta | Klasifikasi tutupan lahan dari NDVI | `vegetation-index` | NDVI, remote sensing, Sentinel-2 |
| Air | Simulasi banjir sungai | `flood-inundation` | 2D, shallow water, animation, DEM |
| Air | Delineasi DAS dan sungainya | `watershed` | D8, Strahler, Kirpich, rational method |
| Air | Turunkan kurva IDF dari data hujan | `idf-curves` | SNI 2415, Gumbel, Mononobe, statistics |
| Air | Hitung banjir dengan hidrograf Nakayasu | `nakayasu-hydrograph` | SNI 2415, unit hydrograph, SCS CN |
| Air | Dimensi saluran drainase | `drainage-channel` | Manning, open channel, Froude |
| Struktur | Desain portal gudang baja | `portal-frame` | FEM, SNI 1729, SNI 1727, steel |
| Struktur | Dimensi jembatan rangka Warren | `truss-bridge` | FEM, 3D, truss, SNI 1729 |
| Struktur | Lihat cara gedung bergetar | `modal-analysis` | dynamics, SNI 1726, eigenvalues, 3D |
| Struktur | Susun spektrum respons SNI 1726 | `sni-1726-spectrum` | SNI 1726, ELF, earthquake |
| Struktur | Guncang rangka dengan gempa | `time-history` | Newmark, dynamics, earthquake, animation |
| Struktur | Periksa kolom beton | `column-interaction` | SNI 2847, ACI 318, concrete |
| Kembaran digital | Pantau jembatan dengan sensor | `bridge-twin` | DTDL, SHM, MQTT, alerts |
| Kembaran digital | Deteksi kerusakan dari getaran | `vibration-damage` | FFT, Welch, SHM |
| Kembaran digital | Perkirakan umur lelah dari regangan | `rainflow-fatigue` | rainflow, Miner, EN 1993-1-9 |
| Jalan dan lalu lintas | Rancang jalan melintasi perbukitan | `road-alignment` | alignment, spiral, mass haul, 3D |
| Jalan dan lalu lintas | Simulasikan kendaraan di lampu lalu lintas | `traffic-simulation` | IDM, MOBIL, microsimulation, animation |
| Jalan dan lalu lintas | Atur waktu sinyal empat fase | `signal-timing` | Webster, HCM, intersection |
| Jalan dan lalu lintas | Temukan rute yang dipilih lalu lintas | `traffic-assignment` | Frank–Wolfe, BPR, equilibrium, network |
| Gambar CAD | Buat denah kolom sebagai DXF | `grid-plan` | DXF, AutoCAD, layers, blocks |
| Gambar CAD | Ubah lantai BIM menjadi denah | `ifc-to-plan` | IFC, DXF, plan |
| Model bangunan | Buka bangunan IFC | `ifc-viewer` | IFC4, glTF, openBIM, Pset |
| Model bangunan | Temukan bentrok duct dan pipa | `clash-detection` | IFC, MEP, BVH, coordination |
| Model bangunan | Hitung volume beton | `quantity-takeoff` | QTO, IFC, AHSP, CSV |
| Model bangunan | Kueri model bangunan | `bim-query` | IFC, Pset, query |
| Matahari, angin, energi | Gambar lintasan matahari di atas tapak | `sun-path` | NOAA, solar, stereographic, 3D |
| Matahari, angin, energi | Kaji bayangan menara baru | `shadow-study` | shadows, sun hours, BVH, animation |
| Matahari, angin, energi | Alirkan angin di blok kota | `urban-wind` | LBM, CFD, comfort |
| Matahari, angin, energi | Periksa panas selubung bangunan (OTTV) | `ottv` | SNI 6389, energy, façade |
| Matahari, angin, energi | Nilai bangunan dengan GREENSHIP | `greenship` | GBC Indonesia, rating, certification |
| Matahari, angin, energi | Simulasikan ruangan selama setahun | `thermal-zone` | ISO 13790, energy, 8760 h |
| Satuan dan geometri | Konversi satuan teknik | `unit-converter` | units, SI, MKS, dimensions |
| Satuan dan geometri | Rata-rata hujan dengan poligon Thiessen | `thiessen-rainfall` | Voronoi, Delaunay, rainfall |
| Satuan dan geometri | Hitung penampang gelagar kotak | `section-properties` | polygon, inertia, extrusion, 3D |
| Bantuan AI | Tanyakan spesifikasi proyek Anda | `offline-rag` | RAG, BM25, offline |

Data medan, hujan, dan sensor pada contoh bersifat sintetis. Perhitungan untuk desain atau konstruksi wajib diverifikasi insinyur berlisensi.

## Menambah contoh

1. Buat satu berkas di `gallery/CivilEngineering.Gallery.Shared/Samples/<Bidang>/`. Nama berkas harus sama dengan nama kelas, karena berkas itu disematkan dan metode `Run`-nya menjadi isi tab Kode.
2. Tambahkan kelasnya ke `SampleCatalog.All`.
3. Jalankan pengujian. Setiap contoh dijalankan dengan nilai awal dan pada kedua ujung setiap masukan, dan semua teks diperiksa tersedia dalam dua bahasa.

```bash
dotnet test tests/CivilEngineering.Gallery.Shared.Tests
```

Teks seperti `"Area | Luas"` memuat bahasa Inggris dan Indonesia yang dipisahkan ` | `. Teks tanpa pemisah dipakai pada kedua bahasa.

```csharp
using CivilEngineering.Hydrology.Runoff;

namespace CivilEngineering.Gallery.Shared.Samples.Hydrology;

public sealed class RationalMethodSample : Sample
{
    public override string Id => "rational-method";
    public override SampleCategory Category => SampleCategory.Hydrology;
    public override LocalizedText Title => "Estimate peak runoff | Perkirakan limpasan puncak";
    public override LocalizedText Summary => "Peak discharge of a small catchment. | Debit puncak DAS kecil.";
    public override LocalizedText About => "Q = 0.278·C·I·A for small catchments. | Q = 0,278·C·I·A untuk DAS kecil.";
    public override IReadOnlyList<string> Tags => ["rational method"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("area", "Area | Luas", 1.2, 0.1, 3, 0.1, "km²"),
        new NumberParameter("intensity", "Intensity | Intensitas", 60, 10, 200, 5, "mm/h | mm/jam"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double[] c = [0.2, 0.4, 0.6, 0.8];
        double[] q = [.. c.Select(x => RationalMethod.PeakDischarge(x, p.Number("intensity"), p.Number("area")))];
        return new SampleResult()
            .Metrics(new Metric("Peak for C = 0.6 | Puncak untuk C = 0,6", q[2], 1, "m³/s"))
            .Chart("Peak discharge | Debit puncak", "C", "Q (m³/s)", [new("Q", c, q, SeriesStyle.LinePoints)]);
    }
}
```

`Run` harus deterministik dan aman dipanggil dari banyak thread. Hasilnya adalah `SampleResult` yang tersusun dari blok berikut:

| Metode | Menampilkan |
|---|---|
| `Metrics` | Angka utama, dapat disertai status (baik, peringatan, kritis) |
| `Table` | Baris terformat; kolom angka rata kanan |
| `Chart`, `Bars` | Seri garis, area, tangga, dan titik; batang berkelompok atau bertumpuk |
| `Svg`, `Image` | Gambar teknik, atau PNG dengan skala warnanya |
| `Model` | Scene 3D sebagai GLB, dengan posisi kamera dan legenda |
| `Map` | Fitur GeoJSON, dapat di atas citra |
| `Note` | Teks Markdown |
| `File` | Berkas unduhan |
| `Add(new AnimationBlock(…))` | Bingkai berisi bentuk atau citra dengan kontrol putar |

## Memperbarui gambar

Jalankan galeri web, lalu jalankan skrip tangkapan. Skrip memerlukan Python dengan `playwright` dan `pillow`.

```bash
python gallery/CivilEngineering.Gallery.Web/scripts/capture.py thumbnails      # gambar pada kartu
python gallery/CivilEngineering.Gallery.Web/scripts/capture.py screenshots     # docs/screenshots/web-*.png
```
