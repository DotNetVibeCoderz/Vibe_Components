namespace CivilEngineering.Transport.Simulation;

/// <summary>Vehicle class.</summary>
public enum VehicleClass
{
    /// <summary>Passenger car.</summary>
    Car,
    /// <summary>Truck or bus.</summary>
    Truck,
}

/// <summary>
/// Intelligent Driver Model and MOBIL parameters (Treiber, Hennecke &amp; Helbing 2000; Kesting,
/// Treiber &amp; Helbing 2007). SI units.
/// </summary>
/// <param name="DesiredSpeed">Desired speed v₀ in m/s.</param>
/// <param name="TimeHeadway">Safe time headway T in s.</param>
/// <param name="MinimumGap">Jam distance s₀ in m.</param>
/// <param name="MaxAcceleration">Maximum acceleration a in m/s².</param>
/// <param name="ComfortableDeceleration">Comfortable deceleration b in m/s².</param>
/// <param name="Exponent">Acceleration exponent δ.</param>
/// <param name="Length">Vehicle length in m.</param>
/// <param name="Politeness">MOBIL politeness factor p.</param>
/// <param name="ChangeThreshold">MOBIL changing threshold Δa_th in m/s².</param>
/// <param name="SafeDeceleration">MOBIL safety limit b_safe in m/s².</param>
public sealed record DriverParameters(
    double DesiredSpeed,
    double TimeHeadway = 1.5,
    double MinimumGap = 2.0,
    double MaxAcceleration = 1.0,
    double ComfortableDeceleration = 1.5,
    double Exponent = 4,
    double Length = 5,
    double Politeness = 0.2,
    double ChangeThreshold = 0.1,
    double SafeDeceleration = 4.0)
{
    /// <summary>Urban car: 50 km/h, T 1.2 s, a 1.5 m/s², b 2.0 m/s².</summary>
    public static DriverParameters UrbanCar => new(50 / 3.6, 1.2, 2.0, 1.5, 2.0);

    /// <summary>Highway car (Treiber &amp; Kesting defaults): 120 km/h, T 1.5 s.</summary>
    public static DriverParameters HighwayCar => new(120 / 3.6);

    /// <summary>Truck: 80 km/h (urban cap applied by speed limit), T 2.0 s, a 0.7, b 1.5, 12 m.</summary>
    public static DriverParameters Truck => new(80 / 3.6, 2.0, 3.0, 0.7, 1.5, 4, 12, 0.3, 0.2, 4.0);

    internal void Validate()
    {
        if (!(DesiredSpeed > 0) || !(TimeHeadway >= 0) || !(MinimumGap >= 0) || !(MaxAcceleration > 0) || !(ComfortableDeceleration > 0) || !(Length > 0))
            throw new ArgumentException("Driver parameters must be positive.");
    }
}

/// <summary>Fixed-time signal at a stop line.</summary>
/// <param name="Position">Stop-line position from the road entrance in m.</param>
/// <param name="CycleLength">Cycle length in s.</param>
/// <param name="GreenTime">Green (incl. amber) time in s.</param>
/// <param name="Offset">Time in s at which the first green starts.</param>
public sealed record SignalSettings(double Position, double CycleLength = 90, double GreenTime = 45, double Offset = 0)
{
    /// <summary>True if the signal shows green at time <paramref name="t"/> (s).</summary>
    public bool IsGreen(double t)
    {
        double p = ((t - Offset) % CycleLength + CycleLength) % CycleLength;
        return p < GreenTime;
    }
}

