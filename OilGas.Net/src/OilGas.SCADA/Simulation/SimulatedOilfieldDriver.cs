using OilGas.Core.Data;

namespace OilGas.SCADA.Simulation;

/// <summary>Fault / upset scenarios that can be injected into the simulated field.</summary>
public enum FaultScenario
{
    None,
    /// <summary>Progressive ESP wear on one well: falling rate, rising amps, temperature and vibration.</summary>
    EspDegradation,
    /// <summary>Leak on the export pipeline: outlet flow &lt; inlet flow and a pressure drop downstream of the leak.</summary>
    PipelineLeak,
    /// <summary>Compressor trip: discharge pressure collapses, separator pressure rises, gas is flared.</summary>
    CompressorTrip,
    /// <summary>Separator level control valve sticks: level rises towards HiHi.</summary>
    SeparatorHighLevel,
    /// <summary>Severe slugging on one well: oscillating wellhead pressure and rate.</summary>
    WellSlugging,
}

/// <summary>An active injected fault.</summary>
public sealed record ActiveFault(FaultScenario Scenario, int Target, double Severity, DateTime StartedAt);

/// <summary>Simulation options.</summary>
public sealed record SimulatedOilfieldOptions
{
    public int WellCount { get; init; } = 4;
    public int Seed { get; init; } = 7;
    /// <summary>Simulated seconds per wall-clock second when <see cref="SimulatedOilfieldDriver.AutoAdvance"/> is on.</summary>
    public double TimeScale { get; init; } = 1;
    /// <summary>Random small process upsets (level bumps, vibration spikes, WHP spikes).</summary>
    public bool RandomUpsets { get; init; } = true;
    /// <summary>Multiplier on measurement noise.</summary>
    public double NoiseLevel { get; init; } = 1;
    public DateTime? StartTime { get; init; }
}

/// <summary>
/// Physics-lite live process simulator for an ESP-lifted oil field: wells (WHP, WHT, choke, oil/gas/water rates,
/// ESP current/frequency/intake pressure/motor temperature/vibration), manifold, 3-phase separator, gas compressor,
/// flare and export pipeline with pressure profile. Includes noise, slow trends (decline, water-cut growth, diurnal
/// temperature), random upsets and injectable faults. Addresses equal tag names (e.g. <c>WELL-01.WHP</c>).
/// </summary>
public sealed class SimulatedOilfieldDriver : ScadaDriverBase
{
    private sealed class Well
    {
        public double Pr, Pi, QL0, Wc, Gor;
        public double Choke = 50, ChokeSp = 50, Freq = 55, FreqSp = 55, Run = 1;
        public double Health = 1, Ql, Whp, Wht, Pip, Amps, MotorTemp, Vib, Kw, Slug, WhpBump;
    }

    private readonly object _gate = new();
    private readonly Random _rng;
    private readonly Well[] _wells;
    private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _names = [];
    private readonly List<(string Unit, double Sigma)> _meta = [];
    private double[] _values = [];
    private readonly List<ActiveFault> _faults = [];
    private bool _connected;
    private long _lastWallTicks;
    private double _elapsedDays;

    // facility state
    private double _sepP = 250, _sepLevel = 50, _sepLevelBump, _compDisch = 1150, _compRun = 1, _compVibBump, _flare = 80;
    private double _pipeIn, _pipeOut;

    public SimulatedOilfieldDriver(string name = "SIM", SimulatedOilfieldOptions? options = null) : base(name)
    {
        Options = options ?? new SimulatedOilfieldOptions();
        _rng = new Random(Options.Seed);
        SimulationTime = Options.StartTime ?? DateTime.UtcNow;
        _wells = new Well[Math.Max(1, Options.WellCount)];
        for (int i = 0; i < _wells.Length; i++)
        {
            double f = (i * 0.37) % 1.0;
            _wells[i] = new Well
            {
                Pr = 3200 - 120 * f,
                QL0 = 1600 + 900 * f,
                Wc = 0.22 + 0.35 * ((i * 0.61) % 1.0),
                Gor = 600 + 500 * ((i * 0.29) % 1.0),
                Choke = 45 + 20 * f,
                ChokeSp = 45 + 20 * f,
            };
            _wells[i].Pi = _wells[i].QL0 / (_wells[i].Pr - 1200);
        }
        DefinePoints();
        for (int k = 0; k < 400; k++) Step(5); // warm-up to steady state
        UpdateOutputs();
    }

