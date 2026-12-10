namespace OilGas.WellLog;

/// <summary>Rock/fluid type used by the synthetic log generator.</summary>
public enum SyntheticFacies { Shale, WaterSand, OilSand, GasSand, ShalySand, Coal, Limestone }

/// <summary>A layer of the synthetic well model (depths in the index unit).</summary>
public sealed record SyntheticLayer(double Top, double Base, SyntheticFacies Facies);

/// <summary>
/// Generator of realistic synthetic well logs (GR, RHOB, NPHI, RT, DT, CALI) from a layer model using physically consistent
/// petrophysics (density/neutron mixing, Archie resistivity, Wyllie sonic), tool-resolution smoothing and noise.
/// Useful for demos, tests and tutorials.
/// </summary>
public static class SyntheticLogs
{
    /// <summary>The default layer model: shale/sand sequence with a gas-over-oil-over-water sand, coal, tight limestone and a deeper oil sand.</summary>
    public static IReadOnlyList<SyntheticLayer> DefaultLayers { get; } =
    [
        new(1500, 1600, SyntheticFacies.Shale), new(1600, 1603, SyntheticFacies.Coal), new(1603, 1650, SyntheticFacies.Shale),
        new(1650, 1690, SyntheticFacies.GasSand), new(1690, 1720, SyntheticFacies.OilSand), new(1720, 1760, SyntheticFacies.WaterSand),
        new(1760, 1900, SyntheticFacies.Shale), new(1900, 1915, SyntheticFacies.Limestone), new(1915, 2000, SyntheticFacies.Shale),
        new(2000, 2035, SyntheticFacies.OilSand), new(2035, 2050, SyntheticFacies.ShalySand), new(2050, 2200, SyntheticFacies.Shale),
        new(2200, 2240, SyntheticFacies.WaterSand), new(2240, 2500.0001, SyntheticFacies.Shale),
    ];