/// <summary>Microsimulation scenario.</summary>
/// <param name="RoadLength">Road length in m.</param>
/// <param name="Lanes">Number of lanes (same direction).</param>
/// <param name="Inflow">Total demand at the entrance in veh/h (Poisson arrivals).</param>
/// <param name="Duration">Simulated time in s.</param>
/// <param name="TimeStep">Integration step in s (0.1–1).</param>
/// <param name="TruckFraction">Share of trucks (0…1).</param>
/// <param name="Car">Car driver parameters (null = urban car).</param>
/// <param name="TruckDriver">Truck driver parameters (null = truck defaults).</param>
/// <param name="Signal">Optional signalised stop line.</param>
/// <param name="SpeedLimit">Optional speed limit in m/s capping desired speeds.</param>
/// <param name="DesiredSpeedSpread">Relative spread of individual desired speeds (uniform ±).</param>
/// <param name="Seed">Random seed (deterministic).</param>
/// <param name="DetectorPosition">Loop detector position in m for flow counts (null = 90 % of the road, or 20 m after the stop line).</param>
/// <param name="AggregationInterval">Aggregation period of the time series in s.</param>
/// <param name="FrameInterval">Store a vehicle snapshot every this many steps (1 = every step, 0 = none).</param>
public sealed record SimulationSettings(
    double RoadLength = 1000,
    int Lanes = 2,
    double Inflow = 1800,
    double Duration = 600,
    double TimeStep = 0.5,
    double TruckFraction = 0.1,
    DriverParameters? Car = null,
    DriverParameters? TruckDriver = null,
    SignalSettings? Signal = null,
    double? SpeedLimit = null,
    double DesiredSpeedSpread = 0.1,
    ulong Seed = 1,
    double? DetectorPosition = null,
    double AggregationInterval = 60,
    int FrameInterval = 2);

/// <summary>Vehicle state at one instant (display-ready for animation).</summary>
/// <param name="Id">Vehicle id.</param>
/// <param name="Class">Vehicle class.</param>
/// <param name="Lane">Lane index (0 = rightmost/outer).</param>
/// <param name="Position">Front-bumper position from the entrance in m.</param>
/// <param name="Speed">Speed in m/s.</param>
/// <param name="Acceleration">Acceleration in m/s².</param>
/// <param name="Length">Length in m.</param>
public readonly record struct VehicleState(int Id, VehicleClass Class, int Lane, double Position, double Speed, double Acceleration, double Length);

/// <summary>Snapshot of all vehicles.</summary>
/// <param name="Time">Simulation time in s.</param>
/// <param name="SignalGreen">Signal state (true if no signal).</param>
/// <param name="Vehicles">Vehicle states.</param>
public sealed record SimulationFrame(double Time, bool SignalGreen, VehicleState[] Vehicles);

/// <summary>Aggregated traffic measures for one interval.</summary>
/// <param name="Time">End time of the interval in s.</param>
/// <param name="Flow">Flow at the detector in veh/h.</param>
/// <param name="Density">Mean density in veh/km/lane.</param>
/// <param name="MeanSpeed">Space-mean speed in km/h (NaN when the road is empty).</param>
/// <param name="QueueLength">Maximum queue length during the interval in m.</param>
/// <param name="VehiclesOnRoad">Vehicles on the road at the interval end.</param>
public readonly record struct AggregatePoint(double Time, double Flow, double Density, double MeanSpeed, double QueueLength, int VehiclesOnRoad);

/// <summary>Simulation output.</summary>
/// <param name="Frames">Vehicle snapshots for animation.</param>
/// <param name="Series">Aggregated time series.</param>
/// <param name="VehiclesEntered">Vehicles inserted.</param>
/// <param name="VehiclesExited">Vehicles that left the road.</param>
/// <param name="UnservedDemand">Arrivals still waiting to enter at the end (entrance blocked).</param>
/// <param name="LaneChanges">Number of lane changes performed.</param>
/// <param name="MeanTravelTime">Mean travel time over the whole road in s (NaN if none exited).</param>
/// <param name="MinimumGap">Smallest bumper-to-bumper gap observed in m before the collision guard (negative = the model would have collided).</param>
public sealed record SimulationResult(IReadOnlyList<SimulationFrame> Frames, IReadOnlyList<AggregatePoint> Series, int VehiclesEntered, int VehiclesExited, int UnservedDemand, int LaneChanges, double MeanTravelTime, double MinimumGap);

/// <summary>
/// Multi-lane microscopic traffic simulation: IDM car-following
/// a = a_max[1 − (v/v₀)^δ − (s*/s)²], s* = s₀ + vT + vΔv/(2√(ab)) (Treiber et al. 2000), MOBIL
/// lane changing with politeness and safety criteria (Kesting et al. 2007), ballistic position
/// update, Poisson arrivals, and an optional fixed-time signal whose red phase acts as a standing
/// obstacle at the stop line for vehicles able to stop (v²/(2b_safe) &lt; distance). Deterministic for a seed.
/// </summary>
public static class TrafficSimulation
{
    private sealed class Veh
    {
        public int Id;
        public VehicleClass Class;
        public DriverParameters P = null!;
        public double V0;
        public int Lane;
        public double X, V, A;
        public double EnterTime;
        public double LastChange = double.NegativeInfinity;
    }

