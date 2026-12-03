using System.Globalization;

namespace CivilEngineering.Gallery.Desktop.Rendering;

/// <summary>Axis arithmetic shared by charts and maps. Matches the web gallery, so both draw the same ticks.</summary>
public static class PlotMath
{
    public static double NiceStep(double span, double ticks)
    {
        double raw = span / Math.Max(1, ticks);
        if (!(raw > 0) || !double.IsFinite(raw)) return 1;
        double p = Math.Pow(10, Math.Floor(Math.Log10(raw))), f = raw / p;
        return (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) * p;
    }

    /// <summary>Tick or tooltip label: thousands separators, decimals from the step, scientific for extremes.</summary>
    public static string Format(double v, double step = 0)
    {
        if (v == 0 || Math.Abs(v) < 1e-12) return "0";
        double a = Math.Abs(v);
        if (a >= 1e7 || a < 1e-4)
        {
            string[] parts = v.ToString("0.0e+0", CultureInfo.InvariantCulture).Split('e');
            string m = parts[0].Replace(".0", "", StringComparison.Ordinal).Replace('-', '−');
            return m + "×10" + Superscript(int.Parse(parts[1], CultureInfo.InvariantCulture));
        }
        int decimals = step > 0 ? Math.Max(0, Math.Min(6, (int)Math.Ceiling(-Math.Log10(step) - 1e-9))) : a >= 100 ? 1 : a >= 1 ? 2 : 4;
        string s = step > 0 ? v.ToString("N" + decimals, CultureInfo.InvariantCulture) : TrimZeros(v.ToString("N" + decimals, CultureInfo.InvariantCulture));
        return s.Replace('-', '−');
    }

    private static string TrimZeros(string s) => s.Contains('.') ? s.TrimEnd('0').TrimEnd('.') : s;

    private static string Superscript(int n) =>
        string.Concat(n.ToString(CultureInfo.InvariantCulture).Select(c => c == '-' ? '⁻' : "⁰¹²³⁴⁵⁶⁷⁸⁹"[c - '0']));

    /// <summary>A linear or logarithmic axis: value to 0…1, with ticks.</summary>
    public sealed class Scale
    {
        private readonly bool _log;
        private readonly double _a, _b;

        public double Lo { get; }
        public double Hi { get; }
        public double Step { get; }
        public IReadOnlyList<double> Ticks { get; }

        public Scale(double lo, double hi, bool log, double ticks)
        {
            _log = log;
            if (log)
            {
                lo = Math.Max(lo, 1e-12);
                hi = Math.Max(hi, lo * 1.0001);
                _a = Math.Log10(lo);
                _b = Math.Log10(hi);
                var list = new List<double>();
                bool few = _b - _a > 1.6;
                for (int e = (int)Math.Floor(_a); e <= (int)Math.Ceiling(_b); e++)
                    foreach (double m in few ? new[] { 1.0 } : new[] { 1.0, 2, 5 })
                    {
                        double v = m * Math.Pow(10, e);
                        if (v >= lo * 0.999 && v <= hi * 1.001) list.Add(v);
                    }
                int every = (int)Math.Ceiling(list.Count / Math.Max(2, ticks + 2));
                Ticks = [.. list.Where((_, i) => i % Math.Max(1, every) == 0)];
                (Lo, Hi, Step) = (lo, hi, 0);
                return;
            }
            if (!(hi > lo)) { double pad = Math.Abs(lo) * 0.1; if (pad == 0) pad = 1; lo -= pad; hi += pad; }
            double step = NiceStep(hi - lo, ticks);
            var t = new List<double>();
            for (double v = Math.Ceiling(lo / step - 1e-9) * step; v <= hi + step * 1e-6 && t.Count < 200; v += step) t.Add(Math.Abs(v) < step * 1e-6 ? 0 : v);
            (Lo, Hi, Step, Ticks) = (lo, hi, step, t);
        }

        public double At(double v) => _log ? (Math.Log10(v) - _a) / (_b - _a == 0 ? 1 : _b - _a) : (v - Lo) / (Hi - Lo);
    }

    public static (double Min, double Max) Extent(IEnumerable<double> values)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (double v in values)
        {
            if (!double.IsFinite(v)) continue;
            if (v < lo) lo = v;
            if (v > hi) hi = v;
        }
        return double.IsInfinity(lo) ? (0, 1) : (lo, hi);
    }
}
