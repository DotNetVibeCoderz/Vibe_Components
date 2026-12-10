using System.CommandLine;
using System.Diagnostics;
using OilGas.Core;
using OilGas.Core.Units;
using OilGas.Interop.Rust;

namespace OilGas.Cli;

/// <summary>Registry of CLI commands.</summary>
internal static partial class Commands
{
    public static IEnumerable<Command> All()
    {
        yield return Info();
        yield return Units();
        yield return Native();
        foreach (var c in Domain()) yield return c;
    }

    private static Command Info()
    {
        var cmd = new Command("info", "Show version, native engine status and credits.");
        cmd.SetAction(_ =>
        {
            Out.Title(OilGasInfo.Name);
            Out.KV("Version", OilGasInfo.Version);
            Out.KV("Runtime", System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
            Out.KV("Native engine", NativeEngine.IsAvailable ? NativeEngine.Version : $"managed fallback ({NativeEngine.LoadError})");
            Out.KV("GPU", NativeGpu.IsAvailable ? NativeGpu.AdapterName ?? "available" : "not available (Rust CPU / managed fallback)");
            Out.KV("Threads", NativeEngine.ThreadCount.ToString());
            Out.KV("Credit", OilGasInfo.CreditEn);
            Out.KV("Kredit", OilGasInfo.CreditId);
            return 0;
        });
        return cmd;
    }

    private static Command Units()
    {
        var value = new Argument<double>("value") { Description = "Value to convert" };
        var from = new Argument<string>("from") { Description = "Source unit symbol, e.g. psi, bbl, degF, Mcf/d" };
        var to = new Argument<string>("to") { Description = "Target unit symbol" };
        var convert = new Command("convert", "Convert a value between units of the same dimension.") { value, from, to };
        convert.SetAction(pr =>
        {
            if (!U.TryParse(pr.GetValue(from)!, out var f)) return Out.Error($"unknown unit '{pr.GetValue(from)}'. Run 'oilgas units list'.");
            if (!U.TryParse(pr.GetValue(to)!, out var t)) return Out.Error($"unknown unit '{pr.GetValue(to)}'. Run 'oilgas units list'.");
            if (f.Dimension != t.Dimension) return Out.Error($"{f} is {f.Dimension} but {t} is {t.Dimension}.");
            Console.WriteLine($"{pr.GetValue(value):G10} {f} = {U.Convert(pr.GetValue(value), f, t):G10} {t}");
            return 0;
        });

        var list = new Command("list", "List supported units grouped by dimension.");
        list.SetAction(_ =>
        {
            foreach (var g in U.All.GroupBy(u => u.Dimension))
                Out.KV(g.Key.ToString(), string.Join(", ", g.Select(u => u.Symbol)));
            return 0;
        });
        return new Command("units", "Oilfield and SI unit conversion.") { convert, list };
    }

    private static Command Native()
    {
        var size = new Option<int>("--size") { Description = "Grid size n for an n×n Poisson benchmark", DefaultValueFactory = _ => 128 };
        var bench = new Command("bench", "Benchmark the Rust engine against the managed fallback.") { size };
        bench.SetAction(pr =>
        {
            int n = pr.GetValue(size);
            var k = new double[n * n]; var q = new double[n * n]; var mask = new byte[n * n];
            var rng = new Random(1);
            for (int i = 0; i < k.Length; i++) k[i] = Math.Exp(rng.NextDouble() * 3);
            double[] Init()
            {
                var p = new double[n * n];
                for (int j = 0; j < n; j++) { mask[j * n] = 1; p[j * n] = 3000; mask[j * n + n - 1] = 1; p[j * n + n - 1] = 1000; }
                return p;
            }
            var sw = Stopwatch.StartNew();
            var m = NativeCfd.ManagedPoisson2D(n, n, k, q, Init(), mask, 1.9, 1e-6, 200_000);
            double tm = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var r = NativeCfd.Poisson2D(n, n, k, q, Init(), mask, 1.9, 1e-6, 200_000);
            double tn = sw.Elapsed.TotalMilliseconds;
            Out.Title($"Poisson 2D SOR {n}×{n}");
            Out.KV("Engine", r.Native ? NativeEngine.Version : "managed (native not found)");
            Out.KV("Managed", tm, "ms", "N1");
            Out.KV(r.Native ? "Rust" : "Managed (again)", tn, "ms", "N1");
            Out.KV("Speed-up", tm / tn, "×", "N2");
            Out.KV("Iterations", $"{m.Iterations} / {r.Iterations}");
            return 0;
        });
        return new Command("native", "Rust native engine tools.") { bench };
    }
}
