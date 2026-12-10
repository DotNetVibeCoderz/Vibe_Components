# TwinHub — digital twin terhosting (multi-lapangan, peran, HMI)

TwinHub menjalankan beberapa lapangan digital sekaligus sebagai server. Setiap lapangan berupa simulasi demo atau
lapangan yang terhubung ke driver Modbus / MQTT / OPC UA nyata. TwinHub menyediakan:

- REST API,
- hub SignalR yang mengalirkan snapshot dan alarm,
- HMI Blazor berbasis peran yang memakai token desain ISA-101 dari Gallery.

| | |
|---|---|
| Library | `src/OilGas.TwinServer`: hosting lapangan, autentikasi, API, hub, audit |
| Host | `apps/OilGas.TwinHub`: ASP.NET Core dengan API, SignalR dan HMI Blazor Server |
| Tes | `tests/OilGas.TwinServer.Tests`: 33 tes pada host Kestrel nyata di port loopback |
| Menjalankan | `dotnet run --project apps/OilGas.TwinHub` lalu buka http://localhost:5280 |

![Masuk](../images/twinhub-login.png)

## Arsitektur
- **`FieldRegistry`** adalah `IHostedService` yang memiliki satu `FieldHost` per lapangan.
- **`FieldHost`** menjalankan loop tick pada task latar belakangnya sendiri. Rantainya: scan → alarm ISA-18.2 →
  historian → twin → work order. Setiap tick ia menerbitkan snapshot.
- **`FieldRuntime`** ada dua jenis:
  - `DemoFieldRuntime` menjalankan `DemoOilfield` dalam waktu simulasi yang dipercepat;
  - `DriverFieldRuntime` men-scan driver Modbus/MQTT/OPC UA/Simulator secara real time.
- **Siklus hidup.** Semua lapangan start bersamaan dan berhenti dengan rapi saat shutdown. Admin dapat menghentikan
  atau menyalakan lapangan saat runtime.
- **Health check.** `/health` memberi status JSON per lapangan:

  | Status | Artinya |
  |---|---|
  | Healthy | semua lapangan aktif berjalan |
  | Degraded | ada lapangan yang starting, berhenti atau basi |
  | Unhealthy | ada lapangan yang faulted |

- **Pertahanan berlapis.** Setiap aksi pada `FieldHost` menerima `TwinActor` (user + peran) dan memeriksa ulang peran
  itu, di belakang policy HTTP/hub. HMI memanggil method yang sama.

## Konfigurasi
Bagian `TwinServer` di `appsettings.json`:
- `Fields[]`: `Id`, `Name`, `Kind` (`Demo`/`Drivers`), `WellCount`, `TickInterval`, `SimulatedStep`, `WarmUp`,
  `Envelope`, `Drivers[]` dan `Tags[]`. Contoh lengkap ada di [dokumen EN](../en/TwinHub.md#configuration-appsettingsjson-section-twinserver).
- **Lapangan driver** memakai penamaan tag demo (`WELL-01.WHP`…), sehingga graf twin, KPI dan safety envelope langsung
  terhubung.
- **Kunci tanda tangan.** Isi `TwinServer__Auth__SigningKey` (≥ 32 byte) lewat variabel lingkungan, jangan di repo.

## Peran
| Kemampuan | Viewer | Operator | Engineer | Admin |
|---|:-:|:-:|:-:|:-:|
| Membaca lapangan, snapshot, tren, alarm, envelope, work order, stream hub, preview guard | ✅ | ✅ | ✅ | ✅ |
| Ack/shelve alarm, menulis set-point dalam envelope, bertanya ke agen operasi | | ✅ | ✅ | ✅ |
| Mode Clamp, batas envelope, permissive, override, mode otonomi, work order, audit trail | | | ✅ | ✅ |
| Injeksi gangguan, start/stop lapangan, administrasi pengguna | | | | ✅ |

## Autentikasi
- **API.** `POST /api/auth/token` menghasilkan JWT HS256, diimplementasikan sendiri tanpa paket. Kirim sebagai
  `Authorization: Bearer`. Di `/api` hanya token bearer yang diterima.
- **HMI.** Cookie lewat `/login` (formulir SSR dengan antiforgery, `HttpOnly`, `SameSite=Strict`).
- **Hub.** `/hubs/twin` menerima `?access_token=` atau cookie HMI.
- **Penyimpanan pengguna.** `data/users.json` berisi hash PBKDF2-SHA256 dengan 210 000 iterasi.
  - Lima kali gagal masuk mengunci akun selama 5 menit.
  - Pengguna yang dinonaktifkan langsung kehilangan akses, termasuk token yang sudah ada.

Pengguna demo dibuat jika `users.json` belum ada:

| User | Kata sandi | Peran |
|---|---|---|
| `viewer` | `Viewer#2026` | Viewer |
| `operator` | `Operator#2026` | Operator |
| `engineer` | `Engineer#2026` | Engineer |
| `admin` | `Admin#2026` | Admin |

> Di luar lab, matikan `Auth:SeedDemoUsers`, ganti kata sandi dan konfigurasikan kunci tanda tangan.

## API, set-point dan hub
- **Daftar endpoint.** Ada di [dokumen EN](../en/TwinHub.md#rest-api) dan `GET /openapi/v1.json`.
- **Set-point.** Selalu melewati `ActionGuard` + `SafetyEnvelope`.
  - Mode `Check` (default) menolak nilai di luar envelope dengan HTTP 422 beserta alasannya.
  - Setiap permintaan dicatat di audit trail bersama nama pengguna.
- **Hub.** `JoinField(id)` lalu menerima pesan `snapshot` setiap tick dan `alarm` pada setiap perubahan status.

## HMI
- **Ringkasan lapangan.** Satu kartu per lapangan, dengan lampu status: abu-abu normal, amber peringatan, merah berkedip
  untuk alarm prioritas tinggi yang belum di-ack.

  ![Ringkasan](../images/twinhub-overview.png)

- **Dashboard lapangan.** Berisi KPI, sumur, alarm dengan Ack/Shelve sesuai peran, tren historian, anomali dan work
  order.
- **Panel set-point.** Menampilkan batas, langkah maksimum, interlock beserta nilai live-nya, dan keputusan guard.
  Untuk Viewer panel ini read-only.

  | Operator | Viewer |
  |---|---|
  | ![Operator](../images/twinhub-dashboard-operator.png) | ![Viewer](../images/twinhub-dashboard-viewer.png) |

- **Audit trail** (Engineer+) dan **Pengguna** (Admin).
- **Login otomatis.** Untuk screenshot ada `/account/dev-login`, khusus Development. Ia hanya aktif bila
  `TwinHub__EnableDevAutoLogin=true` dan permintaan datang dari loopback.

## Batasan
- OPC UA tanpa security dan MQTT tanpa TLS: jalankan di jaringan OT yang terisolasi.
- Agen operasi LLM hanya tersedia untuk lapangan demo.
- Audit trail berupa JSON lines tanpa segel anti-rusak.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