    public SimulatedOilfieldOptions Options { get; }
    public int WellCount => _wells.Length;
    /// <summary>Current simulated time.</summary>
    public DateTime SimulationTime { get; private set; }
    /// <summary>When true (default), each read advances the simulation by wall-clock elapsed time × <see cref="SimulatedOilfieldOptions.TimeScale"/>.</summary>
    public bool AutoAdvance { get; set; } = true;
    public override bool IsConnected => _connected;
    public IReadOnlyList<string> Addresses => _names;
    public IReadOnlyList<ActiveFault> ActiveFaults { get { lock (_gate) return [.. _faults]; } }

    /// <summary>Tag name of well <paramref name="i"/> (0-based), e.g. <c>WELL-01</c>.</summary>
    public static string WellName(int i) => $"WELL-{i + 1:00}";

    private void Point(string name, string unit, double sigma)
    {
        _index[name] = _names.Count;
        _names.Add(name);
        _meta.Add((unit, sigma));
    }

    private void DefinePoints()
    {
        for (int i = 0; i < _wells.Length; i++)
        {
            var w = WellName(i);
            Point($"{w}.WHP", "psi", 3); Point($"{w}.WHT", "degF", 0.4); Point($"{w}.CHOKE", "%", 0.1);
            Point($"{w}.CHOKE_SP", "%", 0); Point($"{w}.RUN", "", 0);
            Point($"{w}.QO", "bbl/d", 8); Point($"{w}.QG", "Mscf/d", 6); Point($"{w}.QW", "bbl/d", 6);
            Point($"{w}.ESP.FREQ", "Hz", 0.05); Point($"{w}.ESP.FREQ_SP", "Hz", 0);
            Point($"{w}.ESP.AMPS", "A", 0.4); Point($"{w}.ESP.PIP", "psi", 4); Point($"{w}.ESP.TEMP", "degF", 0.5);
            Point($"{w}.ESP.VIB", "mm/s", 0.08); Point($"{w}.ESP.KW", "kW", 1.5);
        }
        Point("MAN-01.PRES", "psi", 1.5);
        Point("SEP-01.PRES", "psi", 1.2); Point("SEP-01.LEVEL", "%", 0.4); Point("SEP-01.TEMP", "degF", 0.3);
        Point("SEP-01.QO", "bbl/d", 10); Point("SEP-01.QW", "bbl/d", 8); Point("SEP-01.QG", "Mscf/d", 8);
        Point("COMP-01.SUCT", "psi", 1.2); Point("COMP-01.DISCH", "psi", 4); Point("COMP-01.VIB", "mm/s", 0.12);
        Point("COMP-01.RUN", "", 0); Point("COMP-01.KW", "kW", 5); Point("COMP-01.TDISCH", "degF", 0.6);
        Point("FLARE.QG", "Mscf/d", 3);
        Point("PIPE-01.PIN", "psi", 2); Point("PIPE-01.P1", "psi", 2); Point("PIPE-01.P2", "psi", 2);
        Point("PIPE-01.P3", "psi", 2); Point("PIPE-01.P4", "psi", 2); Point("PIPE-01.POUT", "psi", 2);
        Point("PIPE-01.QIN", "bbl/d", 10); Point("PIPE-01.QOUT", "bbl/d", 10); Point("PIPE-01.TEMP", "degF", 0.3);
        Point("FIELD.QO", "bbl/d", 0); Point("FIELD.QG", "Mscf/d", 0); Point("FIELD.QW", "bbl/d", 0);
        Point("FIELD.QO_POTENTIAL", "bbl/d", 0); Point("FIELD.POWER", "kW", 0);
        _values = new double[_names.Count];
    }

