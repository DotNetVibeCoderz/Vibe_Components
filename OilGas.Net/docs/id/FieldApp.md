# OilGas.FieldApp: aplikasi lapangan .NET MAUI

`apps/OilGas.FieldApp` adalah aplikasi .NET MAUI untuk operator dan engineer yang bekerja dengan tablet atau ponsel. Tampilannya mengikuti gaya HMI ISA-101 milik Gallery yang disesuaikan untuk layar sentuh:
- permukaan abu-abu konsol dan *faceplate* yang timbul;
- Barlow Condensed untuk judul dan IBM Plex Mono untuk angka;
- amber untuk perhatian dan merah untuk kondisi kritis, tanpa warna lain;
- target sentuh minimal 48 dp.

Setiap header halaman memiliki pita stratigrafi, yaitu warna domain tersebut pada kolom kedalaman Gallery.

![Status lapangan, ponsel](../images/fieldapp-home-phone.png)

## Halaman

| Tab | Fungsi | API OilGas.Net |
|---|---|---|
| **Field** (`FA-01`) | Menampilkan alarm aktif lebih dulu: chip prioritas, tag, pesan, serta tombol **ACK** / **ACK ALL**. Di bawahnya ada tile KPI (bar status hanya muncul bila KPI abnormal) dan daftar sumur beserta kondisinya. Ketuk sebuah sumur untuk membuka halaman detailnya. Halaman diperbarui otomatis setiap 3 detik. | `LiveField` → `DigitalTwin.DemoOilfield`, `AlarmEngine.Acknowledge` |
| **Detail sumur** (`WL-xx`) | 11 pembacaan langsung (WHP, laju alir, frekuensi ESP, arus, tekanan *intake*, suhu motor, getaran) dan tren 30 menit | `Historian.ReadPlot` → `Visualization.Chart` → `Microsoft.Maui.Graphics` |
| **Rounds** (`OR-02`) | Daftar periksa per peralatan (4 sumur ESP, separator, kompresor, pipa ekspor). Setiap titik memiliki batas LL/L/H/HH dan menampilkan nilai DCS langsung di samping isian. Pembacaan di luar L/H berwarna **amber**; di luar LL/HH berwarna **merah**. **Complete round** menyimpan ronde ke `rounds.json` di `FileSystem.AppDataDirectory` dan membuat *work order* korektif untuk setiap pembacaan abnormal. | `AssetManagement.WorkOrderManager.Create` (prioritas High untuk pembacaan kritis, Medium untuk perhatian) |
| **Calculators** (`CA-100`) | Berjalan offline. Tekanan hidrostatik dan *kill mud weight* (beserta ICP/FCP, MAASP dan jenis influks), titik operasi nodal, suhu pembentukan hidrat beserta dosis metanol, faktor-Z gas (DAK dan Hall-Yarborough, koreksi gas asam Wichert-Aziz), dan konverter satuan. Di tablet, input dan hasil ditampilkan berdampingan. | `Drilling.WellControl`, `Hydraulics.Hydrostatic`, `Production.WellSystem`, `FlowAssurance.Hydrate`/`HydrateInhibition`, `Thermo.GasPvt.ZFactor`, `Core.Units.U` |

![Status lapangan, tablet](../images/fieldapp-home-tablet.png)
![Ronde operator dengan pembacaan di luar batas](../images/fieldapp-rounds.png)
![Kalkulator offline](../images/fieldapp-calculators.png)
![Detail sumur dengan tren historian](../images/fieldapp-well.png)

**Grafik.** MAUI tidak memiliki tampilan SVG bawaan. Karena itu aplikasi menggambar model `OilGas.Visualization.Chart` yang sama dengan yang dirender Gallery ke SVG, memakai `Microsoft.Maui.Graphics` (`Controls/ChartView.cs`) dan palet `ChartTheme.Hmi`. Cara ini tidak memerlukan WebView, bekerja offline dan berperilaku sama di semua platform.

**Sumber data.** `Services/FieldService.cs` membungkus `LiveField` yang berjalan di dalam proses:
- melakukan pemanasan selama 10 menit simulasi;
- lalu memajukan waktu lapangan 60 detik setiap 3 detik.

Pada implementasi produksi, `FieldService` diganti dengan klien API historian atau *twin* milik fasilitas, dengan anggota yang sama.

## Build dan menjalankan

Proyek menargetkan `net10.0-android` dan, di Windows, `net10.0-windows10.0.19041.0`. Build Windows bersifat *unpackaged* (`WindowsPackageType=None`).

```bash
# Desktop Windows (juga dipakai untuk tangkapan layar)
dotnet build apps/OilGas.FieldApp -f net10.0-windows10.0.19041.0
apps/OilGas.FieldApp/bin/Debug/net10.0-windows10.0.19041.0/win-x64/OilGas.FieldApp.exe \
    --page home|rounds|calc|well [--fault CompressorTrip] [--size 480x1000] [--screenshot out.png]

# Android (memerlukan workload maui-android, Android SDK dan JDK 17+)
dotnet build apps/OilGas.FieldApp -f net10.0-android -p:AndroidSdkDirectory="C:\Program Files (x86)\Android\android-sdk"
```

`--screenshot` mengambil gambar jendela dengan `VisualElement.CaptureAsync` lalu menutup aplikasi. `--fault` menyuntikkan sebuah `DemoScenario` sehingga jalur alarm terlihat.

**Kebutuhan:**
- workload `maui-android` (ditambah `maui-windows` di Windows);
- untuk Android, Android SDK (platform API 36) dan JDK; atur `AndroidSdkDirectory` atau `ANDROID_HOME`.

iOS dan Mac Catalyst tidak ditargetkan.

**Sudah diverifikasi:**
- Kedua target berhasil di-build.
- Aplikasi Windows berjalan, dan tangkapan layar di atas berasal darinya.
- Keempat kalkulator juga diperiksa tanpa UI terhadap library-nya.
- APK Android berhasil di-build (`net.gravicode.oilgas.fieldapp-Signed.apk`), tetapi belum dijalankan di perangkat atau emulator pada tahap ini.

## Berkas
- `App.cs`: opsi peluncuran, Shell (tab Field / Rounds / Calculators ditambah rute `well`), pengambilan tangkapan layar.
- `Hmi.cs`: token HMI dan helper C# markup (header dengan pita stratigrafi, *eyebrow* tag, *faceplate*, tile KPI, tombol sentuh).
- `Services/`: `FieldService` (lapangan langsung, *acknowledge*, tren, *work order*), `Rounds.cs` (model daftar periksa, evaluasi batas, penyimpanan JSON dengan serialisasi *source-generated*), `Calculators.cs`.
- `Pages/`: `HomePage`, `WellPage`, `RoundsPage`, `CalculatorsPage`.
- `Resources/Fonts`: Barlow Condensed dan IBM Plex (SIL OFL; lihat `FONTS-LICENSE.txt`). Font ini juga dipakai XR viewer.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
