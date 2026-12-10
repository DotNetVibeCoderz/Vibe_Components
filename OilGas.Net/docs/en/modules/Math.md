# OilGas.Math

Numerical toolkit used across the domain libraries. The package is `OilGas.Math`; the namespace is
**`OilGas.Numerics`**, so it never shadows `System.Math` inside `OilGas.*` code.

## Features
- **Linear algebra**: contiguous row-major `Matrix`, LU with partial pivoting, determinant, inverse, least squares,
  Thomas tridiagonal solver (stack-allocated for n ≤ 1024), operator-based conjugate gradient.
- **Root finding**: Brent, Newton (analytic or numeric derivative), bracket expansion, closed-form cubic roots (used by cubic EOS).
- **Optimisation**: golden section, bounded Nelder-Mead, Levenberg-Marquardt nonlinear least squares, particle swarm.
- **Interpolation & integration**: linear, bilinear, natural cubic spline, trapezoid, cumulative trapezoid, adaptive Simpson.
- **Statistics**: SIMD-accelerated mean/min/max (`System.Numerics.Tensors`), percentiles with the oilfield **P90/P50/P10**
  convention, regression, polynomial fit, R², RMSE, histogram, normal CDF.
- **Kalman filter**: general linear filter and a constant-velocity scalar smoother for SCADA signals.
- **Distributions** for Monte Carlo: constant, uniform, normal, log-normal (from P90/P10), triangular.

## Quick start
```csharp
using OilGas.Numerics;

var fit = Optimize.LevenbergMarquardt((t, p) => p[0] * Math.Exp(-p[1] * t), timeDays, rates, [1000, 0.01]);
double qi = fit.X[0], d = fit.X[1];

var (p90, p50, p10) = Stats.ProbabilisticRange(LogNormalDist.FromP90P10(50, 200).Sample(new Random(1), 100_000));
double[] smooth = KalmanFilter.Smooth(noisyPressure, processNoise: 1e-4, measurementNoise: 4);
double[] z = Roots.Cubic(a2, a1, a0);
```

## Key API
| Type | Purpose |
|---|---|
| `Matrix`, `LU`, `Solvers` | Dense linear algebra, tridiagonal and CG solvers |
| `Roots` | Brent, Newton, bracketing, cubic |
| `Optimize` | Golden section, Nelder-Mead, Levenberg-Marquardt, particle swarm |
| `Interp`, `CubicSpline` | Interpolation and integration |
| `Stats`, `LinearFit` | Statistics and regression |
| `KalmanFilter` | State estimation and smoothing |
| `Distribution` + subclasses | Monte Carlo sampling |

## References
Press et al., *Numerical Recipes* (3rd ed.); Brent (1973); Nelder & Mead (1965); Marquardt (1963); Kalman (1960).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