    /// <summary>Create tag definitions (units, ranges, alarm limits, writable set-points) bound to this driver.</summary>
    public IReadOnlyList<Tag> CreateTags(TimeSpan? scanRate = null)
    {
        var rate = scanRate ?? TimeSpan.FromSeconds(1);
        var tags = new List<Tag>(_names.Count);
        for (int i = 0; i < _names.Count; i++)
        {
            var n = _names[i];
            var (unit, sigma) = _meta[i];
            AlarmLimits? limits = null;
            double? lo = 0, hi = null;
            string suffix = n[(n.IndexOf('.') + 1)..];
            switch (suffix)
            {
                case "WHP": limits = new AlarmLimits { Lo = 150, Hi = 1500, HiHi = 1900, Deadband = 20 }; hi = 2500; break;
                case "ESP.AMPS": limits = new AlarmLimits { Lo = 15, Hi = 78, HiHi = 88, Deadband = 2 }; hi = 120; break;
                case "ESP.TEMP": limits = new AlarmLimits { Hi = 250, HiHi = 280, Deadband = 3 }; hi = 350; break;
                case "ESP.VIB": limits = new AlarmLimits { Hi = 4.5, HiHi = 7, Deadband = 0.3 }; hi = 12; break;
                case "ESP.PIP": limits = new AlarmLimits { Lo = 400, LoLo = 250, Deadband = 20 }; hi = 3500; break;
                case "LEVEL": limits = new AlarmLimits { LoLo = 10, Lo = 20, Hi = 75, HiHi = 88, Deadband = 2 }; hi = 100; break;
                case "PRES" when n.StartsWith("SEP", StringComparison.Ordinal): limits = new AlarmLimits { Lo = 180, Hi = 290, HiHi = 320, Deadband = 4 }; hi = 400; break;
                case "VIB": limits = new AlarmLimits { Hi = 7, HiHi = 11, Deadband = 0.4 }; hi = 20; break;
                case "DISCH": limits = new AlarmLimits { Lo = 900, Hi = 1300, Deadband = 15 }; hi = 1600; break;
                case "POUT": limits = new AlarmLimits { Lo = 600, LoLo = 500, Deadband = 10 }; hi = 1400; break;
                case "QG" when n.StartsWith("FLARE", StringComparison.Ordinal): limits = new AlarmLimits { Hi = 1000, HiHi = 3000, Deadband = 50 }; hi = 10000; break;
                case "CHOKE" or "CHOKE_SP" or "LEVEL_SP": hi = 100; break;
                case "RUN": hi = 1; break;
            }
            bool writable = suffix is "CHOKE_SP" or "ESP.FREQ_SP" or "RUN";
            tags.Add(new Tag(n, n, Name, suffix == "RUN" ? TagDataType.Bool : TagDataType.Float64, unit)
            {
                Limits = limits,
                ScanRate = rate,
                Writable = writable,
                Deadband = sigma * 0.5,
                RangeLow = lo,
                RangeHigh = hi,
                Description = Describe(suffix),
            });
        }
        return tags;
    }

    private static string Describe(string s) => s switch
    {
        "WHP" => "Wellhead pressure", "WHT" => "Wellhead temperature", "CHOKE" => "Choke opening", "CHOKE_SP" => "Choke set-point",
        "QO" => "Oil rate", "QG" => "Gas rate", "QW" => "Water rate", "ESP.FREQ" => "ESP drive frequency", "ESP.FREQ_SP" => "ESP frequency set-point",
        "ESP.AMPS" => "ESP motor current", "ESP.PIP" => "ESP pump intake pressure", "ESP.TEMP" => "ESP motor temperature",
        "ESP.VIB" => "ESP vibration", "ESP.KW" => "ESP power", "PRES" => "Pressure", "LEVEL" => "Liquid level", "TEMP" => "Temperature",
        "SUCT" => "Suction pressure", "DISCH" => "Discharge pressure", "VIB" => "Vibration", "RUN" => "Run status", "KW" => "Power",
        "TDISCH" => "Discharge temperature", "PIN" => "Inlet pressure", "POUT" => "Outlet pressure", "QIN" => "Inlet flow", "QOUT" => "Outlet flow",
        "QO_POTENTIAL" => "Oil production potential", "POWER" => "Total power", _ => s,
    };

