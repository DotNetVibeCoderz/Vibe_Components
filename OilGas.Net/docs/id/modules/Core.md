# OilGas.Core

Fondasi bagi semua paket OilGas.Net lainnya: satuan ukur, konstanta fisika, event bus domain, sistem plugin,
time series yang hemat memori, dan serialisasi JSON.

## Fitur
- **Satuan ukur**: ±80 satuan SI dan lapangan migas dalam 22 dimensi (bbl, scf, Mcf/d, psia, ppg, mD, cP, °F/°R, …),
  alias gaya LAS (`M`, `F`, `psia`, `STB`), konversi dengan pengecekan dimensi, serta konversi span in-place dengan FMA.
- **`Quantity`**: nilai immutable yang disimpan dalam SI dengan keamanan dimensi (`3000.0.Psi() + 10.0.Bar()`).
- **Konstanta**: konstanta gas (SI dan satuan lapangan), kondisi standar, konstanta Darcy dan aliran radial.
- **`EventBus`**: publish/subscribe yang thread-safe dengan dispatch ke tipe dasar dan interface, handler sinkron maupun async.
- **Plugin**: `IOilGasPlugin` + `PluginHost` dengan registri kalkulator dan pemuatan `AssemblyLoadContext` yang terisolasi.
- **`TimeSeries`**: penyimpanan struct-of-arrays, pencarian biner, interpolasi linear, slicing, resampling, dan agregat
  (rata-rata, min, maks, jumlah, hitungan, pertama, terakhir, rata-rata berbobot waktu).
- **Serialisasi**: `JsonSerializerOptions` bersama dan `CoreJsonContext` hasil source generator yang aman untuk AOT.
- **Branding**: `OilGasInfo` berisi nama produk, versi, dan baris kredit dalam bahasa Inggris dan Indonesia.

## Mulai cepat
```csharp
using OilGas.Core.Data;
using OilGas.Core.Events;
using OilGas.Core.Units;

double bar = U.Convert(3000, U.Psi, U.Bar);                       // 206,84
var whp = 1450.0.Psi() + 5.0.Bar();
Console.WriteLine(whp.ToString(U.Psi));                           // 1522.52 psi

var ts = new TimeSeries("WHP", "psi");
var t0 = DateTime.UtcNow;
for (int i = 0; i < 600; i++) ts.Add(t0.AddSeconds(i), 1450 + Math.Sin(i / 30.0) * 20);
var per5menit = ts.Resample(TimeSpan.FromMinutes(5), Aggregate.TimeWeightedAverage);
```

## API utama
| Tipe | Kegunaan |
|---|---|
| `U` | Katalog satuan, `Parse`, `TryParse`, `Convert` (skalar dan span) |
| `Unit`, `Dimension`, `Quantity` | Definisi satuan, enum dimensi, nilai yang aman dimensi |
| `Constants` | Konstanta fisika dan lapangan migas |
| `EventBus`, `DomainEvent` | Event domain di dalam proses |
| `IOilGasPlugin`, `PluginHost` | Kontrak dan host plugin |
| `TimeSeries`, `Sample`, `Aggregate` | Penyimpanan dan analitik time series |
| `OilGasJson`, `CoreJsonContext` | Opsi JSON dan konteks source-generated |
| `Guard` | Validasi input rekayasa |

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
