namespace OilGas.Numerics;

/// <summary>1D interpolation and numerical integration helpers.</summary>
public static class Interp
{
    /// <summary>Piecewise linear interpolation on sorted <paramref name="xs"/> (clamped at the ends).</summary>
    public static double Linear(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, double x)
    {
        int n = xs.Length;
        if (n == 0) return double.NaN;
        if (x <= xs[0]) return ys[0];
        if (x >= xs[n - 1]) return ys[n - 1];
        int i = UpperIndex(xs, x);
        double t = (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
        return ys[i - 1] + t * (ys[i] - ys[i - 1]);
    }

    /// <summary>Linear interpolation that also works on descending x arrays.</summary>
    public static double LinearAny(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, double x)
    {
        if (xs.Length > 1 && xs[0] > xs[^1])
        {
            var rx = xs.ToArray(); var ry = ys.ToArray();
            Array.Reverse(rx); Array.Reverse(ry);
            return Linear(rx, ry, x);
        }
        return Linear(xs, ys, x);
    }

    /// <summary>Bilinear interpolation on a regular grid z[iy, ix].</summary>
    public static double Bilinear(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, double[,] z, double x, double y)
    {
        int ix = System.Math.Clamp(UpperIndex(xs, x), 1, xs.Length - 1);
        int iy = System.Math.Clamp(UpperIndex(ys, y), 1, ys.Length - 1);
        double tx = System.Math.Clamp((x - xs[ix - 1]) / (xs[ix] - xs[ix - 1]), 0, 1);
        double ty = System.Math.Clamp((y - ys[iy - 1]) / (ys[iy] - ys[iy - 1]), 0, 1);
        double z0 = z[iy - 1, ix - 1] + tx * (z[iy - 1, ix] - z[iy - 1, ix - 1]);
        double z1 = z[iy, ix - 1] + tx * (z[iy, ix] - z[iy, ix - 1]);
        return z0 + ty * (z1 - z0);
    }

    /// <summary>Trapezoidal integral of y over x.</summary>
    public static double Trapezoid(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        double s = 0;
        for (int i = 1; i < x.Length; i++) s += 0.5 * (y[i] + y[i - 1]) * (x[i] - x[i - 1]);
        return s;
    }

    /// <summary>Cumulative trapezoidal integral (same length as input, starting at 0).</summary>
    public static double[] CumulativeTrapezoid(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        var c = new double[x.Length];
        for (int i = 1; i < x.Length; i++) c[i] = c[i - 1] + 0.5 * (y[i] + y[i - 1]) * (x[i] - x[i - 1]);
        return c;
    }

    /// <summary>Adaptive Simpson integration of f on [a, b].</summary>
    public static double Simpson(Func<double, double> f, double a, double b, double tol = 1e-9, int depth = 40)
    {
        double fa = f(a), fb = f(b), m = (a + b) / 2, fm = f(m);
        double whole = (b - a) / 6 * (fa + 4 * fm + fb);
        return Adaptive(f, a, b, fa, fb, fm, whole, tol, depth);
    }

    private static double Adaptive(Func<double, double> f, double a, double b, double fa, double fb, double fm, double whole, double tol, int depth)
    {
        double m = (a + b) / 2, lm = (a + m) / 2, rm = (m + b) / 2;
        double flm = f(lm), frm = f(rm);
        double left = (m - a) / 6 * (fa + 4 * flm + fm);
        double right = (b - m) / 6 * (fm + 4 * frm + fb);
        if (depth <= 0 || System.Math.Abs(left + right - whole) <= 15 * tol)
            return left + right + (left + right - whole) / 15;
        return Adaptive(f, a, m, fa, fm, flm, left, tol / 2, depth - 1) + Adaptive(f, m, b, fm, fb, frm, right, tol / 2, depth - 1);
    }

    /// <summary>Evenly spaced values (inclusive).</summary>
    public static double[] Linspace(double start, double stop, int n)
    {
        var r = new double[n];
        if (n == 1) { r[0] = start; return r; }
        double d = (stop - start) / (n - 1);
        for (int i = 0; i < n; i++) r[i] = start + i * d;
        return r;
    }

    private static int UpperIndex(ReadOnlySpan<double> xs, double x)
    {
        int lo = 0, hi = xs.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (xs[mid] <= x) lo = mid + 1; else hi = mid;
        }
        return System.Math.Clamp(lo, 1, xs.Length - 1);
    }
}

/// <summary>Natural cubic spline through (x, y) points.</summary>
public sealed class CubicSpline
{
    private readonly double[] _x, _y, _m;

    public CubicSpline(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        int n = x.Length;
        if (n < 2) throw new ArgumentException("At least two points are required.");
        _x = x.ToArray(); _y = y.ToArray(); _m = new double[n];
        if (n == 2) return;
        var a = new double[n]; var b = new double[n]; var c = new double[n]; var d = new double[n];
        b[0] = 1; b[n - 1] = 1;
        for (int i = 1; i < n - 1; i++)
        {
            double h0 = _x[i] - _x[i - 1], h1 = _x[i + 1] - _x[i];
            a[i] = h0; b[i] = 2 * (h0 + h1); c[i] = h1;
            d[i] = 6 * ((_y[i + 1] - _y[i]) / h1 - (_y[i] - _y[i - 1]) / h0);
        }
        Solvers.Tridiagonal(a, b, c, d, _m);
    }

    public double Evaluate(double x)
    {
        int n = _x.Length;
        int i = System.Math.Clamp(Array.BinarySearch(_x, x) is var k && k >= 0 ? k + 1 : ~k, 1, n - 1);
        double h = _x[i] - _x[i - 1];
        double a = (_x[i] - x) / h, b = (x - _x[i - 1]) / h;
        return a * _y[i - 1] + b * _y[i] + ((a * a * a - a) * _m[i - 1] + (b * b * b - b) * _m[i]) * h * h / 6;
    }
}
