namespace OilGas.AI.Domain;

/// <summary>Reproducible synthetic oilfield datasets for demos, tests and model bootstrapping.</summary>
public static class SyntheticData
{
    internal static double Gauss(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    /// <summary>ESP condition snapshots labelled with "fails within horizon" (≈20 % positives).</summary>
    public static (List<EquipmentCondition> X, List<bool> Failed) EspConditions(int n = 2000, int seed = 1)
    {
        var rng = new Random(seed);
        var x = new List<EquipmentCondition>(n); var y = new List<bool>(n);
        for (int i = 0; i < n; i++)
        {
            bool fail = rng.NextDouble() < 0.2;
            double deg = fail ? 0.35 + 0.6 * rng.NextDouble() : 0.25 * rng.NextDouble();
            double freq = 45 + 15 * rng.NextDouble();
            double vib = 1.2 + 0.4 * freq / 55 + 7 * deg * deg + 1.5 * deg + 0.4 * Gauss(rng);
            double amps = 45 * (freq / 55) * (freq / 55) + 18 * deg + 3 * Gauss(rng);
            double temp = 200 + 0.5 * amps + 80 * deg + 6 * Gauss(rng);
            double pip = 1200 - 500 * deg + 120 * Gauss(rng);
            x.Add(new EquipmentCondition(Math.Max(0.1, vib), Math.Max(1, amps), temp, Math.Max(50, pip), freq));
            y.Add(fail);
        }
        return (x, y);
    }

    /// <summary>"True" ROP (ft/h) surface with a founder point in WOB and an RPM optimum (used to label synthetic data).</summary>
    public static double TrueRop(DrillingConditions c)
    {
        double fw = c.Wob / (1 + Math.Pow(c.Wob / 38, 3));
        double fr = c.Rpm * Math.Exp(-c.Rpm / 170);
        double hyd = 1 - Math.Exp(-c.FlowRate / 350);
        double rock = Math.Exp(-(c.RockStrength - 5000) / 10000);
        double mw = Math.Exp(-0.08 * (c.MudWeight - 9));
        return Math.Pow(Math.Max(fw, 0.01), 0.9) * Math.Pow(Math.Max(fr, 0.01), 0.6) * hyd * rock * mw;
    }

    /// <summary>Drilling records with noisy ROP.</summary>
    public static (List<DrillingConditions> X, List<double> Rop) Drilling(int n = 1500, int seed = 2)
    {
        var rng = new Random(seed);
        var x = new List<DrillingConditions>(n); var y = new List<double>(n);
        for (int i = 0; i < n; i++)
        {
            var c = new DrillingConditions(5 + 45 * rng.NextDouble(), 60 + 160 * rng.NextDouble(), 400 + 500 * rng.NextDouble(),
                5000 + 7000 * rng.NextDouble(), 6000 + 10000 * rng.NextDouble(), 9 + 3 * rng.NextDouble());
            x.Add(c);
            y.Add(Math.Max(1, TrueRop(c) * (1 + 0.05 * Gauss(rng))));
        }
        return (x, y);
    }

    /// <summary>Log samples with core permeability (mD) from a porosity/shale-volume transform plus log-normal noise.</summary>
    public static (List<LogSample> X, List<double> PermeabilityMd) Logs(int n = 1500, int seed = 3)
    {
        var rng = new Random(seed);
        var x = new List<LogSample>(n); var y = new List<double>(n);
        for (int i = 0; i < n; i++)
        {
            double vsh = Math.Clamp(rng.NextDouble() * 0.6, 0, 1);
            double phi = Math.Clamp(0.30 - 0.25 * vsh * rng.NextDouble() - 0.15 * rng.NextDouble(), 0.03, 0.33);
            double gr = 20 + 110 * vsh + 5 * Gauss(rng);
            double rhob = 2.65 * (1 - phi) + 1.0 * phi + 0.05 * vsh + 0.015 * Gauss(rng);
            double sw = Math.Clamp(0.2 + 0.6 * vsh + 0.05 * Gauss(rng), 0.1, 1);
            double rt = 0.05 / (Math.Pow(phi, 2) * Math.Pow(sw, 2));
            double logk = -1 + 14 * phi - 2.5 * vsh + 0.15 * Gauss(rng);
            x.Add(new LogSample(phi, gr, rhob, rt));
            y.Add(Math.Pow(10, logk));
        }
        return (x, y);
    }

    /// <summary>Well-test style data for virtual flow metering: measurements → liquid rate (bbl/d) via a choke equation.</summary>
    public static (List<WellMeasurement> X, List<double> Rate) WellTests(int n = 800, int seed = 4)
    {
        var rng = new Random(seed);
        var x = new List<WellMeasurement>(n); var y = new List<double>(n);
        for (int i = 0; i < n; i++)
        {
            double choke = 15 + 80 * rng.NextDouble();
            double pdn = 200 + 100 * rng.NextDouble();
            double whp = pdn + 100 + 900 * rng.NextDouble();
            double wht = 90 + 60 * rng.NextDouble();
            double q = 3.2 * Math.Pow(choke, 1.6) * Math.Sqrt(whp - pdn) / 10 * (1 + 0.03 * Gauss(rng));
            x.Add(new WellMeasurement(whp, wht, choke, pdn));
            y.Add(q);
        }
        return (x, y);
    }

    /// <summary>Daily rate series following Arps hyperbolic decline with multiplicative noise and optional shut-in days.</summary>
    public static (double[] Days, double[] Rates) DeclineSeries(int days = 720, double qi = 1500, double di = 0.002, double b = 0.6, double noise = 0.04, int seed = 5)
    {
        var rng = new Random(seed);
        var t = new double[days]; var q = new double[days];
        var arps = new ArpsParameters(qi, di, b);
        for (int i = 0; i < days; i++) { t[i] = i; q[i] = arps.Rate(i) * (1 + noise * Gauss(rng)); }
        return (t, q);
    }
}
