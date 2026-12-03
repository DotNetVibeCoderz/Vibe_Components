using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Sensors;

namespace CivilEngineering.DigitalTwin.Synthetic;

/// <summary>Parameters of the synthetic bridge monitoring data generator. All defaults describe a ~40 m concrete span.</summary>
public sealed record SyntheticBridgeOptions
{
    /// <summary>Random seed; identical options produce identical data.</summary>
    public int Seed { get; init; } = 42;
    /// <summary>First vertical bending frequency (Hz).</summary>
    public double NaturalFrequencyHz { get; init; } = 2.0;
    /// <summary>Second mode frequency (Hz); 0 disables it.</summary>
    public double SecondModeFrequencyHz { get; init; } = 7.9;
    /// <summary>Modal damping ratio.</summary>
    public double DampingRatio { get; init; } = 0.02;
    /// <summary>Accelerometer sampling rate (Hz).</summary>
    public double AccelerationSamplingRateHz { get; init; } = 100;
    /// <summary>RMS of the ambient (wind / micro-tremor) structural response (m/s²).</summary>
    public double AmbientAccelerationRms { get; init; } = 0.005;
    /// <summary>Accelerometer white measurement noise RMS (m/s²).</summary>
    public double AccelerationNoiseRms { get; init; } = 0.001;
    /// <summary>Mean vehicle arrival rate (Poisson).</summary>
    public double TrafficEventsPerHour { get; init; } = 240;
    /// <summary>Fraction of heavy vehicles.</summary>
    public double HeavyVehicleFraction { get; init; } = 0.15;
    /// <summary>Peak mid-span strain of a car crossing (µε).</summary>
    public double CarStrain { get; init; } = 8;
    /// <summary>Peak mid-span strain of a heavy vehicle crossing (µε).</summary>
    public double HeavyVehicleStrain { get; init; } = 60;
    /// <summary>Crossing duration (s): (span + vehicle length) / speed.</summary>
    public double CrossingDurationSeconds { get; init; } = 2.5;
    /// <summary>Daily mean air temperature (°C).</summary>
    public double MeanTemperatureC { get; init; } = 28;
    /// <summary>Half the daily temperature swing (°C).</summary>
    public double DailyTemperatureAmplitudeC { get; init; } = 6;
    /// <summary>Hour of the daily temperature maximum (local solar time).</summary>
    public double PeakTemperatureHour { get; init; } = 14;
    /// <summary>Apparent thermal strain per °C relative to the mean temperature (µε/°C, partially restrained).</summary>
    public double ThermalStrainPerDegree { get; init; } = 4;
    /// <summary>Strain gauge noise RMS (µε).</summary>
    public double StrainNoiseRms { get; init; } = 1.5;
    /// <summary>Temperature sensor noise RMS (°C).</summary>
    public double TemperatureNoiseRms { get; init; } = 0.05;
    /// <summary>Relative frequency change per °C above the mean (environmental effect; typical −0.1 %/°C). 0 disables.</summary>
    public double FrequencyTemperatureCoefficient { get; init; }
    /// <summary>When set, the natural frequencies drop by <see cref="DamageFrequencyDrop"/> from this time on.</summary>
    public DateTimeOffset? DamageAt { get; init; }
    /// <summary>Relative frequency drop after <see cref="DamageAt"/> (e.g. 0.08 = 8 %, about 15 % stiffness loss).</summary>
    public double DamageFrequencyDrop { get; init; } = 0.08;
    /// <summary>When set, a permanent strain offset (e.g. bearing seizure / crack opening) appears at this time.</summary>
    public DateTimeOffset? StrainAnomalyAt { get; init; }
    /// <summary>Magnitude of the strain anomaly (µε).</summary>
    public double StrainAnomalyMagnitude { get; init; } = 120;
}

/// <summary>A vehicle crossing.</summary>
/// <param name="Time">Time the vehicle enters the span.</param>
/// <param name="Heavy">Heavy vehicle (truck / bus).</param>
/// <param name="PeakStrain">Peak mid-span strain caused (µε).</param>
public readonly record struct TrafficEvent(DateTimeOffset Time, bool Heavy, double PeakStrain);