    /// <summary>Runs the scenario.</summary>
    public static SimulationResult Run(SimulationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var s = settings;
        if (!(s.RoadLength > 10) || s.Lanes < 1 || s.Inflow < 0 || !(s.Duration > 0)) throw new ArgumentException("Invalid road length, lanes, inflow or duration.", nameof(settings));
        if (s.TimeStep is < 0.05 or > 1) throw new ArgumentOutOfRangeException(nameof(settings), "Time step must be within 0.05–1 s.");
        if (s.TruckFraction is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(settings), "Truck fraction must be within 0…1.");
        if (!(s.AggregationInterval >= s.TimeStep)) throw new ArgumentOutOfRangeException(nameof(settings), "Aggregation interval must be at least one step.");
        if (s.Signal is { } sig && (sig.Position <= 0 || sig.Position >= s.RoadLength || !(sig.CycleLength > 0) || sig.GreenTime < 0 || sig.GreenTime > sig.CycleLength))
            throw new ArgumentException("Signal must lie on the road with 0 ≤ green ≤ cycle.", nameof(settings));
        var car = s.Car ?? DriverParameters.UrbanCar;
        var truck = s.TruckDriver ?? DriverParameters.Truck;
        car.Validate();
        truck.Validate();

        var rng = new DeterministicRandom(s.Seed);
        double dt = s.TimeStep;
        int steps = (int)Math.Round(s.Duration / dt);
        double detector = s.DetectorPosition ?? (s.Signal is { } sg ? Math.Min(s.RoadLength - 1, sg.Position + 20) : 0.9 * s.RoadLength);
        var lanes = new List<Veh>[s.Lanes];
        for (int l = 0; l < s.Lanes; l++) lanes[l] = [];
        var frames = new List<SimulationFrame>();
        var series = new List<AggregatePoint>();
        double rate = s.Inflow / 3600.0;
        double nextArrival = rate > 0 ? rng.NextExponential(rate) : double.PositiveInfinity;
        int pending = 0, nextId = 0, entered = 0, exited = 0, changes = 0;
        double travelSum = 0, minGap = double.PositiveInfinity;
        int aggSteps = Math.Max(1, (int)Math.Round(s.AggregationInterval / dt));
        int crossings = 0, aggCount = 0;
        double densSum = 0, speedSum = 0, queueMax = 0;
        int speedSamples = 0;

        for (int step = 1; step <= steps; step++)
        {
            double t = step * dt;
            bool green = s.Signal?.IsGreen(t) ?? true;

            // 1. Arrivals and insertion.
            while (nextArrival <= t) { pending++; nextArrival += rng.NextExponential(rate); }
            while (pending > 0)
            {
                var proto = NewVehicle(rng, s, car, truck);
                if (!TryInsert(lanes, proto, s, green)) break;
                proto.Id = nextId++;
                proto.EnterTime = t;
                pending--;
                entered++;
            }

            // 2. Lane changes (MOBIL), sequential with immediate update.
            if (s.Lanes > 1)
            {
                var all = new List<Veh>();
                foreach (var l in lanes) all.AddRange(l);
                all.Sort((a, b) => b.X.CompareTo(a.X));
                foreach (var v in all)
                {
                    if (t - v.LastChange < 3.0) continue;
                    if (s.Signal is { } sgl && green == false && Math.Abs(sgl.Position - v.X) < 30) continue;
                    double accCur = Accel(v, Leader(lanes[v.Lane], v), s, green);
                    var oldFollower = Follower(lanes[v.Lane], v);
                    double best = 0;
                    int bestLane = -1;
                    foreach (int target in new[] { v.Lane - 1, v.Lane + 1 })
                    {
                        if (target < 0 || target >= s.Lanes) continue;
                        var tl = lanes[target];
                        var lead = LeaderAt(tl, v.X);
                        var fol = FollowerAt(tl, v.X);
                        if (lead is not null && lead.X - lead.P.Length - v.X < 0.5) continue;
                        if (fol is not null && v.X - v.P.Length - fol.X < 0.5) continue;
                        double accNew = AccelWith(v, lead, s, green);
                        double folOld = fol is null ? 0 : AccelWith(fol, lead, s, green);
                        double folNew = fol is null ? 0 : AccelWith(fol, v, s, green);
                        if (fol is not null && folNew < -v.P.SafeDeceleration) continue;
                        double oldFolOld = oldFollower is null ? 0 : AccelWith(oldFollower, v, s, green);
                        double oldFolNew = oldFollower is null ? 0 : AccelWith(oldFollower, Leader(lanes[v.Lane], v), s, green);
                        double gain = accNew - accCur + v.P.Politeness * ((folNew - folOld) + (oldFolNew - oldFolOld));
                        // Slight keep-to-the-outer-lane bias (lane 0) as in MOBIL's asymmetric variant.
                        double bias = target < v.Lane ? 0.05 : -0.05;
                        if (gain + bias > v.P.ChangeThreshold && gain + bias > best) { best = gain + bias; bestLane = target; }
                    }
                    if (bestLane >= 0)
                    {
                        lanes[v.Lane].Remove(v);
                        v.Lane = bestLane;
                        InsertSorted(lanes[bestLane], v);
                        v.LastChange = t;
                        changes++;
                    }
                }
            }

            // 3. Accelerations.
            foreach (var l in lanes)
                for (int i = 0; i < l.Count; i++)
                    l[i].A = AccelWith(l[i], i > 0 ? l[i - 1] : null, s, green);

            // 4. Ballistic update, detector counts, exits.
            foreach (var l in lanes)
            {
                for (int i = 0; i < l.Count; i++)
                {
                    var v = l[i];
                    double xOld = v.X;
                    double vNew = v.V + v.A * dt;
                    if (vNew < 0)
                    {
                        v.X -= 0.5 * v.V * v.V / v.A;
                        v.V = 0;
                    }
                    else
                    {
                        v.X += v.V * dt + 0.5 * v.A * dt * dt;
                        v.V = vNew;
                    }
                    if (i > 0)
                    {
                        var lead = l[i - 1];
                        double maxX = lead.X - lead.P.Length;
                        minGap = Math.Min(minGap, maxX - v.X); // raw gap before the collision guard
                        if (v.X > maxX) { v.X = maxX; v.V = Math.Min(v.V, lead.V); }
                    }
                    if (xOld < detector && v.X >= detector) crossings++;
                }
                while (l.Count > 0 && l[0].X - l[0].P.Length > s.RoadLength)
                {
                    travelSum += t - l[0].EnterTime;
                    exited++;
                    l.RemoveAt(0);
                }
            }

            // 5. Aggregation.
            int onRoad = 0;
            foreach (var l in lanes) { onRoad += l.Count; foreach (var v in l) { speedSum += v.V; speedSamples++; } }
            densSum += onRoad / (s.RoadLength / 1000.0) / s.Lanes;
            queueMax = Math.Max(queueMax, QueueLength(lanes));
            aggCount++;
            if (aggCount == aggSteps || step == steps)
            {
                double period = aggCount * dt;
                series.Add(new AggregatePoint(t, crossings / period * 3600.0, densSum / aggCount,
                    speedSamples > 0 ? speedSum / speedSamples * 3.6 : double.NaN, queueMax, onRoad));
                crossings = 0; aggCount = 0; densSum = 0; speedSum = 0; speedSamples = 0; queueMax = 0;
            }

            if (s.FrameInterval > 0 && step % s.FrameInterval == 0)
            {
                var states = new VehicleState[onRoad];
                int k = 0;
                foreach (var l in lanes)
                    foreach (var v in l)
                        states[k++] = new VehicleState(v.Id, v.Class, v.Lane, v.X, v.V, v.A, v.P.Length);
                frames.Add(new SimulationFrame(t, green, states));
            }
        }

        return new SimulationResult(frames, series, entered, exited, pending, changes,
            exited > 0 ? travelSum / exited : double.NaN, double.IsPositiveInfinity(minGap) ? double.NaN : minGap);
    }

