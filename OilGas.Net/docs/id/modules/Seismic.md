# OilGas.Seismic

## Ringkasan

`OilGas.Seismic` (namespace `OilGas.Seismic`) menyediakan algoritma pemrosesan dan interpretasi seismik yang bekerja pada penampang `float[]` kontigu ([trace][sampel]) dan kubus `SeismicVolume` dari `OilGas.Exploration`. Seluruhnya merupakan kode managed murni dengan implementasi FFT radix-2 sendiri; operasi yang independen per trace dijalankan paralel dengan `Parallel.For`.

## Fitur

- **Wavelet** — Ricker, Ormsby (band-pass trapesium), Klauder (autokorelasi sweep Vibroseis, disederhanakan), rotasi fase konstan.
- **Seismogram sintetis dan well tie** — impedansi akustik dari DT/RHOB, koefisien refleksi, resampling kedalaman→waktu, konvolusi, hubungan waktu-kedalaman dari checkshot atau integrasi sonik, kalibrasi drift checkshot, korelasi pergeseran waktu (bulk shift).
- **Pemrosesan** — AGC (RMS berjalan O(n)), filter band-pass fase-nol berbasis FFT, normalisasi RMS/maksimum, spektrum amplitudo dan frekuensi dominan.
- **Analisis kecepatan** — koreksi NMO dengan stretch mute, stack CMP, spektrum semblance (Taner & Koehler), picking semblance otomatis, kecepatan interval Dix dan Dix terbalik.
- **Migrasi waktu Kirchhoff 2D** (penjumlahan difraksi post-stack dengan faktor obliquity, spreading dan ρ-filter).
- **Atribut** — transformasi Hilbert, amplitudo/fase/frekuensi sesaat, amplitudo RMS (jendela geser dan jendela horizon), koherensi semblance pada penampang 2D dan volume 3D (deteksi sesar).
- **Auto-tracking horizon** — dari titik seed mengikuti peak atau trough dengan korelasi silang bentuk gelombang pada penampang 2D; tracking berbasis kualitas (priority queue) pada volume 3D; penghalusan sub-sampel parabolik.
- **Konversi kedalaman** — model kecepatan rata-rata, linear V0 + kz dan kecepatan interval berlapis; konversi horizon, trace dan penampang; fitting V0/k.
- **`SyntheticSeismic`** — penampang 2D model konvolusi (reflektor miring, antiklin, sesar), volume 3D dan gather CMP untuk demo dan pengujian.

## Mulai cepat

```csharp
using OilGas.Exploration;
using OilGas.Seismic;

// Load a 2D line into a contiguous [trace][sample] array
using var segy = new SegyReader("samples/data/synthetic-2d.sgy");
int nt = (int)segy.TraceCount, ns = segy.SamplesPerTrace; double dt = segy.SampleIntervalMs;
float[] section = segy.ReadTraces(0, nt);

// Processing
Processing.Bandpass(section, ns, dt, 5, 10, 50, 70);
float[] display = (float[])section.Clone();
Processing.Agc(display, ns, windowSamples: 125);
var (freq, amp) = Processing.AmplitudeSpectrum(section.AsSpan(60 * ns, ns), dt);
Console.WriteLine($"Dominant frequency {Processing.DominantFrequency(freq, amp):F1} Hz");

// Attributes
float[] envelope = Attributes.InstantaneousAmplitude(section.AsSpan(60 * ns, ns));
float[] coherence = Attributes.Coherence2D(section, nt, ns, halfTraces: 1, halfWindow: 4);

// Horizon auto-tracking from a seed (trace 0, sample 180)
double[] picks = HorizonTracker.Track2D(section, nt, ns, seedTrace: 0, seedSample: 180,
    new HorizonTrackingOptions(HorizonEvent.Peak, SearchWindow: 3, CorrelationHalfWindow: 5, MinCorrelation: 0.6));

// Depth conversion with V(z) = V0 + kz
var model = new LinearVelocityModel(V0Mps: 1800, KPerSecond: 0.5);
double[] depth = DepthConversion.HorizonToDepth(picks.Select(p => p * dt).ToArray(), model);

// Synthetic seismogram (well tie) from sonic (µs/m) and density
double[] z = Enumerable.Range(0, 801).Select(i => 1000 + 0.5 * i).ToArray();
double[] dtSonic = z.Select(d => d < 1200 ? 400.0 : 300.0).ToArray();
double[] rhob = z.Select(d => d < 1200 ? 2.30 : 2.50).ToArray();
SyntheticSeismogram syn = WellTie.Synthetic(z, dtSonic, rhob, Wavelets.Ricker(30, 2), dtMs: 2, startTwtMs: 800);

// Velocity analysis on a CMP gather
var offsets = Enumerable.Range(0, 30).Select(i => 50.0 + 100 * i).ToArray();
CmpGather gather = SyntheticSeismic.Gather(offsets, [(600, 2200, 1.0), (1200, 2800, -0.8)]);
double[] vels = Enumerable.Range(0, 61).Select(i => 1500.0 + 50 * i).ToArray();
double[] semblance = VelocityAnalysis.Semblance(gather, vels, halfWindowSamples: 2);
var vpicks = VelocityAnalysis.PickSemblance(semblance, vels, gather.SampleIntervalMs);
var stack = VelocityAnalysis.Stack(VelocityAnalysis.NmoCorrect(gather,
    VelocityAnalysis.VelocityFunction(vpicks, gather.SampleCount, gather.SampleIntervalMs)));
double[] vint = VelocityAnalysis.Dix(vpicks.Select(p => p.TimeMs).ToArray(), vpicks.Select(p => p.VelocityMps).ToArray());

// Post-stack Kirchhoff time migration
float[] migrated = Migration.KirchhoffTime2D(section, nt, ns, traceSpacingM: 12.5, dtMs: dt, velocityMps: 2200, apertureTraces: 40);
Console.WriteLine($"{envelope.Length} {coherence.Length} {depth.Length} {syn.Trace.Length} {stack.Length} {vint.Length} {migrated.Length}");
```

