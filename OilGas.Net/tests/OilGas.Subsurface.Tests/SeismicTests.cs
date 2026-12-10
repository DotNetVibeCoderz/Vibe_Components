using OilGas.Seismic;
using Xunit;

namespace OilGas.Subsurface.Tests;

public class SeismicTests
{
    [Fact]
    public void Fft_ForwardInverse_IsIdentity_And_ImpulseIsFlat()
    {
        var rng = new Random(2);
        var re = Enumerable.Range(0, 256).Select(_ => rng.NextDouble()).ToArray();
        var im = new double[256];
        var orig = (double[])re.Clone();
        Fft.Transform(re, im);
        Fft.Transform(re, im, inverse: true);
        for (int i = 0; i < 256; i++) { Assert.Equal(orig[i], re[i], 10); Assert.Equal(0, im[i], 10); }
        var (r2, i2) = Fft.Forward(new double[] { 1, 0, 0, 0, 0, 0, 0, 0 });
        for (int k = 0; k < 8; k++) { Assert.Equal(1, r2[k], 12); Assert.Equal(0, i2[k], 12); }
    }

    [Fact]
    public void Wavelets_RickerPeakAndSpectrum()
    {
        var w = Wavelets.Ricker(30, 2, 200);
        Assert.Equal(1.0, w[w.Length / 2], 12);
        Assert.Equal(w[10], w[^11], 12); // symmetric
        var f = w.Select(v => (float)v).ToArray();
        var (freq, amp) = Processing.AmplitudeSpectrum(f, 2);
        Assert.InRange(Processing.DominantFrequency(freq, amp), 26, 34);
        var o = Wavelets.Ormsby(5, 10, 40, 60, 2, 200);
        Assert.Equal(1.0, o.Max(), 9);
        var k = Wavelets.Klauder(10, 80, 8, 2, 200);
        Assert.Equal(1.0, k[k.Length / 2], 9);
        var r90 = Wavelets.RotatePhase(w, 90);
        Assert.True(Math.Abs(r90[w.Length / 2]) < 0.1); // 90° rotated zero-phase wavelet is ~antisymmetric
    }

    [Fact]
    public void Bandpass_RemovesOutOfBandFrequency()
    {
        int n = 1000; double dt = 2;
        var tr = new float[n];
        for (int i = 0; i < n; i++) tr[i] = (float)(Math.Sin(2 * Math.PI * 20 * i * dt / 1000) + Math.Sin(2 * Math.PI * 90 * i * dt / 1000));
        Processing.Bandpass(tr, dt, 5, 10, 35, 50);
        var (f, a) = Processing.AmplitudeSpectrum(tr, dt);
        double a20 = a[Array.FindIndex(f, x => x >= 20)], a90 = a[Array.FindIndex(f, x => x >= 90)];
        Assert.True(a90 < 0.02 * a20, $"20Hz {a20} 90Hz {a90}");
    }

    [Fact]
    public void Hilbert_ComplexTraceAttributes()
    {
        int n = 1024; double dt = 2;
        var tr = new float[n];
        for (int i = 0; i < n; i++) tr[i] = (float)(3 * Math.Cos(2 * Math.PI * 30 * i * dt / 1000));
        var env = Attributes.InstantaneousAmplitude(tr);
        var freq = Attributes.InstantaneousFrequency(tr, dt);
        var q = Attributes.Hilbert(tr);
        for (int i = 200; i < 800; i += 37)
        {
            Assert.Equal(3, env[i], 1);
            Assert.Equal(30, freq[i], 0);
            Assert.InRange(q[i] - 3 * Math.Sin(2 * Math.PI * 30 * i * dt / 1000), -0.05, 0.05);
        }
        var ph = Attributes.InstantaneousPhase(tr);
        Assert.InRange(ph[500], -180, 180);
        var rms = Attributes.RmsAmplitude(tr, 51);
        Assert.Equal(3 / Math.Sqrt(2), rms[500], 1);
    }

    [Fact]
    public void Agc_ProducesUnitRms()
    {
        var tr = Enumerable.Range(0, 500).Select(i => (float)(Math.Exp(-i / 100.0) * Math.Sin(i * 0.3))).ToArray();
        Processing.Agc(tr, 50);
        var rms = Attributes.RmsAmplitude(tr, 50);
        Assert.InRange(rms[250], 0.8, 1.2);
        Assert.InRange(rms[450], 0.8, 1.2);
    }