    /// <summary>Inject a fault. <paramref name="target"/> is the well index for well faults (0-based).</summary>
    public void InjectFault(FaultScenario scenario, int target = 0, double severity = 1.0)
    {
        if (scenario == FaultScenario.None) { ClearFaults(); return; }
        lock (_gate)
        {
            _faults.RemoveAll(f => f.Scenario == scenario && f.Target == target);
            _faults.Add(new ActiveFault(scenario, Math.Clamp(target, 0, _wells.Length - 1), Math.Max(0.1, severity), SimulationTime));
        }
    }

    /// <summary>Remove all faults of a scenario (equipment is restored: ESP replaced, leak repaired, compressor restarted).</summary>
    public void ClearFault(FaultScenario scenario)
    {
        lock (_gate)
        {
            foreach (var f in _faults)
                if (f.Scenario == scenario && scenario == FaultScenario.EspDegradation) _wells[f.Target].Health = 1;
            _faults.RemoveAll(f => f.Scenario == scenario);
            if (scenario == FaultScenario.CompressorTrip) _compRun = 1;
        }
    }

    public void ClearFaults()
    {
        lock (_gate)
        {
            foreach (var w in _wells) w.Health = 1;
            _faults.Clear();
            _compRun = 1;
        }
    }

    /// <summary>Advance the simulated process by <paramref name="dt"/>.</summary>
    public void Advance(TimeSpan dt)
    {
        if (dt <= TimeSpan.Zero) return;
        lock (_gate)
        {
            double total = dt.TotalSeconds;
            double step = Math.Max(1, total / 3600);
            double done = 0;
            while (done < total - 1e-9)
            {
                double h = Math.Min(step, total - done);
                Step(h);
                done += h;
                SimulationTime = SimulationTime.AddSeconds(h);
            }
            UpdateOutputs();
        }
    }

    private bool HasFault(FaultScenario s, out ActiveFault f)
    {
        foreach (var x in _faults) if (x.Scenario == s) { f = x; return true; }
        f = null!;
        return false;
    }

    private static double Lag(double x, double target, double dt, double tau) => x + (target - x) * (1 - Math.Exp(-dt / tau));

