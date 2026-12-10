namespace OilGas.Numerics;

/// <summary>Result of an optimization run.</summary>
public sealed record OptimizationResult(double[] X, double Value, int Iterations, bool Converged);

/// <summary>Derivative-free and least-squares optimizers.</summary>
public static class Optimize
{
    /// <summary>Golden-section search for the minimum of a unimodal function on [a, b].</summary>
    public static double GoldenSection(Func<double, double> f, double a, double b, double tol = 1e-8)
    {
        double gr = (System.Math.Sqrt(5) - 1) / 2;
        double c = b - gr * (b - a), d = a + gr * (b - a);
        double fc = f(c), fd = f(d);
        while (System.Math.Abs(b - a) > tol)
        {
            if (fc < fd) { b = d; d = c; fd = fc; c = b - gr * (b - a); fc = f(c); }
            else { a = c; c = d; fc = fd; d = a + gr * (b - a); fd = f(d); }
        }
        return (a + b) / 2;
    }

    /// <summary>Nelder-Mead simplex minimization with optional box bounds (by clamping).</summary>
    public static OptimizationResult NelderMead(Func<double[], double> f, double[] x0, double[]? step = null,
        double tol = 1e-9, int maxIter = 5000, double[]? lower = null, double[]? upper = null)
    {
        int n = x0.Length;
        var pts = new double[n + 1][];
        var vals = new double[n + 1];
        double[] Clamp(double[] x)
        {
            if (lower is null && upper is null) return x;
            for (int i = 0; i < n; i++)
            {
                if (lower is not null) x[i] = System.Math.Max(lower[i], x[i]);
                if (upper is not null) x[i] = System.Math.Min(upper[i], x[i]);
            }
            return x;
        }
        pts[0] = Clamp((double[])x0.Clone());
        vals[0] = f(pts[0]);
        for (int i = 0; i < n; i++)
        {
            var p = (double[])x0.Clone();
            double s = step?[i] ?? (p[i] != 0 ? 0.05 * p[i] : 0.00025);
            p[i] += s;
            pts[i + 1] = Clamp(p);
            vals[i + 1] = f(pts[i + 1]);
        }

        var idx = new int[n + 1];
        int it;
        for (it = 0; it < maxIter; it++)
        {
            for (int i = 0; i <= n; i++) idx[i] = i;
            Array.Sort(idx, (a, b) => vals[a].CompareTo(vals[b]));
            int best = idx[0], worst = idx[n], second = idx[n - 1];
            if (System.Math.Abs(vals[worst] - vals[best]) <= tol * (System.Math.Abs(vals[best]) + tol)) break;

            var centroid = new double[n];
            for (int k = 0; k < n; k++)
                foreach (var i in idx.AsSpan(0, n)) centroid[k] += pts[i][k] / n;

            double[] Along(double t)
            {
                var r = new double[n];
                for (int k = 0; k < n; k++) r[k] = centroid[k] + t * (pts[worst][k] - centroid[k]);
                return Clamp(r);
            }

            var xr = Along(-1); double fr = f(xr);
            if (fr < vals[best])
            {
                var xe = Along(-2); double fe = f(xe);
                if (fe < fr) { pts[worst] = xe; vals[worst] = fe; } else { pts[worst] = xr; vals[worst] = fr; }
            }
            else if (fr < vals[second]) { pts[worst] = xr; vals[worst] = fr; }
            else
            {
                var xc = fr < vals[worst] ? Along(-0.5) : Along(0.5);
                double fc = f(xc);
                if (fc < System.Math.Min(fr, vals[worst])) { pts[worst] = xc; vals[worst] = fc; }
                else
                {
                    for (int i = 0; i <= n; i++)
                    {
                        if (i == best) continue;
                        for (int k = 0; k < n; k++) pts[i][k] = pts[best][k] + 0.5 * (pts[i][k] - pts[best][k]);
                        Clamp(pts[i]);
                        vals[i] = f(pts[i]);
                    }
                }
            }
        }
        int bi = 0;
        for (int i = 1; i <= n; i++) if (vals[i] < vals[bi]) bi = i;
        return new OptimizationResult(pts[bi], vals[bi], it, it < maxIter);
    }