    [Fact]
    public void Semblance_PicksCorrectVelocity_And_NmoFlattens()
    {
        var offsets = Enumerable.Range(0, 30).Select(i => 50.0 + i * 100).ToArray();
        var g = SyntheticSeismic.Gather(offsets, [(600, 2200, 1.0), (1200, 2800, -0.8)], 400, 4);
        var vels = Enumerable.Range(0, 61).Select(i => 1500.0 + i * 50).ToArray();
        var s = VelocityAnalysis.Semblance(g, vels, 2);
        var picks = VelocityAnalysis.PickSemblance(s, vels, 4, 0.5);
        Assert.Contains(picks, p => Math.Abs(p.TimeMs - 600) <= 20 && Math.Abs(p.VelocityMps - 2200) <= 100);
        Assert.Contains(picks, p => Math.Abs(p.TimeMs - 1200) <= 20 && Math.Abs(p.VelocityMps - 2800) <= 150);
        var vfun = VelocityAnalysis.VelocityFunction([new VelocityPick(600, 2200, 1), new VelocityPick(1200, 2800, 1)], g.SampleCount, 4);
        var nmo = VelocityAnalysis.NmoCorrect(g, vfun, 0.6);
        var stack = VelocityAnalysis.Stack(nmo);
        int peak = Array.IndexOf(stack, stack.Max());
        Assert.InRange(peak, 148, 152); // 600 ms / 4 ms
    }

    [Fact]
    public void Dix_RecoversIntervalVelocity()
    {
        double[] t = [400, 800, 1200];
        double[] vint = [2000, 3000, 3500];
        var vrms = VelocityAnalysis.RmsFromInterval(t, vint);
        Assert.Equal(Math.Sqrt((4e6 * 400 + 9e6 * 400) / 800), vrms[1], 6);
        var back = VelocityAnalysis.Dix(t, vrms);
        for (int i = 0; i < 3; i++) Assert.Equal(vint[i], back[i], 6);
    }

    [Fact]
    public void TimeDepth_FromSonic_And_CheckshotCalibration()
    {
        var depth = Enumerable.Range(0, 1001).Select(i => 1000.0 + i).ToArray();
        var dt = depth.Select(_ => 400.0).ToArray(); // µs/m → 2500 m/s
        var td = TimeDepthRelation.FromSonic(depth, dt, 800);
        Assert.Equal(1600, td.TwtAtDepth(2000), 6);
        Assert.Equal(1500, td.DepthAtTwt(1200), 6);
        Assert.Equal(2500, td.IntervalVelocity()[500], 6);
        var cs = TimeDepthRelation.FromCheckshots([1000, 2000], [410, 810]); // TWT 820, 1620
        var cal = td.CalibrateTo(cs);
        Assert.Equal(820, cal.TwtAtDepth(1000), 6);
        Assert.Equal(1620, cal.TwtAtDepth(2000), 6);
    }

    [Fact]
    public void SyntheticSeismogram_PeakAtImpedanceIncrease()
    {
        var depth = Enumerable.Range(0, 801).Select(i => 1000 + i * 0.5).ToArray();
        var dt = depth.Select(d => d < 1200 ? 400.0 : 300.0).ToArray();      // µs/m
        var rho = depth.Select(d => d < 1200 ? 2.3 : 2.5).ToArray();
        var syn = WellTie.Synthetic(depth, dt, rho, Wavelets.Ricker(30, 2), 2, startTwtMs: 800);
        double tInterface = 800 + 2 * 200 * 400e-3; // 960 ms
        int peak = Array.IndexOf(syn.Trace, syn.Trace.Max());
        Assert.InRange(syn.TimeMs[peak], tInterface - 2.5, tInterface + 2.5);
        Assert.True(syn.Reflectivity.Max() > 0.15);
        var (shift, corr) = WellTie.BestShift(syn.Trace, syn.Trace.Select((_, i) => i >= 5 ? syn.Trace[i - 5] : 0).ToArray(), 2, 30);
        Assert.Equal(10, shift, 6);
        Assert.True(corr > 0.95);
    }

    [Fact]
    public void Kirchhoff_CollapsesDiffraction()
    {
        int nt = 101, ns = 300; double dx = 12.5, dtMs = 4, v = 2000;
        double tApex = 0.4; int apex = 50;
        var w = Wavelets.Ricker(25, dtMs);
        var sec = new float[nt * ns];
        for (int i = 0; i < nt; i++)
        {
            var r = new double[ns];
            double x = (i - apex) * dx;
            double t = Math.Sqrt(tApex * tApex + 4 * x * x / (v * v));
            int k = (int)Math.Round(t / (dtMs / 1000));
            if (k < ns) r[k] = 1;
            var tr = Convolution.Same(r, w);
            for (int s = 0; s < ns; s++) sec[i * ns + s] = (float)tr[s];
        }
        var mig = Migration.KirchhoffTime2D(sec, nt, ns, dx, dtMs, v, 60);
        int best = 0;
        for (int i = 0; i < mig.Length; i++) if (Math.Abs(mig[i]) > Math.Abs(mig[best])) best = i;
        Assert.InRange(best / ns, apex - 1, apex + 1);
        Assert.InRange(best % ns, 95, 105);
        // energy is focused: apex trace much stronger than a far trace at the same time after migration
        double apexE = 0, farE = 0;
        for (int s = 90; s < 110; s++) { apexE += mig[apex * ns + s] * mig[apex * ns + s]; farE += mig[(apex + 30) * ns + s] * mig[(apex + 30) * ns + s]; }
        Assert.True(apexE > 20 * farE);
    }