    private double Gauss()
    {
        double u1 = 1.0 - _rng.NextDouble(), u2 = _rng.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    private void Step(double dt)
    {
        double days = dt / 86400;
        _elapsedDays += days;
        double hours = dt / 3600;

        // random upsets (~0.6 per simulated hour)
        if (Options.RandomUpsets && _rng.NextDouble() < 0.6 * hours)
        {
            switch (_rng.Next(3))
            {
                case 0: _sepLevelBump += 6 + 6 * _rng.NextDouble(); break;
                case 1: _compVibBump += 2 + 3 * _rng.NextDouble(); break;
                default: _wells[_rng.Next(_wells.Length)].WhpBump += 60 + 80 * _rng.NextDouble(); break;
            }
        }
        _sepLevelBump = Lag(_sepLevelBump, 0, dt, 300);
        _compVibBump = Lag(_compVibBump, 0, dt, 120);

        bool trip = HasFault(FaultScenario.CompressorTrip, out _);
        if (trip) _compRun = 0;
        double totQo = 0, totQw = 0, totQg = 0, potential = 0, espKw = 0;
        for (int i = 0; i < _wells.Length; i++)
        {
            var w = _wells[i];
            w.Pr = Math.Max(1500, w.Pr - 0.4 * days);
            w.Wc = Math.Min(0.95, w.Wc + 0.0002 * days);
            w.Choke = Lag(w.Choke, Math.Clamp(w.ChokeSp, 5, 100), dt, 20);
            w.Freq = Lag(w.Freq, w.Run > 0.5 ? Math.Clamp(w.FreqSp, 30, 65) : 0, dt, 15);
            w.WhpBump = Lag(w.WhpBump, 0, dt, 90);

            double degradation = 0;
            foreach (var f in _faults)
                if (f.Target == i && f.Scenario == FaultScenario.EspDegradation)
                {
                    w.Health = Math.Max(0.35, w.Health - 0.03 * f.Severity * hours);
                    degradation = 1 - w.Health;
                }
            bool slug = false; double slugSev = 0;
            foreach (var f in _faults) if (f.Target == i && f.Scenario == FaultScenario.WellSlugging) { slug = true; slugSev = f.Severity; }
            w.Slug = slug ? Math.Sin(2 * Math.PI * (SimulationTime - DateTime.UnixEpoch).TotalSeconds / 420.0) * slugSev : 0;

            double chokeEff = 0.35 + 0.65 * Math.Pow(w.Choke / 100, 0.7);
            double decline = Math.Exp(-0.0004 * _elapsedDays);
            double freqRatio = w.Freq / 55;
            double qlTarget = w.Run > 0.5 ? w.QL0 * freqRatio * w.Health * chokeEff * decline * (1 + 0.25 * w.Slug) : 0;
            w.Ql = Lag(w.Ql, Math.Max(0, qlTarget), dt, 60);
            potential += w.QL0 * chokeEff * decline * (1 - w.Wc);
            w.Pip = Lag(w.Pip, w.Pr - w.Ql / w.Pi, dt, 120);
            double c = Math.Max(0.05, w.Choke / 100);
            double dp = 9.4e-6 * Math.Pow(w.Ql / c, 2);
            w.Whp = Math.Min(2400, _sepP + 30 + dp + 120 * w.Slug * slugSev + w.WhpBump);
            double diurnal = 3 * Math.Sin(2 * Math.PI * (SimulationTime.TimeOfDay.TotalHours - 9) / 24);
            w.Wht = Lag(w.Wht == 0 ? 120 : w.Wht, 80 + 90 * w.Ql / (w.Ql + 800) + diurnal, dt, 300);
            double load = w.QL0 > 0 ? w.Ql / w.QL0 : 0;
            w.Amps = w.Freq > 1 ? 22 + 40 * load * freqRatio * freqRatio / Math.Max(0.35, w.Health) * (1 - 0.35 * degradation) + 18 * degradation : 0;
            w.MotorTemp = Lag(w.MotorTemp == 0 ? 190 : w.MotorTemp, w.Freq > 1 ? 175 + 0.55 * w.Amps + 90 * degradation : 150, dt, 600);
            w.Vib = w.Freq > 1 ? 1.1 + 0.4 * freqRatio + 7 * degradation * degradation + 1.5 * degradation : 0.05;
            w.Kw = 1.732 * 2300 * w.Amps * 0.85 / 1000;
            espKw += w.Kw;
            totQo += w.Ql * (1 - w.Wc);
            totQw += w.Ql * w.Wc;
            totQg += w.Ql * (1 - w.Wc) * w.Gor / 1000;
        }

        // separator: level controller holds ~50 % unless LCV sticks
        double levelTarget = 50;
        if (HasFault(FaultScenario.SeparatorHighLevel, out var hl)) levelTarget = Math.Min(97, 70 + 25 * hl.Severity);
        _sepLevel = Lag(_sepLevel, levelTarget + _sepLevelBump, dt, levelTarget > 50 ? 900 : 120);

        // compressor
        if (_compRun > 0.5)
        {
            _compDisch = Lag(_compDisch, 1150 + 0.01 * totQg, dt, 60);
            _sepP = Lag(_sepP, 250, dt, 120);
            _flare = Lag(_flare, 80, dt, 120);
        }
        else
        {
            _compDisch = Lag(_compDisch, _sepP - 5, dt, 45);
            _sepP = Lag(_sepP, 300, dt, 300);
            _flare = Lag(_flare, 80 + totQg, dt, 60);
        }

        // export pipeline
        _pipeIn = Lag(_pipeIn == 0 ? totQo : _pipeIn, totQo, dt, 30);
        double leak = HasFault(FaultScenario.PipelineLeak, out var lk) ? Math.Min(0.4, 0.06 * lk.Severity) : 0;
        _pipeOut = Lag(_pipeOut == 0 ? totQo : _pipeOut, _pipeIn * (1 - leak), dt, 30);

        // totals stored directly
        Set("FIELD.QO", totQo); Set("FIELD.QW", totQw); Set("FIELD.QG", totQg);
        Set("FIELD.QO_POTENTIAL", potential);
        double compKw = _compRun > 0.5 ? 0.12 * totQg + 150 : 0;
        Set("FIELD.POWER", espKw + compKw);
        _leakFraction = leak;
        _compKw = compKw;
        _totQg = totQg; _totQo = totQo; _totQw = totQw;
    }

    private double _leakFraction, _compKw, _totQg, _totQo, _totQw;

    private void Set(string name, double v) => _values[_index[name]] = v;

    private void SetNoisy(string name, double v)
    {
        int i = _index[name];
        double sigma = _meta[i].Sigma * Options.NoiseLevel;
        _values[i] = sigma > 0 ? v + sigma * Gauss() : v;
    }

    private void UpdateOutputs()
    {
        for (int i = 0; i < _wells.Length; i++)
        {
            var w = _wells[i];
            var n = WellName(i);
            SetNoisy($"{n}.WHP", w.Whp); SetNoisy($"{n}.WHT", w.Wht); SetNoisy($"{n}.CHOKE", w.Choke);
            Set($"{n}.CHOKE_SP", w.ChokeSp); Set($"{n}.RUN", w.Run);
            SetNoisy($"{n}.QO", Math.Max(0, w.Ql * (1 - w.Wc))); SetNoisy($"{n}.QW", Math.Max(0, w.Ql * w.Wc));
            SetNoisy($"{n}.QG", Math.Max(0, w.Ql * (1 - w.Wc) * w.Gor / 1000));
            SetNoisy($"{n}.ESP.FREQ", w.Freq); Set($"{n}.ESP.FREQ_SP", w.FreqSp);
            SetNoisy($"{n}.ESP.AMPS", w.Amps); SetNoisy($"{n}.ESP.PIP", w.Pip); SetNoisy($"{n}.ESP.TEMP", w.MotorTemp);
            double vibNoise = 1 + (1 - w.Health) * 4;
            Set($"{n}.ESP.VIB", Math.Max(0, w.Vib + 0.08 * vibNoise * Options.NoiseLevel * Gauss()));
            SetNoisy($"{n}.ESP.KW", w.Kw);
        }
        SetNoisy("MAN-01.PRES", _sepP + 15);
        SetNoisy("SEP-01.PRES", _sepP);
        SetNoisy("SEP-01.LEVEL", Math.Clamp(_sepLevel, 0, 100));
        SetNoisy("SEP-01.TEMP", 140 + 5 * Math.Sin(2 * Math.PI * (SimulationTime.TimeOfDay.TotalHours - 10) / 24));
        SetNoisy("SEP-01.QO", _totQo); SetNoisy("SEP-01.QW", _totQw); SetNoisy("SEP-01.QG", _totQg);
        SetNoisy("COMP-01.SUCT", _sepP - 5);
        SetNoisy("COMP-01.DISCH", _compDisch);
        SetNoisy("COMP-01.VIB", _compRun > 0.5 ? 2.6 + _compVibBump : 0.1);
        Set("COMP-01.RUN", _compRun);
        SetNoisy("COMP-01.KW", _compKw);
        SetNoisy("COMP-01.TDISCH", _compRun > 0.5 ? 245 : 120);
        SetNoisy("FLARE.QG", _flare);

        // pipeline pressure profile (inlet → 4 sensors → outlet), leak at 60 % of length
        double leakSev = _leakFraction / 0.06;
        double pin = 950 + 0.04 * _pipeIn - 35 * leakSev;
        double friction = 120 + 0.03 * _pipeIn;
        double pout = pin - friction - 100 * leakSev;
        SetNoisy("PIPE-01.PIN", pin);
        for (int k = 1; k <= 4; k++)
        {
            double x = k / 5.0;
            double p = pin - friction * x - (x > 0.6 ? 100 * leakSev * (x - 0.6) / 0.4 : 0);
            SetNoisy($"PIPE-01.P{k}", p);
        }
        SetNoisy("PIPE-01.POUT", pout);
        SetNoisy("PIPE-01.QIN", _pipeIn); SetNoisy("PIPE-01.QOUT", _pipeOut);
        SetNoisy("PIPE-01.TEMP", 110 + 4 * Math.Sin(2 * Math.PI * (SimulationTime.TimeOfDay.TotalHours - 10) / 24));
    }

    private void AutoStep()
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Exchange(ref _lastWallTicks, now);
        if (!AutoAdvance || last == 0) return;
        double elapsed = (now - last) / 1000.0 * Options.TimeScale;
        if (elapsed > 0) Advance(TimeSpan.FromSeconds(elapsed));
    }

