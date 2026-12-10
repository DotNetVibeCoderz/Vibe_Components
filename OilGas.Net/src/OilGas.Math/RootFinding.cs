namespace OilGas.Numerics;

/// <summary>Scalar root finding and cubic equation solving.</summary>
public static class Roots
{
    /// <summary>Brent's method on a bracketing interval [a, b] where f(a) and f(b) have opposite signs.</summary>
    public static double Brent(Func<double, double> f, double a, double b, double tol = 1e-12, int maxIter = 200)
    {
        double fa = f(a), fb = f(b);
        if (fa * fb > 0) throw new ArgumentException($"Root is not bracketed: f({a})={fa}, f({b})={fb}.");
        if (System.Math.Abs(fa) < System.Math.Abs(fb)) { (a, b) = (b, a); (fa, fb) = (fb, fa); }
        double c = a, fc = fa, d = b - a, s = b;
        bool mflag = true;
        for (int i = 0; i < maxIter && fb != 0 && System.Math.Abs(b - a) > tol; i++)
        {
            if (fa != fc && fb != fc)
                s = a * fb * fc / ((fa - fb) * (fa - fc)) + b * fa * fc / ((fb - fa) * (fb - fc)) + c * fa * fb / ((fc - fa) * (fc - fb));
            else
                s = b - fb * (b - a) / (fb - fa);
            double q = (3 * a + b) / 4;
            bool cond = !(s > System.Math.Min(q, b) && s < System.Math.Max(q, b))
                || (mflag && System.Math.Abs(s - b) >= System.Math.Abs(b - c) / 2)
                || (!mflag && System.Math.Abs(s - b) >= System.Math.Abs(c - d) / 2);
            if (cond) { s = (a + b) / 2; mflag = true; } else mflag = false;
            double fs = f(s);
            d = c; c = b; fc = fb;
            if (fa * fs < 0) { b = s; fb = fs; } else { a = s; fa = fs; }
            if (System.Math.Abs(fa) < System.Math.Abs(fb)) { (a, b) = (b, a); (fa, fb) = (fb, fa); }
        }
        return b;
    }

    /// <summary>Newton-Raphson with numerical derivative fallback.</summary>
    public static double Newton(Func<double, double> f, double x0, Func<double, double>? df = null, double tol = 1e-10, int maxIter = 100)
    {
        double x = x0;
        for (int i = 0; i < maxIter; i++)
        {
            double fx = f(x);
            double h = 1e-7 * System.Math.Max(1, System.Math.Abs(x));
            double d = df?.Invoke(x) ?? (f(x + h) - f(x - h)) / (2 * h);
            if (d == 0) break;
            double step = fx / d;
            x -= step;
            if (System.Math.Abs(step) < tol * System.Math.Max(1, System.Math.Abs(x))) return x;
        }
        return x;
    }

    /// <summary>Expand an interval outward from [a,b] until the root is bracketed.</summary>
    public static bool TryBracket(Func<double, double> f, ref double a, ref double b, int maxIter = 60)
    {
        double fa = f(a), fb = f(b);
        for (int i = 0; i < maxIter; i++)
        {
            if (fa * fb <= 0) return true;
            if (System.Math.Abs(fa) < System.Math.Abs(fb)) { a += 1.6 * (a - b); fa = f(a); }
            else { b += 1.6 * (b - a); fb = f(b); }
        }
        return false;
    }

    /// <summary>
    /// Real roots of x^3 + a2 x^2 + a1 x + a0 = 0, sorted ascending.
    /// Used by cubic equations of state for the compressibility factor Z.
    /// </summary>
    public static double[] Cubic(double a2, double a1, double a0)
    {
        double q = (3 * a1 - a2 * a2) / 9;
        double r = (9 * a2 * a1 - 27 * a0 - 2 * a2 * a2 * a2) / 54;
        double disc = q * q * q + r * r;
        double shift = a2 / 3;
        if (disc > 0)
        {
            double sq = System.Math.Sqrt(disc);
            double s = System.Math.Cbrt(r + sq), t = System.Math.Cbrt(r - sq);
            return [s + t - shift];
        }
        if (q == 0) return [-shift];
        double theta = System.Math.Acos(System.Math.Clamp(r / System.Math.Sqrt(-q * q * q), -1, 1));
        double m = 2 * System.Math.Sqrt(-q);
        double[] roots =
        [
            m * System.Math.Cos(theta / 3) - shift,
            m * System.Math.Cos((theta + 2 * System.Math.PI) / 3) - shift,
            m * System.Math.Cos((theta + 4 * System.Math.PI) / 3) - shift
        ];
        Array.Sort(roots);
        return roots;
    }
}