    /// <summary>
    /// Levenberg-Marquardt nonlinear least squares: minimize Σ (y_i − model(x_i; p))².
    /// Jacobian is computed by forward differences.
    /// </summary>
    public static OptimizationResult LevenbergMarquardt(Func<double, double[], double> model, ReadOnlySpan<double> x, ReadOnlySpan<double> y,
        double[] p0, int maxIter = 200, double tol = 1e-10, double[]? lower = null, double[]? upper = null)
    {
        int m = x.Length, n = p0.Length;
        var xs = x.ToArray(); var ys = y.ToArray();
        var p = (double[])p0.Clone();
        double lambda = 1e-3;

        double Cost(double[] q)
        {
            double s = 0;
            for (int i = 0; i < m; i++) { double r = ys[i] - model(xs[i], q); s += r * r; }
            return s;
        }

        void Clamp(double[] q)
        {
            for (int k = 0; k < n; k++)
            {
                if (lower is not null) q[k] = System.Math.Max(lower[k], q[k]);
                if (upper is not null) q[k] = System.Math.Min(upper[k], q[k]);
            }
        }

        double cost = Cost(p);
        var jac = new Matrix(m, n);
        var r = new double[m];
        int it;
        for (it = 0; it < maxIter; it++)
        {
            for (int i = 0; i < m; i++)
            {
                double fi = model(xs[i], p);
                r[i] = ys[i] - fi;
                for (int k = 0; k < n; k++)
                {
                    double h = 1e-7 * System.Math.Max(1e-3, System.Math.Abs(p[k]));
                    double old = p[k]; p[k] = old + h;
                    jac[i, k] = (model(xs[i], p) - fi) / h;
                    p[k] = old;
                }
            }
            var jt = jac.Transpose();
            var jtj = jt * jac;
            var jtr = jt.Multiply(r);
            bool improved = false;
            for (int tries = 0; tries < 20; tries++)
            {
                var a = jtj.Clone();
                for (int k = 0; k < n; k++) a[k, k] *= 1 + lambda;
                double[] dp;
                try { dp = Solvers.Solve(a, jtr); } catch (InvalidOperationException) { lambda *= 10; continue; }
                var pn = new double[n];
                for (int k = 0; k < n; k++) pn[k] = p[k] + dp[k];
                Clamp(pn);
                double cn = Cost(pn);
                if (cn < cost)
                {
                    double rel = (cost - cn) / (cost + 1e-300);
                    p = pn; cost = cn; lambda = System.Math.Max(lambda / 10, 1e-12); improved = true;
                    if (rel < tol) return new OptimizationResult(p, cost, it, true);
                    break;
                }
                lambda *= 10;
            }
            if (!improved) return new OptimizationResult(p, cost, it, true);
        }
        return new OptimizationResult(p, cost, it, false);
    }

    /// <summary>Simple bounded particle swarm optimizer for multi-modal problems (e.g. well placement, history matching).</summary>
    public static OptimizationResult ParticleSwarm(Func<double[], double> f, double[] lower, double[] upper, int particles = 30, int iterations = 200, int seed = 42)
    {
        var rng = new Random(seed);
        int n = lower.Length;
        var x = new double[particles][]; var v = new double[particles][];
        var pb = new double[particles][]; var pbv = new double[particles];
        double[] gb = new double[n]; double gbv = double.MaxValue;
        for (int i = 0; i < particles; i++)
        {
            x[i] = new double[n]; v[i] = new double[n];
            for (int k = 0; k < n; k++)
            {
                x[i][k] = lower[k] + rng.NextDouble() * (upper[k] - lower[k]);
                v[i][k] = (rng.NextDouble() - 0.5) * (upper[k] - lower[k]) * 0.1;
            }
            pb[i] = (double[])x[i].Clone(); pbv[i] = f(x[i]);
            if (pbv[i] < gbv) { gbv = pbv[i]; gb = (double[])x[i].Clone(); }
        }
        for (int it = 0; it < iterations; it++)
        {
            double w = 0.9 - 0.5 * it / iterations;
            for (int i = 0; i < particles; i++)
            {
                for (int k = 0; k < n; k++)
                {
                    v[i][k] = w * v[i][k] + 1.5 * rng.NextDouble() * (pb[i][k] - x[i][k]) + 1.5 * rng.NextDouble() * (gb[k] - x[i][k]);
                    x[i][k] = System.Math.Clamp(x[i][k] + v[i][k], lower[k], upper[k]);
                }
                double fv = f(x[i]);
                if (fv < pbv[i]) { pbv[i] = fv; pb[i] = (double[])x[i].Clone(); }
                if (fv < gbv) { gbv = fv; gb = (double[])x[i].Clone(); }
            }
        }
        return new OptimizationResult(gb, gbv, iterations, true);
    }
}