    /// <summary>Create the demo well "A-1" (metres, 1500-2500 m, 0.5 m step). Formation water Rw = 0.08 ohm·m at formation temperature.</summary>
    public static WellLogData CreateDemoWell(double top = 1500, double bottom = 2500, double step = 0.5, int seed = 7, IReadOnlyList<SyntheticLayer>? layers = null)
    {
        layers ??= DefaultLayers;
        int n = (int)System.Math.Round((bottom - top) / step) + 1;
        var rng = new Random(seed);
        var depth = new double[n];
        var gr = new double[n]; var rhob = new double[n]; var nphi = new double[n]; var rt = new double[n]; var dt = new double[n]; var cali = new double[n];
        const double rw = 0.08, rsh = 2.5;
        for (int i = 0; i < n; i++)
        {
            double d = top + i * step;
            depth[i] = System.Math.Round(d, 4);
            var f = layers.FirstOrDefault(l => d >= l.Top && d < l.Base)?.Facies ?? SyntheticFacies.Shale;
            double compaction = (d - 1500) / 1000; // slight compaction trend
            (double vsh, double phi, double sw, double hcDensity) = f switch
            {
                SyntheticFacies.WaterSand => (0.08, 0.25 - 0.03 * compaction, 1.0, 0.8),
                SyntheticFacies.OilSand => (0.08, 0.23 - 0.03 * compaction, 0.28, 0.8),
                SyntheticFacies.GasSand => (0.06, 0.26 - 0.03 * compaction, 0.22, 0.2),
                SyntheticFacies.ShalySand => (0.38, 0.16, 1.0, 0.8),
                _ => (1.0, 0.0, 1.0, 1.0),
            };
            switch (f)
            {
                case SyntheticFacies.Coal:
                    gr[i] = 35; rhob[i] = 1.42; nphi[i] = 0.48; rt[i] = 350; dt[i] = 125; break;
                case SyntheticFacies.Limestone:
                    gr[i] = 18; rhob[i] = 2.66; nphi[i] = 0.04; rt[i] = 180; dt[i] = 52; break;
                case SyntheticFacies.Shale:
                    gr[i] = 108 - 6 * compaction; rhob[i] = 2.45 + 0.08 * compaction; nphi[i] = 0.34 - 0.03 * compaction; rt[i] = rsh * (1 + 0.4 * compaction); dt[i] = 108 - 12 * compaction; break;
                default:
                    {
                        double grClean = 28, grSh = 108;
                        gr[i] = grClean + vsh * (grSh - grClean);
                        double rhoFl = sw * 1.0 + (1 - sw) * hcDensity;
                        rhob[i] = (1 - phi - vsh * 0.7) * 2.65 + vsh * 0.7 * 2.55 + phi * rhoFl;
                        double hiHc = f == SyntheticFacies.GasSand ? 0.3 : 1.0; // hydrogen index of hydrocarbon
                        nphi[i] = phi * (sw + (1 - sw) * hiHc) + vsh * 0.3;
                        // Indonesia-consistent resistivity
                        double term = System.Math.Pow(vsh, 1 - vsh / 2) / System.Math.Sqrt(rsh) + phi / System.Math.Sqrt(rw);
                        rt[i] = 1 / System.Math.Pow(term * sw, 2);
                        dt[i] = 55.5 + phi * (189 - 55.5) * (f == SyntheticFacies.GasSand ? 1.15 : 1.0) + vsh * 30;
                        break;
                    }
            }
            cali[i] = f == SyntheticFacies.Shale ? 8.7 + 0.6 * rng.NextDouble() : f == SyntheticFacies.Coal ? 10.5 : 8.5;
        }
        // tool vertical resolution (~3 samples) and noise
        Smooth(gr, 3); Smooth(rhob, 2); Smooth(nphi, 2); Smooth(dt, 2); Smooth(cali, 2);
        for (int i = 0; i < n; i++) rt[i] = System.Math.Log10(rt[i]);
        Smooth(rt, 3);
        for (int i = 0; i < n; i++)
        {
            gr[i] += Noise(rng, 3.0);
            rhob[i] += Noise(rng, 0.012);
            nphi[i] += Noise(rng, 0.008);
            dt[i] += Noise(rng, 1.0);
            rt[i] = System.Math.Pow(10, rt[i] + Noise(rng, 0.02));
            cali[i] += Noise(rng, 0.05);
        }
        var w = new WellLogData { NullValue = -999.25 };
        w.SetWellValue("COMP", "GRAVICODE STUDIOS DEMO", "", "COMPANY");
        w.SetWellValue("WELL", "A-1", "", "WELL");
        w.SetWellValue("FLD", "OILGAS.NET DEMO FIELD", "", "FIELD");
        w.SetWellValue("LOC", "KUTAI BASIN (SYNTHETIC)", "", "LOCATION");
        w.SetWellValue("CTRY", "INDONESIA", "", "COUNTRY");
        w.SetWellValue("SRVC", "OILGAS.NET SYNTHETIC", "", "SERVICE COMPANY");
        w.SetWellValue("DATE", "10-DEC-2026", "", "LOG DATE");
        w.SetWellValue("UWI", "ID-OGN-0001", "", "UNIQUE WELL ID");
        w.Parameters.Add(new HeaderItem("RW", "OHMM", "0.08", "FORMATION WATER RESISTIVITY"));
        w.Parameters.Add(new HeaderItem("RSH", "OHMM", rsh.ToString(System.Globalization.CultureInfo.InvariantCulture), "SHALE RESISTIVITY"));
        w.Parameters.Add(new HeaderItem("BHT", "DEGC", "92", "BOTTOM HOLE TEMPERATURE"));
        w.Parameters.Add(new HeaderItem("BS", "IN", "8.5", "BIT SIZE"));
        w.Parameters.Add(new HeaderItem("MATR", "", "SAND", "NEUTRON MATRIX"));
        w.Other = "Synthetic well generated by OilGas.Net (Gravicode Studios, led by Kang Fadhil). Not real data.";
        w.AddCurve("DEPT", "M", depth, "MEASURED DEPTH");
        w.AddCurve("GR", "GAPI", gr, "GAMMA RAY");
        w.AddCurve("RHOB", "G/C3", rhob, "BULK DENSITY");
        w.AddCurve("NPHI", "V/V", nphi, "NEUTRON POROSITY (SANDSTONE)");
        w.AddCurve("RT", "OHMM", rt, "TRUE RESISTIVITY");
        w.AddCurve("DT", "US/F", dt, "COMPRESSIONAL SLOWNESS");
        w.AddCurve("CALI", "IN", cali, "CALIPER");
        return w;
    }

    private static void Smooth(double[] v, int half)
    {
        var c = (double[])v.Clone();
        for (int i = 0; i < v.Length; i++)
        {
            double s = 0; int k = 0;
            for (int j = System.Math.Max(0, i - half); j <= System.Math.Min(v.Length - 1, i + half); j++) { s += c[j]; k++; }
            v[i] = s / k;
        }
    }

    private static double Noise(Random r, double sigma)
    {
        double u1 = 1 - r.NextDouble(), u2 = r.NextDouble();
        return sigma * System.Math.Sqrt(-2 * System.Math.Log(u1)) * System.Math.Cos(2 * System.Math.PI * u2);
    }
}