    private static Veh NewVehicle(DeterministicRandom rng, SimulationSettings s, DriverParameters car, DriverParameters truck)
    {
        bool isTruck = rng.NextDouble() < s.TruckFraction;
        var p = isTruck ? truck : car;
        double v0 = p.DesiredSpeed * (1 + s.DesiredSpeedSpread * (2 * rng.NextDouble() - 1));
        if (s.SpeedLimit is { } lim) v0 = Math.Min(v0, lim * (1 + 0.5 * s.DesiredSpeedSpread * (2 * rng.NextDouble() - 1)));
        return new Veh { Class = isTruck ? VehicleClass.Truck : VehicleClass.Car, P = p, V0 = Math.Max(1, v0) };
    }

    private static bool TryInsert(List<Veh>[] lanes, Veh v, SimulationSettings s, bool green)
    {
        int bestLane = -1;
        double bestGap = double.NegativeInfinity;
        for (int l = 0; l < lanes.Length; l++)
        {
            var last = lanes[l].Count > 0 ? lanes[l][^1] : null;
            double gap = last is null ? double.PositiveInfinity : last.X - last.P.Length;
            if (gap > bestGap) { bestGap = gap; bestLane = l; }
        }
        var lane = lanes[bestLane];
        var leader = lane.Count > 0 ? lane[^1] : null;
        double speed;
        if (leader is null) speed = v.V0;
        else
        {
            double gap = bestGap;
            if (gap < v.P.MinimumGap + 1) return false;
            speed = Math.Min(v.V0, Math.Min(leader.V + 2, Math.Max(0, (gap - v.P.MinimumGap) / Math.Max(v.P.TimeHeadway, 0.5))));
        }
        // Do not insert at speed into a red signal that cannot be stopped for.
        if (s.Signal is { } sig && !green)
        {
            double dist = sig.Position;
            speed = Math.Min(speed, Math.Sqrt(2 * v.P.ComfortableDeceleration * Math.Max(0, dist - v.P.MinimumGap)));
        }
        v.Lane = bestLane;
        v.X = 0;
        v.V = speed;
        lane.Add(v);
        return true;
    }