    /// <summary>Current (noisy) measured value of an address.</summary>
    public double GetValue(string address)
    {
        lock (_gate) return _values[_index[address]];
    }

    /// <summary>All current values keyed by address.</summary>
    public Dictionary<string, double> Snapshot()
    {
        lock (_gate)
        {
            var d = new Dictionary<string, double>(_names.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _names.Count; i++) d[_names[i]] = _values[i];
            return d;
        }
    }

    public override ValueTask ConnectAsync(CancellationToken ct = default)
    {
        _connected = true;
        Interlocked.Exchange(ref _lastWallTicks, Environment.TickCount64);
        return ValueTask.CompletedTask;
    }

    public override ValueTask DisconnectAsync(CancellationToken ct = default) { _connected = false; return ValueTask.CompletedTask; }

    public override ValueTask<TagValue> ReadAsync(string address, CancellationToken ct = default)
    {
        AutoStep();
        TagValue tv;
        lock (_gate)
        {
            tv = _index.TryGetValue(address, out int i)
                ? new TagValue(address, _values[i], SimulationTime)
                : new TagValue(address, double.NaN, SimulationTime, Quality.Bad);
        }
        Notify(tv);
        return ValueTask.FromResult(tv);
    }

    public override ValueTask<IReadOnlyList<TagValue>> ReadManyAsync(IReadOnlyList<string> addresses, CancellationToken ct = default)
    {
        AutoStep();
        var r = new TagValue[addresses.Count];
        lock (_gate)
        {
            for (int k = 0; k < r.Length; k++)
                r[k] = _index.TryGetValue(addresses[k], out int i)
                    ? new TagValue(addresses[k], _values[i], SimulationTime)
                    : new TagValue(addresses[k], double.NaN, SimulationTime, Quality.Bad);
        }
        foreach (var v in r) Notify(v);
        return ValueTask.FromResult<IReadOnlyList<TagValue>>(r);
    }