/// <summary>A generated dataset with uniformly sampled channels.</summary>
/// <param name="Start">Start time.</param>
/// <param name="Acceleration">Vertical mid-span acceleration (m/s²) at <paramref name="AccelerationRateHz"/>.</param>
/// <param name="AccelerationRateHz">Acceleration sampling rate.</param>
/// <param name="Strain">Mid-span bottom-flange strain (µε) at <paramref name="SlowRateHz"/>.</param>
/// <param name="Temperature">Air temperature (°C) at <paramref name="SlowRateHz"/>.</param>
/// <param name="SlowRateHz">Strain / temperature sampling rate.</param>
/// <param name="Traffic">Vehicle crossings in the window.</param>
public sealed record SyntheticDataset(DateTimeOffset Start, double[] Acceleration, double AccelerationRateHz, double[] Strain, double[] Temperature,
    double SlowRateHz, IReadOnlyList<TrafficEvent> Traffic)
{
    /// <summary>Converts a uniformly sampled channel into sensor readings.</summary>
    public static IEnumerable<SensorReading> ToReadings(string sensorId, DateTimeOffset start, double rateHz, double[] values)
    {
        double dt = TimeSpan.TicksPerSecond / rateHz;
        for (int i = 0; i < values.Length; i++)
            yield return new SensorReading(sensorId, start.AddTicks((long)Math.Round(i * dt)), values[i]);
    }
}

/// <summary>
/// Deterministic synthetic monitoring data for a bridge with known dynamics: modal acceleration response
/// (exact discrete-time resonators, impulse-invariant, driven by ambient white noise and traffic impulses),
/// quasi-static traffic strain pulses, a daily temperature cycle with thermal strain, measurement noise, and
/// optional damage (frequency drop) and strain anomalies. Ideal for demos and tests of anomaly detection and
/// natural-frequency identification, because the ground truth is known.
/// </summary>
public sealed class SyntheticBridgeGenerator(SyntheticBridgeOptions? options = null)
{
    /// <summary>The options in use.</summary>
    public SyntheticBridgeOptions Options { get; } = options ?? new SyntheticBridgeOptions();

    /// <summary>Generates all channels for a window.</summary>
    public SyntheticDataset Generate(DateTimeOffset start, TimeSpan duration, double slowRateHz = 1.0)
    {
        var traffic = TrafficEvents(start, duration);
        var temperature = Temperature(start, duration, slowRateHz);
        var strain = Strain(start, duration, slowRateHz, traffic);
        var accel = Acceleration(start, duration, traffic);
        return new SyntheticDataset(start, accel, Options.AccelerationSamplingRateHz, strain, temperature, slowRateHz, traffic);
    }

    /// <summary>Poisson vehicle arrivals in the window (deterministic for the seed and start time).</summary>
    public IReadOnlyList<TrafficEvent> TrafficEvents(DateTimeOffset start, TimeSpan duration)
    {
        var o = Options;
        var rng = Rng(1, start);
        var list = new List<TrafficEvent>();
        if (o.TrafficEventsPerHour <= 0) return list;
        double meanGap = 3600.0 / o.TrafficEventsPerHour;
        double t = -meanGap * Math.Log(1 - rng.NextDouble());
        while (t < duration.TotalSeconds)
        {
            bool heavy = rng.NextDouble() < o.HeavyVehicleFraction;
            double peak = (heavy ? o.HeavyVehicleStrain : o.CarStrain) * (0.7 + 0.6 * rng.NextDouble());
            list.Add(new TrafficEvent(start.AddSeconds(t), heavy, peak));
            t += -meanGap * Math.Log(1 - rng.NextDouble());
        }
        return list;
    }

