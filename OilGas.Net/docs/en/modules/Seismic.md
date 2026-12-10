# OilGas.Seismic

## Overview

`OilGas.Seismic` (namespace `OilGas.Seismic`) provides seismic processing and interpretation algorithms that operate on contiguous `float[]` sections ([trace][sample]) and on `SeismicVolume` cubes from `OilGas.Exploration`. Everything is pure managed code with its own radix-2 FFT; trace-independent operations run with `Parallel.For`.

## Features

- **Wavelets** — Ricker, Ormsby (trapezoid band-pass), Klauder (Vibroseis sweep autocorrelation, simplified), constant phase rotation.
- **Synthetic seismograms and well tie** — acoustic impedance from DT/RHOB, reflection coefficients, depth→time resampling, convolution, time-depth relations from checkshots or sonic integration, checkshot drift calibration, bulk-shift correlation.
- **Processing** — AGC (O(n) running RMS), zero-phase FFT band-pass, RMS/max normalization, amplitude spectrum and dominant frequency.
- **Velocity analysis** — NMO correction with stretch mute, CMP stack, semblance spectrum (Taner & Koehler), automatic semblance picking, Dix interval velocity and inverse Dix.
- **Kirchhoff time migration 2D** (post-stack diffraction summation with obliquity, spreading and ρ-filter).
- **Attributes** — Hilbert transform, instantaneous amplitude/phase/frequency, RMS amplitude (sliding and horizon window), semblance coherence on 2D sections and 3D volumes (fault detection).
- **Horizon auto-tracking** — from a seed point, follows a peak or trough with waveform cross-correlation in 2D sections; quality-guided (priority-queue) tracking in 3D volumes; sub-sample parabolic refinement.
- **Depth conversion** — average, linear V0 + kz and layered interval-velocity models; horizon, trace and section conversion; V0/k fitting.
- **`SyntheticSeismic`** — convolutional-model 2D sections (dipping reflectors, anticline, fault), 3D volumes and CMP gathers for demos and tests.

## Quick start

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

## Key API

| Type / member | Purpose |
|---|---|
| `Fft.Transform(re, im, inverse)`, `Fft.Forward`, `Fft.NextPow2`, `Fft.ApplyZeroPhaseFilter` | Radix-2 FFT |
| `Wavelets.Ricker / Ormsby / Klauder / RotatePhase / TimeAxisMs` | Wavelets |
| `Reflectivity.ImpedanceFromLogs / Coefficients / ToTime`, `Convolution.Full / Same / Correlation` | Convolutional model |
| `TimeDepthRelation.FromCheckshots / FromSonic`, `TwtAtDepth`, `DepthAtTwt`, `CalibrateTo`, `IntervalVelocity` | Time-depth |
| `WellTie.Synthetic(...)` → `SyntheticSeismogram`, `WellTie.BestShift` | Well tie |
| `Processing.Agc / Bandpass / NormalizeRms / NormalizeMax / AmplitudeSpectrum / AverageSpectrum / DominantFrequency` | Processing |
| `CmpGather`, `VelocityAnalysis.NmoCorrect / Stack / Semblance / PickSemblance / VelocityFunction / Dix / RmsFromInterval` | Velocity |
| `Migration.KirchhoffTime2D(...)`, `Migration.RhoFilter` | Migration |
| `Attributes.Hilbert / InstantaneousAmplitude / InstantaneousPhase / InstantaneousFrequency / RmsAmplitude / RmsInWindow / Coherence2D / Coherence3D` | Attributes |
| `HorizonTracker.Track2D(...)`, `HorizonTracker.Track3D(...)` → `HorizonGrid` | Horizon tracking |
| `AverageVelocityModel`, `LinearVelocityModel`, `IntervalVelocityModel`, `DepthConversion.HorizonToDepth / TraceToDepth / SectionToDepth / FitLinearModel` | Depth conversion |
| `SyntheticSeismic.Section2D / Volume3D / Gather` | Synthetic data |

**Simplifications:** Kirchhoff migration has no operator anti-aliasing and uses straight-ray RMS velocities; the Klauder wavelet ignores sweep tapers.

## References

- Yilmaz, Ö. (2001). *Seismic Data Analysis*, Vols. I–II. SEG.
- Taner, M.T. & Koehler, F. (1969). Velocity spectra — digital computer derivation and applications of velocity functions. *Geophysics* 34(6).
- Dix, C.H. (1955). Seismic velocities from surface measurements. *Geophysics* 20(1).
- Schneider, W.A. (1978). Integral formulation for migration in two and three dimensions. *Geophysics* 43(1).
- Taner, M.T., Koehler, F. & Sheriff, R.E. (1979). Complex seismic trace analysis. *Geophysics* 44(6).
- Marfurt, K.J. et al. (1998). 3-D seismic attributes using a semblance-based coherency algorithm. *Geophysics* 63(4).
- Ricker, N. (1953); Ormsby, J.F.A. (1961); Klauder, J.R. et al. (1960) — wavelets.
- Cooley, J.W. & Tukey, J.W. (1965). An algorithm for the machine calculation of complex Fourier series. *Math. Comp.* 19.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
