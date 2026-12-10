# Alat baris perintah `oilgas`

```bash
dotnet tool install -g OilGas.Cli      # atau: dotnet run --project tools/OilGas.Cli -- <perintah>
oilgas --help
```

| Perintah | Kegunaan | Contoh |
|---|---|---|
| `info` | Versi, runtime, status mesin Rust, kredit | `oilgas info` |
| `units convert` / `units list` | Konversi satuan | `oilgas units convert 1 bbl m3` |
| `pvt` | Tabel PVT black-oil | `oilgas pvt --api 32 --gor 450 --temp 180 --csv` |
| `nodal` | Analisis nodal + sensitivitas tubing | `oilgas nodal --pr 3200 --pi 1.8` |
| `decline <csv>` | Fitting Arps + EUR dari `time_days,rate` | `oilgas decline produksi.csv --limit 20` |
| `las info` / `las interpret` | Statistik LAS / petrofisika dan ringkasan pay | `oilgas las interpret sumur.las --sw-model Indonesia` |
| `segy <file>` | Header dan geometri SEG-Y | `oilgas segy survei.sgy` |
| `survey` | Rencana lintasan sumur | `oilgas survey --horizontal --tvd 8000 --disp 3500` |
| `volumetrics` | STOIIP Monte Carlo dan 1P/2P/3P | `oilgas volumetrics --area-p90 600 --area-p10 1800` |
| `hydrate` | Suhu hidrat dan dosis inhibitor | `oilgas hydrate --p 1500 --t 40 --inhibitor MEG` |
| `pipeline gas` / `pipeline integrity` | Profil pipa gas / MAOP + B31G | `oilgas pipeline gas --length 120 --q 6` |
| `refinery` | Simulasi kilang untuk satu crude | `oilgas refinery --crude Minas` |
| `field` | Menjalankan lapangan digital simulasi | `oilgas field --hours 3 --fault PipelineLeak` |
| `copilot "<pertanyaan>"` | Bertanya ke copilot LLM | `oilgas copilot "Risiko ESP pada vibrasi 7 mm/s?"` |
| `native bench` | Benchmark Rust vs managed | `oilgas native bench --size 160` |
| `deck run` / `deck convert` | Menjalankan / menormalkan deck Eclipse/OPM | `oilgas deck run SPE1.DATA` |
| `opcua serve` / `opcua browse` | Server OPC UA lapangan simulasi / browse server | `oilgas opcua browse opc.tcp://localhost:4840` |

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
