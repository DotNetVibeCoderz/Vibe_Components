using System.Globalization;

namespace OilGas.Cli;

/// <summary>Plain, script-friendly terminal output (aligned key/value and tables; optional CSV).</summary>
internal static class Out
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Title(string text)
    {
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.WriteLine(text.ToUpperInvariant());
        Console.ResetColor();
        Console.WriteLine(new string('-', Math.Min(72, text.Length + 8)));
    }

    public static void KV(string key, double value, string unit = "", string format = "N3") =>
        KV(key, double.IsFinite(value) ? value.ToString(format, Inv) + (unit.Length > 0 ? " " + unit : "") : "—");

    public static void KV(string key, string value)
    {
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.Write($"  {key,-30}");
        Console.ResetColor();
        Console.WriteLine(value);
    }

    public static void Table(string[] headers, IEnumerable<string[]> rows, bool csv = false)
    {
        var all = rows.ToList();
        if (csv)
        {
            Console.WriteLine(string.Join(',', headers));
            foreach (var r in all) Console.WriteLine(string.Join(',', r));
            return;
        }
        var w = headers.Select((h, i) => Math.Max(h.Length, all.Count == 0 ? 0 : all.Max(r => i < r.Length ? r[i].Length : 0))).ToArray();
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.WriteLine("  " + string.Join("  ", headers.Select((h, i) => h.PadLeft(w[i]))));
        Console.ResetColor();
        foreach (var r in all) Console.WriteLine("  " + string.Join("  ", r.Select((c, i) => c.PadLeft(w[i]))));
    }

    public static string F(double v, string format = "N2") => double.IsFinite(v) ? v.ToString(format, Inv) : "—";

    public static int Error(string message)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.Error.WriteLine("error: " + message);
        Console.ResetColor();
        return 1;
    }
}