    /// <summary>Air temperature (°C): daily sinusoid peaking at <see cref="SyntheticBridgeOptions.PeakTemperatureHour"/> plus noise.</summary>
    public double[] Temperature(DateTimeOffset start, TimeSpan duration, double rateHz = 1.0)
    {
        int n = SampleCount(duration, rateHz);
        var rng = Rng(2, start);
        var result = new double[n];
        for (int i = 0; i < n; i++)
            result[i] = TemperatureAt(start.AddSeconds(i / rateHz)) + Options.TemperatureNoiseRms * Gaussian(rng);
        return result;
    }

    /// <summary>Noise-free air temperature at a time (°C).</summary>
    public double TemperatureAt(DateTimeOffset time)
    {
        double hour = time.UtcDateTime.TimeOfDay.TotalHours;
        return Options.MeanTemperatureC + Options.DailyTemperatureAmplitudeC * Math.Cos(2 * Math.PI * (hour - Options.PeakTemperatureHour) / 24);
    }

    /// <summary>Mid-span strain (µε): thermal + traffic half-sine pulses + anomaly offset + noise.</summary>
    public double[] Strain(DateTimeOffset start, TimeSpan duration, double rateHz = 1.0, IReadOnlyList<TrafficEvent>? traffic = null)
    {
        var o = Options;
        traffic ??= TrafficEvents(start, duration);
        int n = SampleCount(duration, rateHz);
        var rng = Rng(3, start);
        var result = new double[n];
        for (int i = 0; i < n; i++)
        {
            var t = start.AddSeconds(i / rateHz);
            double v = o.ThermalStrainPerDegree * (TemperatureAt(t) - o.MeanTemperatureC);
            if (o.StrainAnomalyAt is { } a && t >= a) v += o.StrainAnomalyMagnitude;
            result[i] = v + o.StrainNoiseRms * Gaussian(rng);
        }
        // Add traffic pulses only where they overlap samples (O(events × samples per crossing)).
        foreach (var e in traffic)
        {
            double t0 = (e.Time - start).TotalSeconds;
            int i0 = Math.Max(0, (int)Math.Ceiling(t0 * rateHz));
            int i1 = Math.Min(n - 1, (int)Math.Floor((t0 + o.CrossingDurationSeconds) * rateHz));
            for (int i = i0; i <= i1; i++)
            {
                double phase = (i / rateHz - t0) / o.CrossingDurationSeconds;
                if (phase is >= 0 and <= 1) result[i] += e.PeakStrain * Math.Sin(Math.PI * phase);
            }
        }
        return result;
    }

    /// <summary>Vertical mid-span acceleration (m/s²) sampled at <see cref="SyntheticBridgeOptions.AccelerationSamplingRateHz"/>.</summary>
    public double[] Acceleration(DateTimeOffset start, TimeSpan duration, IReadOnlyList<TrafficEvent>? traffic = null)
    {
        var o = Options;
        double fs = o.AccelerationSamplingRateHz;
        traffic ??= TrafficEvents(start, duration);
        int n = SampleCount(duration, fs);
        var result = new double[n];
        var rng = Rng(4, start);

        // Traffic impulses (heavy vehicles excite the structure much more), placed on the sample grid.
        var impulse = new double[n];
        foreach (var e in traffic)
        {
            int i = (int)Math.Round((e.Time - start).TotalSeconds * fs);
            if (i >= 0 && i < n) impulse[i] += (e.Heavy ? 25.0 : 4.0) * (0.5 + rng.NextDouble());
        }

        AddMode(result, impulse, start, o.NaturalFrequencyHz, 1.0, rng);
        if (o.SecondModeFrequencyHz > 0) AddMode(result, impulse, start, o.SecondModeFrequencyHz, 0.35, rng);
        for (int i = 0; i < n; i++) result[i] += o.AccelerationNoiseRms * Gaussian(rng);
        return result;
    }

