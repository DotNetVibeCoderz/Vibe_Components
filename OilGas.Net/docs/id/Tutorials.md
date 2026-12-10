# Tutorial

Kode lengkap setiap tutorial ada di [versi bahasa Inggris](../en/Tutorials.md). Kodenya sama persis; berikut
penjelasan alurnya dalam Bahasa Indonesia.

## 1. Dari log ke cadangan ke peramalan
1. **Petrofisika:** `LasReader.Read` membaca `well-A1.las`, lalu `PetrophysicalWorkflow.Run` dengan
   `SaturationModel.Indonesia` (cocok untuk pasir serpihan di cekungan Indonesia) menghasilkan net pay, porositas, dan Sw rata-rata.
2. **Volumetrik probabilistik:** hasil petrofisika menjadi input distribusi `Volumetrics.MonteCarlo`, lalu
   `Volumetrics.Categorize` menghasilkan cadangan 1P/2P/3P gaya PRMS.
3. **Peramalan:** `ArpsDecline.Hyperbolic` + `ProductionForecast.Generate` dengan faktor uptime dan batas ekonomi.

## 2. Simulasi waterflood dengan solver Rust
1. Implementasikan `IPressureSolver` yang memanggil `NativeReservoir.SolveCsr` (PCG di Rust).
2. Bangun `CartesianGrid`, `RockProperties`, dan `BlackOilPvt`, lalu satu injektor dan satu produser (`SimWell`).
3. Simpan `OilInPlaceStb` **sebelum** simulasi (OOIP awal), jalankan `Run`, lalu hitung faktor perolehan.

## 3. Lapangan digital live dalam 15 baris
1. `DemoOilfield.Create` merangkai simulator SCADA, alarm ISA-18.2, historian, digital twin, detektor anomali, dan work order otomatis.
2. Langganan `Twin.AnomalyDetected` dan `AlarmRaisedEvent` di `EventBus`.
3. `InjectFault(DemoScenario.EspDegradation)` lalu `StepAsync` berulang. Amati anomali, alarm, dan work order yang terbentuk.
4. Untuk peralatan nyata, ganti simulator dengan `ModbusDriver`, `MqttDriver`, atau `OpcUaDriver`.

## 4. Copilot rekayasa dengan tool sendiri
1. `CopilotTools.CreateDefault()` sudah berisi tool risiko ESP, optimasi ROP, permeabilitas, dan peramalan Arps.
2. Tambahkan tool sendiri dengan `tools.Register(nama, deskripsi, skemaJson, handler)`.
3. `OilGasCopilot.AskAsync` akan memanggil tool secara otomatis bila input yang diperlukan tersedia.
   Sudah diuji dengan Azure OpenAI `gpt-5-mini`.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