    /// <summary>Write a set-point: <c>WELL-xx.CHOKE_SP</c> (%), <c>WELL-xx.ESP.FREQ_SP</c> (Hz), <c>WELL-xx.RUN</c> / <c>COMP-01.RUN</c> (0/1).</summary>
    public override ValueTask WriteAsync(string address, double value, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (address.Equals("COMP-01.RUN", StringComparison.OrdinalIgnoreCase))
            {
                if (value > 0.5 && HasFault(FaultScenario.CompressorTrip, out _)) throw new InvalidOperationException("Compressor is tripped; clear the fault first.");
                _compRun = value > 0.5 ? 1 : 0;
                Set("COMP-01.RUN", _compRun);
                return ValueTask.CompletedTask;
            }
            for (int i = 0; i < _wells.Length; i++)
            {
                var n = WellName(i);
                if (!address.StartsWith(n, StringComparison.OrdinalIgnoreCase)) continue;
                var s = address[(n.Length + 1)..].ToUpperInvariant();
                switch (s)
                {
                    case "CHOKE_SP": _wells[i].ChokeSp = Math.Clamp(value, 0, 100); Set(address.ToUpperInvariant(), _wells[i].ChokeSp); return ValueTask.CompletedTask;
                    case "ESP.FREQ_SP": _wells[i].FreqSp = Math.Clamp(value, 30, 65); Set($"{n}.ESP.FREQ_SP", _wells[i].FreqSp); return ValueTask.CompletedTask;
                    case "RUN": _wells[i].Run = value > 0.5 ? 1 : 0; Set($"{n}.RUN", _wells[i].Run); return ValueTask.CompletedTask;
                }
            }
        }
        throw new InvalidOperationException($"Address '{address}' is not writable.");
    }
}
