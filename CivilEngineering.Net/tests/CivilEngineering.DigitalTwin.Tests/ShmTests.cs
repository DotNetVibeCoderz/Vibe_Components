using CivilEngineering.DigitalTwin.Shm;
using CivilEngineering.DigitalTwin.Synthetic;

namespace CivilEngineering.DigitalTwin.Tests;

public class ShmTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Fft_matches_direct_dft_and_inverts()
    {
        const int n = 64;
        var rng = new Random(7);
        var x = Enumerable.Range(0, n).Select(_ => rng.NextDouble() - 0.5).ToArray();
        var re = (double[])x.Clone();
        var im = new double[n];
        Fft.Forward(re, im);
        for (int k = 0; k < n; k++)
        {
            double sr = 0, si = 0;
            for (int t = 0; t < n; t++)
            {
                double a = -2 * Math.PI * k * t / n;
                sr += x[t] * Math.Cos(a);
                si += x[t] * Math.Sin(a);
            }
            Assert.Equal(sr, re[k], 9);
            Assert.Equal(si, im[k], 9);
        }
        Fft.Inverse(re, im);
        for (int t = 0; t < n; t++) Assert.Equal(x[t], re[t], 12);
        Assert.Throws<ArgumentException>(() => Fft.Forward(new double[6], new double[6]));
        Assert.Equal(1024, Fft.NextPowerOfTwo(1000));
    }

    [Fact]
    public void Welch_psd_conserves_variance_and_locates_sinusoid()
    {
        const double fs = 100, f = 3.7, amp = 2;
        var rng = new Random(3);
        var x = Enumerable.Range(0, 8192).Select(i => amp * Math.Sin(2 * Math.PI * f * i / fs) + 0.1 * (rng.NextDouble() - 0.5)).ToArray();
        var psd = SpectralAnalysis.WelchPsd(x, fs, 1024);
        Assert.Equal(fs / 1024, psd.Resolution, 12);
        double power = psd.Power.Sum() * psd.Resolution;
        double variance = x.Select(v => v * v).Average() - Math.Pow(x.Average(), 2);
        Assert.Equal(variance, power, variance * 0.02); // Parseval within 2 %
        var peak = SpectralAnalysis.FindPeaks(psd, 1)[0];
        Assert.Equal(f, peak.Frequency, 0.03); // interpolation beats the 0.098 Hz bin width
    }

    [Fact]
    public void Synthetic_bridge_is_deterministic_and_frequencies_are_identified()
    {
        var gen = new SyntheticBridgeGenerator(new SyntheticBridgeOptions { NaturalFrequencyHz = 2.0, SecondModeFrequencyHz = 7.9 });
        var a = gen.Acceleration(Start, TimeSpan.FromMinutes(10));
        Assert.Equal(60_000, a.Length);
        Assert.Equal(a, gen.Acceleration(Start, TimeSpan.FromMinutes(10))); // same seed → same data

        var modes = SpectralAnalysis.IdentifyNaturalFrequencies(a, 100, modes: 2, minFrequency: 0.5);
        Assert.Equal(2, modes.Length);
        Assert.Equal(2.0, modes[0], 0.04);
        Assert.Equal(7.9, modes[1], 0.1);

        var other = new SyntheticBridgeGenerator(new SyntheticBridgeOptions { Seed = 7 }).Acceleration(Start, TimeSpan.FromSeconds(10));
        Assert.NotEqual(a.Take(other.Length), other);
    }

    [Fact]
    public void Frequency_shift_indicator_detects_damage_from_synthetic_data()
    {
        var damageAt = Start.AddMinutes(10);
        var gen = new SyntheticBridgeGenerator(new SyntheticBridgeOptions { DamageAt = damageAt, DamageFrequencyDrop = 0.08 });
        var before = gen.Acceleration(Start, TimeSpan.FromMinutes(10));
        var after = gen.Acceleration(damageAt, TimeSpan.FromMinutes(10));
        var f0 = SpectralAnalysis.IdentifyNaturalFrequencies(before, 100, 2, 0.5);
        var f1 = SpectralAnalysis.IdentifyNaturalFrequencies(after, 100, 2, 0.5);

        var healthy = FrequencyShiftIndicator.Evaluate(f0, f0);
        Assert.False(healthy.IsDamaged);
        Assert.Equal(0, healthy.DamageIndex);

        var result = FrequencyShiftIndicator.Evaluate(f0, f1, threshold: 0.05);
        Assert.True(result.IsDamaged);
        Assert.Equal(-0.08, result.Modes[0].RelativeShift, 0.02);
        Assert.InRange(result.DamageIndex, 0.06, 0.10);
        Assert.Equal(0.92 * 0.92 - 1, FrequencyShiftIndicator.StiffnessChange(2.0, 1.84), 9);

        var unmatched = FrequencyShiftIndicator.Evaluate([2.0, 20.0], [1.95]);
        Assert.True(double.IsNaN(unmatched.Modes[1].Current));
    }

    [Fact]
    public void Zscore_flags_spike_and_ewma_flags_small_shift()
    {
        var rng = new Random(11);
        double Noise() => Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
        var x = Enumerable.Range(0, 2000).Select(_ => 100 + Noise()).ToArray();
        x[1500] += 8; // isolated spike
        var hits = ZScoreDetector.Detect(x, window: 200, threshold: 4.5);
        Assert.Contains(1500, hits);
        Assert.True(hits.Count <= 3);

        // A 1-sigma persistent shift starting at 1000: hard for |z| > 4.5, easy for EWMA.
        var shifted = Enumerable.Range(0, 2000).Select(i => 100 + Noise() + (i >= 1000 ? 1.0 : 0)).ToArray();
        var ewma = EwmaDetector.Detect(shifted, lambda: 0.1, l: 3, warmUp: 500);
        Assert.Contains(ewma, i => i >= 1000 && i < 1100); // detected within 100 samples
        Assert.True(ewma.Count(i => i < 1000) <= 5);      // few false alarms in control
        var d = new EwmaDetector(warmUp: 10);
        for (int i = 0; i < 10; i++) d.Update(i % 2);
        Assert.Equal(0.5, d.Mean, 12);
    }

    [Fact]
    public void Rainflow_matches_astm_e1049_example()
    {
        // ASTM E1049-85 Fig. 6 load history; expected Table 4 counts: 3→0.5, 4→1.5, 6→0.5, 8→1.0, 9→0.5.
        double[] history = [-2, 1, -3, 5, -1, 3, -4, 4, -2];
        var cycles = Rainflow.Count(history);
        var byRange = cycles.GroupBy(c => c.Range).ToDictionary(g => g.Key, g => g.Sum(c => c.Count));
        Assert.Equal(new Dictionary<double, double> { [3] = 0.5, [4] = 1.5, [6] = 0.5, [8] = 1.0, [9] = 0.5 }, byRange);
        Assert.Equal(4.0, cycles.Sum(c => c.Count));

        // Turning-point extraction removes intermediate points and small reversals.
        Assert.Equal([0.0, 5, 1, 6], Rainflow.Reversals([0, 2, 5, 5, 3, 1, 4, 6]));
        Assert.Equal([0.0, 10], Rainflow.Reversals([0, 4, 3.5, 10], hysteresis: 1));
        var hist = Rainflow.Histogram(cycles, 3);
        Assert.Equal(4.0, hist.Sum(h => h.Cycles));
    }

    [Fact]
    public void Miner_damage_for_constant_amplitude_matches_sn_curve()
    {
        var curve = new SnCurve(3, 2e6 * Math.Pow(100e6, 3)); // 2e6 cycles at 100 MPa
        var history = new List<double>();
        for (int i = 0; i < 1000; i++) { history.Add(-50e6); history.Add(50e6); }
        history.Add(-50e6);
        var result = MinerRule.Analyze(history.ToArray(), curve);
        Assert.Equal(1000, result.Cycles.Sum(c => c.Count), 9);
        Assert.Equal(1000 / 2e6, result.Damage, 12);
        Assert.Equal(100e6 * Math.Pow(1000 / 2e6, 1.0 / 3), result.EquivalentRange, 1);
        Assert.Equal((1 - 5e-4) / 5e-4, result.RemainingLifeFactor, 6);
    }

    [Fact]
    public void Eurocode_sn_curve_has_knee_and_cutoff()
    {
        var c = SnCurve.Eurocode3(71e6);
        Assert.Equal(2e6, c.CyclesToFailure(71e6), 1);
        Assert.Equal(0.737 * 71e6, c.KneeRange, 71e6 * 0.001);
        Assert.Equal(5e6, c.CyclesToFailure(c.KneeRange), 1);
        Assert.Equal(0.549 * c.KneeRange, c.CutoffRange, 71e6 * 0.001);
        Assert.Equal(1e8, c.CyclesToFailure(c.CutoffRange * 1.0000001), 1e8 * 1e-5);
        Assert.True(double.IsPositiveInfinity(c.CyclesToFailure(0.4 * 71e6)));
    }
}