    /// <summary>
    /// Adds one mode's response: y[k] = 2r·cos(ω_d·T)·y[k−1] − r²·y[k−2] + g·w[k], with r = e^(−ζω_nT), which is the
    /// impulse-invariant discretisation of an SDOF oscillator. The input gain g is chosen so the ambient part has
    /// the requested RMS (closed-form AR(2) variance).
    /// </summary>
    private void AddMode(double[] y, double[] impulse, DateTimeOffset start, double fn, double weight, Random rng)
    {
        var o = Options;
        double T = 1.0 / o.AccelerationSamplingRateHz;
        double zeta = o.DampingRatio;
        double y1 = 0, y2 = 0;
        double currentF = double.NaN, a1 = 0, a2 = 0, gain = 0;
        int recompute = Math.Max(1, (int)o.AccelerationSamplingRateHz); // update coefficients once per second
        for (int k = 0; k < y.Length; k++)
        {
            if (k % recompute == 0)
            {
                var t = start.AddSeconds(k * T);
                double f = fn;
                if (o.FrequencyTemperatureCoefficient != 0) f *= 1 + o.FrequencyTemperatureCoefficient * (TemperatureAt(t) - o.MeanTemperatureC);
                if (o.DamageAt is { } d && t >= d) f *= 1 - o.DamageFrequencyDrop;
                if (f != currentF)
                {
                    currentF = f;
                    double wn = 2 * Math.PI * f;
                    double r = Math.Exp(-zeta * wn * T);
                    double theta = wn * Math.Sqrt(1 - zeta * zeta) * T;
                    a1 = 2 * r * Math.Cos(theta);
                    a2 = -r * r;
                    // Variance of AR(2) driven by unit white noise: (1 − a2) / ((1 + a2)((1 − a2)² − a1²)).
                    double variance = (1 - a2) / ((1 + a2) * ((1 - a2) * (1 - a2) - a1 * a1));
                    gain = o.AmbientAccelerationRms * weight / Math.Sqrt(variance);
                }
            }
            double input = gain * (Gaussian(rng) + impulse[k]);
            double v = a1 * y1 + a2 * y2 + input;
            y2 = y1; y1 = v;
            y[k] += v;
        }
    }

    /// <summary>
    /// Builds a demo twin graph (single-span bridge <c>bridge1</c>, span <paramref name="spanLength"/> m) and a sensor
    /// registry with <c>accel_01</c>, <c>strain_01</c> and <c>temp_01</c> at mid-span of <c>bridge1.span1</c>.
    /// </summary>
    public (TwinGraph Graph, SensorRegistry Sensors) CreateDemoBridge(double spanLength = 40)
    {
        var graph = new TwinGraph();
        var bridge = TwinFactory.CreateBridge(graph, "bridge1", BridgeOptions.SingleSpan(spanLength));
        bridge.Set("firstNaturalFrequency", Options.NaturalFrequencyHz);
        var mid = new Vec3(spanLength / 2, 0, 0);
        var sensors = new SensorRegistry();
        sensors.Register(Sensor.Create("accel_01", SensorType.Accelerometer, "bridge1.span1", mid, Options.AccelerationSamplingRateHz) with { Axis = Vec3.UnitZ });
        sensors.Register(Sensor.Create("strain_01", SensorType.Strain, "bridge1.span1", mid + new Vec3(0, 0, -1.2), 1.0));
        sensors.Register(Sensor.Create("temp_01", SensorType.Temperature, "bridge1.span1", mid + new Vec3(0, 2, 0), 1.0));
        return (graph, sensors);
    }

    private Random Rng(int stream, DateTimeOffset start)
    {
        // Deterministic mixing (HashCode is randomised per process, so it must not be used here). SplitMix64 finaliser.
        ulong z = (ulong)Options.Seed * 0x9E3779B97F4A7C15UL ^ (ulong)stream * 0xBF58476D1CE4E5B9UL ^ (ulong)start.UtcTicks;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return new Random((int)(z & int.MaxValue));
    }

    private static int SampleCount(TimeSpan duration, double rateHz)
    {
        if (rateHz <= 0) throw new ArgumentOutOfRangeException(nameof(rateHz));
        return Math.Max(0, (int)Math.Floor(duration.TotalSeconds * rateHz));
    }

    private static double Gaussian(Random rng)
    {
        // Box–Muller transform.
        double u1 = 1.0 - rng.NextDouble();
        double u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