## API Utama

| Tipe / anggota | Kegunaan |
|---|---|
| `Fft.Transform(re, im, inverse)`, `Fft.Forward`, `Fft.NextPow2`, `Fft.ApplyZeroPhaseFilter` | FFT radix-2 |
| `Wavelets.Ricker / Ormsby / Klauder / RotatePhase / TimeAxisMs` | Wavelet |
| `Reflectivity.ImpedanceFromLogs / Coefficients / ToTime`, `Convolution.Full / Same / Correlation` | Model konvolusi |
| `TimeDepthRelation.FromCheckshots / FromSonic`, `TwtAtDepth`, `DepthAtTwt`, `CalibrateTo`, `IntervalVelocity` | Waktu-kedalaman |
| `WellTie.Synthetic(...)` → `SyntheticSeismogram`, `WellTie.BestShift` | Well tie |
| `Processing.Agc / Bandpass / NormalizeRms / NormalizeMax / AmplitudeSpectrum / AverageSpectrum / DominantFrequency` | Pemrosesan |
| `CmpGather`, `VelocityAnalysis.NmoCorrect / Stack / Semblance / PickSemblance / VelocityFunction / Dix / RmsFromInterval` | Kecepatan |
| `Migration.KirchhoffTime2D(...)`, `Migration.RhoFilter` | Migrasi |
| `Attributes.Hilbert / InstantaneousAmplitude / InstantaneousPhase / InstantaneousFrequency / RmsAmplitude / RmsInWindow / Coherence2D / Coherence3D` | Atribut |
| `HorizonTracker.Track2D(...)`, `HorizonTracker.Track3D(...)` → `HorizonGrid` | Tracking horizon |
| `AverageVelocityModel`, `LinearVelocityModel`, `IntervalVelocityModel`, `DepthConversion.HorizonToDepth / TraceToDepth / SectionToDepth / FitLinearModel` | Konversi kedalaman |
| `SyntheticSeismic.Section2D / Volume3D / Gather` | Data sintetis |

**Penyederhanaan:** migrasi Kirchhoff belum memakai anti-aliasing operator dan menggunakan kecepatan RMS sinar lurus; wavelet Klauder mengabaikan taper sweep.

## Referensi

- Yilmaz, Ö. (2001). *Seismic Data Analysis*, Vols. I–II. SEG.
- Taner, M.T. & Koehler, F. (1969). Velocity spectra — digital computer derivation and applications of velocity functions. *Geophysics* 34(6).
- Dix, C.H. (1955). Seismic velocities from surface measurements. *Geophysics* 20(1).
- Schneider, W.A. (1978). Integral formulation for migration in two and three dimensions. *Geophysics* 43(1).
- Taner, M.T., Koehler, F. & Sheriff, R.E. (1979). Complex seismic trace analysis. *Geophysics* 44(6).
- Marfurt, K.J. et al. (1998). 3-D seismic attributes using a semblance-based coherency algorithm. *Geophysics* 63(4).
- Ricker, N. (1953); Ormsby, J.F.A. (1961); Klauder, J.R. et al. (1960) — wavelets.
- Cooley, J.W. & Tukey, J.W. (1965). An algorithm for the machine calculation of complex Fourier series. *Math. Comp.* 19.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