    [Fact]
    public void HorizonTracking_2D_FollowsDippingReflector()
    {
        var sec = SyntheticSeismic.Section2D(80, 300, 4, faultTrace: 1000, noiseLevel: 0.01);
        // reflector 3: t = 720 + 0.9 * trace - bump  (trace 0 → 180 samples); it is a positive RC → peak
        double seed = (720 - 40 * Math.Exp(-Math.Pow((0 - 80 * 0.35) / (80 * 0.15), 2))) / 4;
        var picks = HorizonTracker.Track2D(sec.Data, 80, 300, 0, seed, new HorizonTrackingOptions(HorizonEvent.Peak, 3, 5, 0.6));
        Assert.All(picks, p => Assert.False(double.IsNaN(p)));
        for (int t = 0; t < 80; t += 10)
        {
            double expected = (720 + 0.9 * t - 40 * Math.Exp(-Math.Pow((t - 80 * 0.35) / (80 * 0.15), 2))) / 4;
            Assert.Equal(expected, picks[t], 0);
        }
    }

    [Fact]
    public void HorizonTracking_3D_And_Coherence()
    {
        var vol = SyntheticSeismic.Volume3D(20, 24, 160, faultThrowMs: 0);
        // reflector at t = 200 + 0.8 i + 0.3 j ms (positive RC)
        var h = HorizonTracker.Track3D(vol, 5, 5, (200 + 0.8 * 5 + 0.3 * 5) / 4.0);
        Assert.True(h.Coverage > 0.98, $"coverage {h.Coverage}");
        Assert.InRange(h[15, 20], (200 + 0.8 * 15 + 0.3 * 20) / 4.0 - 0.5, (200 + 0.8 * 15 + 0.3 * 20) / 4.0 + 0.5);
        var times = h.ToTimeMs(4);
        Assert.InRange(times[15 * 24 + 20], 218 - 2, 218 + 2);

        var sec = SyntheticSeismic.Section2D(120, 500, 4, noiseLevel: 0.0);
        var coh = Attributes.Coherence2D(sec.Data, 120, 500, 1, 4);
        // fault at trace 70 (shifted reflectors) vs continuous area around trace 30 at reflector ~ 720 ms
        int k = (int)((720 + 0.9 * 70 + 24) / 4);
        double atFault = Enumerable.Range(k - 10, 20).Average(s => coh[69 * 500 + s]);
        double away = Enumerable.Range(k - 10, 20).Average(s => coh[100 * 500 + s]);
        Assert.True(atFault < away, $"fault {atFault} vs {away}");
        var c3 = Attributes.Coherence3D(SyntheticSeismic.Volume3D(10, 10, 120), 1, 3);
        Assert.Equal(10, c3.InlineCount);
    }

    [Fact]
    public void DepthConversion_Models()
    {
        var lin = new LinearVelocityModel(1800, 0.6);
        double z = lin.DepthAt(1500);
        Assert.Equal(1500, lin.TwtAt(z), 6);
        Assert.Equal(2000 * 1.0 / 2, new AverageVelocityModel(2000).DepthAt(1000), 9);
        var layered = new IntervalVelocityModel([400, 1000], [2000, 3000]);
        Assert.Equal(400 + 900, layered.DepthAt(1000), 6);
        Assert.Equal(1000, layered.TwtAt(1300), 3);
        var tr = Enumerable.Range(0, 500).Select(i => (float)i).ToArray(); // value = sample index
        var dtr = DepthConversion.TraceToDepth(tr, 4, new AverageVelocityModel(2000), 10, 100);
        Assert.Equal(247.5, dtr[99], 3); // z = 990 m → t = 990 ms → sample 247.5
        var fit = DepthConversion.FitLinearModel([500, 1000, 1500, 2000], [lin.TwtAt(500), lin.TwtAt(1000), lin.TwtAt(1500), lin.TwtAt(2000)]);
        Assert.InRange(fit.V0Mps, 1780, 1820);
    }
}