    private static void InsertSorted(List<Veh> lane, Veh v)
    {
        int i = 0;
        while (i < lane.Count && lane[i].X > v.X) i++;
        lane.Insert(i, v);
    }

    private static Veh? Leader(List<Veh> lane, Veh v)
    {
        int i = lane.IndexOf(v);
        return i > 0 ? lane[i - 1] : null;
    }

    private static Veh? Follower(List<Veh> lane, Veh v)
    {
        int i = lane.IndexOf(v);
        return i >= 0 && i + 1 < lane.Count ? lane[i + 1] : null;
    }

    private static Veh? LeaderAt(List<Veh> lane, double x)
    {
        Veh? best = null;
        foreach (var o in lane) { if (o.X > x) best = o; else break; } // lane sorted by descending X
        return best;
    }

    private static Veh? FollowerAt(List<Veh> lane, double x)
    {
        foreach (var o in lane) if (o.X <= x) return o;
        return null;
    }

    private static double Accel(Veh v, Veh? leader, SimulationSettings s, bool green) => AccelWith(v, leader, s, green);

    /// <summary>IDM acceleration of <paramref name="v"/> behind <paramref name="leader"/>, including the red-signal virtual obstacle.</summary>
    private static double AccelWith(Veh v, Veh? leader, SimulationSettings s, bool green)
    {
        var p = v.P;
        double free = 1 - Math.Pow(v.V / v.V0, p.Exponent);
        double gap = double.PositiveInfinity, dv = 0;
        if (leader is not null && leader != v)
        {
            gap = leader.X - leader.P.Length - v.X;
            dv = v.V - leader.V;
        }
        if (s.Signal is { } sig && !green && v.X < sig.Position)
        {
            double d = sig.Position - v.X;
            if (v.V * v.V / (2 * p.SafeDeceleration) < d && d < gap) { gap = d; dv = v.V; }
        }
        if (double.IsPositiveInfinity(gap)) return p.MaxAcceleration * free;
        double sStar = p.MinimumGap + Math.Max(0, v.V * p.TimeHeadway + v.V * dv / (2 * Math.Sqrt(p.MaxAcceleration * p.ComfortableDeceleration)));
        double sEff = Math.Max(gap, 0.1);
        return p.MaxAcceleration * (free - sStar * sStar / (sEff * sEff));
    }

    private static double QueueLength(List<Veh>[] lanes)
    {
        const double slow = 5 / 3.6, link = 15;
        double best = 0;
        foreach (var l in lanes)
        {
            int i = 0;
            while (i < l.Count)
            {
                if (l[i].V >= slow) { i++; continue; }
                double front = l[i].X;
                double rear = l[i].X - l[i].P.Length;
                int j = i + 1;
                while (j < l.Count && l[j].V < slow && rear - l[j].X < link) { rear = l[j].X - l[j].P.Length; j++; }
                best = Math.Max(best, front - rear);
                i = j;
            }
        }
        return best;
    }
}
