# OilGas.Math

Perangkat numerik yang dipakai oleh semua library domain. Nama paketnya `OilGas.Math`, sedangkan namespace-nya
**`OilGas.Numerics`** agar tidak menutupi `System.Math` di dalam kode `OilGas.*`.

## Fitur
- **Aljabar linear**: `Matrix` row-major yang kontigu, LU dengan partial pivoting, determinan, invers, kuadrat terkecil,
  solver tridiagonal Thomas (alokasi stack untuk n ≤ 1024), dan conjugate gradient berbasis operator.
- **Pencarian akar**: Brent, Newton (turunan analitik atau numerik), perluasan bracket, akar kubik bentuk tertutup (untuk EOS kubik).
- **Optimasi**: golden section, Nelder-Mead dengan batas, kuadrat terkecil nonlinear Levenberg-Marquardt, particle swarm.
- **Interpolasi & integrasi**: linear, bilinear, natural cubic spline, trapesium, trapesium kumulatif, Simpson adaptif.
- **Statistik**: rata-rata/min/maks yang dipercepat SIMD (`System.Numerics.Tensors`), persentil dengan konvensi migas
  **P90/P50/P10**, regresi, fitting polinomial, R², RMSE, histogram, CDF normal.
- **Filter Kalman**: filter linear umum dan penghalus skalar constant-velocity untuk sinyal SCADA.
- **Distribusi** untuk Monte Carlo: konstan, uniform, normal, log-normal (dari P90/P10), triangular.

## Mulai cepat
```csharp
using OilGas.Numerics;

var fit = Optimize.LevenbergMarquardt((t, p) => p[0] * Math.Exp(-p[1] * t), waktuHari, laju, [1000, 0.01]);
var (p90, p50, p10) = Stats.ProbabilisticRange(LogNormalDist.FromP90P10(50, 200).Sample(new Random(1), 100_000));
double[] halus = KalmanFilter.Smooth(tekananBerNoise, processNoise: 1e-4, measurementNoise: 4);
```

## API utama
| Tipe | Kegunaan |
|---|---|
| `Matrix`, `LU`, `Solvers` | Aljabar linear padat, solver tridiagonal dan CG |
| `Roots` | Brent, Newton, bracketing, kubik |
| `Optimize` | Golden section, Nelder-Mead, Levenberg-Marquardt, particle swarm |
| `Interp`, `CubicSpline` | Interpolasi dan integrasi |
| `Stats`, `LinearFit` | Statistik dan regresi |
| `KalmanFilter` | Estimasi state dan smoothing |
| `Distribution` + turunannya | Sampling Monte Carlo |

## Referensi
Press dkk., *Numerical Recipes* (ed. 3); Brent (1973); Nelder & Mead (1965); Marquardt (1963); Kalman (1960).

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
