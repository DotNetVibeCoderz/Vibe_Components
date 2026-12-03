using CivilEngineering.Core.Mathematics;
using CivilEngineering.Transport.Network;
using CivilEngineering.Transport.Simulation;
using CivilEngineering.Transport.Traffic;

namespace CivilEngineering.Transport.Tests;

public class FlowModelTests
{
    [Fact]
    public void Greenshields_capacity_and_branches()
    {
        // v_f = 80 km/h, k_j = 120 veh/km: q_max = 80·120/4 = 2400 veh/h at k = 60, v = 40.
        var m = new Greenshields(80, 120);
        Assert.Equal(2400, m.Capacity, 9);
        Assert.Equal(60, m.CriticalDensity, 12);
        Assert.Equal(40, m.CriticalSpeed, 12);
        // q = 1800: k² − 120k + 2700 = 0 → k = 30 or 90.
        var (u, c) = m.DensitiesForFlow(1800)!.Value;
        Assert.Equal(30, u, 1e-6);
        Assert.Equal(90, c, 1e-6);
        Assert.Null(m.DensitiesForFlow(2500));
        Assert.Equal(30, m.DensityAtSpeed(60), 12);
    }

    [Fact]
    public void Greenberg_and_underwood_capacities()
    {
        var g = new Greenberg(30, 150);  // k_c = k_j/e, q_max = v0·k_j/e
        Assert.Equal(150 / Math.E, g.CriticalDensity, 12);
        Assert.Equal(30 * 150 / Math.E, g.Capacity, 1e-9);
        Assert.Equal(30, g.CriticalSpeed, 1e-9);
        var w = new Underwood(90, 40);   // q_max = v_f·k_0/e at k_0
        Assert.Equal(90 * 40 / Math.E, w.Capacity, 1e-9);
        var sample = w.Sample(51);
        Assert.Equal(51, sample.Flow.Length);
        Assert.Equal(w.Capacity, sample.Flow.Max(), w.Capacity * 0.01);
    }

    [Fact]
    public void Calibration_recovers_model_parameters()
    {
        double[] k = [10, 25, 40, 60, 80, 100];
        var gs = Greenshields.Fit(k, [.. k.Select(x => 75 * (1 - x / 130))]);
        Assert.Equal(75, gs.FreeFlowSpeed, 1e-9);
        Assert.Equal(130, gs.JamDensity, 1e-9);
        var gb = Greenberg.Fit(k, [.. k.Select(x => 28 * Math.Log(140 / x))]);
        Assert.Equal(28, gb.OptimumSpeed, 1e-9);
        Assert.Equal(140, gb.JamDensity, 1e-6);
        var uw = Underwood.Fit(k, [.. k.Select(x => 85 * Math.Exp(-x / 45))]);
        Assert.Equal(85, uw.FreeFlowSpeed, 1e-9);
        Assert.Equal(45, uw.OptimumDensity, 1e-9);
    }
}

public class PkjiWebsterTests
{
    [Fact]
    public void Pkji_divided_road_capacity_hand_calculation()
    {
        // 4/2T, 3.5 m lanes, medium side friction, 1.0 m shoulder, 2 M city:
        // C = 1650·2 × 1.00 × 1.00 × 0.95 × 1.00 = 3135 skr/jam per direction.
        var r = PkjiUrbanRoad.Capacity(new UrbanRoadSegment(UrbanRoadType.FourLaneDivided, 3.5, SideFrictionClass.Medium, 1.0, false, 2.0), 2500);
        Assert.Equal(3135, r.Capacity, 1e-9);
        Assert.Equal(2500 / 3135.0, r.DegreeOfSaturation!.Value, 1e-12);
        Assert.Equal('D', r.LevelOfService);
        Assert.True(r.MeetsDesignTarget);
    }

    [Fact]
    public void Pkji_two_lane_undivided_hand_calculation()
    {
        // 2/2TT, 7 m, 60/40 split, low SF, kerb 1.0 m, 0.8 M city: 2900 × 1.00 × 0.94 × 0.92 × 0.94.
        var r = PkjiUrbanRoad.Capacity(new UrbanRoadSegment(UrbanRoadType.TwoLaneUndivided, 7, SideFrictionClass.Low, 1.0, true, 0.8, 0.6));
        Assert.Equal(2900 * 0.94 * 0.92 * 0.94, r.Capacity, 1e-9);
        Assert.Null(r.DegreeOfSaturation);
        Assert.Equal(0.97, PkjiUrbanRoad.Capacity(new UrbanRoadSegment(UrbanRoadType.TwoLaneUndivided, 7, SideFrictionClass.Low, 1.0, true, 2, 0.55)).SplitFactor, 12);
        Assert.Equal(1000 + 1.3 * 100 + 0.40 * 300, PkjiUrbanRoad.EquivalentFlow(UrbanRoadType.TwoLaneUndivided, 1000, 100, 300, 7), 12);
    }

    [Fact]
    public void Webster_optimum_cycle_and_green_split()
    {
        // y = 0.30 and 0.25, L = 2·5 = 10 s: c0 = (1.5·10 + 5)/(1 − 0.55) = 44.44 s; greens split 30:25 of 34.44 s.
        var plan = Webster.Design([new SignalPhase("N-S", 540, 1800), new SignalPhase("E-W", 450, 1800)], lostTimePerPhase: 5);
        Assert.Equal(20 / 0.45, plan.CycleLength, 1e-9);
        Assert.Equal(0.55, plan.TotalFlowRatio, 1e-12);
        Assert.Equal((20 / 0.45 - 10) * 0.30 / 0.55, plan.Phases[0].EffectiveGreen, 1e-9);
        Assert.Equal(plan.CycleLength - plan.LostTime, plan.Phases.Sum(p => p.EffectiveGreen), 1e-9);
        Assert.Throws<ArgumentOutOfRangeException>(() => Webster.OptimumCycle(10, 1.0));
    }

    [Fact]
    public void Webster_delay_hand_calculation()
    {
        // c = 60, λ = 0.5, q = 600, s = 1800 → x = 2/3:
        // 60·0.25/(2·(2/3)) = 11.25; x²/(2q(1−x)) = 4.0; 0.65(60/q²)^(1/3)x^4.5 = 1.3554 → d = 13.895 s.
        Assert.Equal(13.895, Webster.Delay(60, 0.5, 600, 1800), 2e-3);
        Assert.Equal('B', Webster.LevelOfService(13.9));
        Assert.True(double.IsPositiveInfinity(Webster.Delay(60, 0.3, 600, 1800)));
    }
}

public class MicrosimulationTests
{
    [Fact]
    public void Free_flow_single_lane_runs_at_desired_speed_without_collisions()
    {
        var r = TrafficSimulation.Run(new SimulationSettings(RoadLength: 1500, Lanes: 1, Inflow: 300, Duration: 600, TruckFraction: 0, DesiredSpeedSpread: 0, Seed: 3));
        Assert.True(r.MinimumGap >= 0);
        Assert.True(r.VehiclesExited > 20);
        double v = r.Series.Skip(3).Where(p => !double.IsNaN(p.MeanSpeed)).Average(p => p.MeanSpeed);
        Assert.InRange(v, 40, 50.5);
        Assert.Equal(0, r.LaneChanges);
        Assert.Equal(0, r.UnservedDemand);
    }

    [Fact]
    public void Simulation_is_deterministic_for_a_seed()
    {
        var s = new SimulationSettings(Inflow: 2000, Duration: 300, Seed: 42, Signal: new SignalSettings(600, 60, 30));
        var a = TrafficSimulation.Run(s);
        var b = TrafficSimulation.Run(s);
        Assert.Equal(a.VehiclesEntered, b.VehiclesEntered);
        Assert.Equal(a.LaneChanges, b.LaneChanges);
        Assert.Equal(a.Frames[^1].Vehicles, b.Frames[^1].Vehicles);
        var c = TrafficSimulation.Run(s with { Seed = 43 });
        Assert.False(a.Frames[^1].Vehicles.SequenceEqual(c.Frames[^1].Vehicles));
    }

    [Fact]
    public void Red_signal_builds_a_queue_and_stops_traffic()
    {
        var sig = new SignalSettings(Position: 700, CycleLength: 90, GreenTime: 40, Offset: 0);
        var r = TrafficSimulation.Run(new SimulationSettings(RoadLength: 1000, Lanes: 2, Inflow: 1500, Duration: 900, Signal: sig, Seed: 9, AggregationInterval: 30, FrameInterval: 1));
        Assert.True(r.MinimumGap >= -1e-6);
        Assert.True(r.Series.Max(p => p.QueueLength) > 30);
        // Vehicles stop behind the stop line: no stopped vehicle is ever found past it (there is no downstream bottleneck).
        foreach (var f in r.Frames.Where(f => !f.SignalGreen))
            Assert.DoesNotContain(f.Vehicles, v => v.Position > 700.01 && v.Speed < 0.5);
        Assert.Contains(r.Frames.Where(f => !f.SignalGreen), f => f.Vehicles.Any(v => v.Speed < 0.5 && v.Position > 650));
        // Average discharge flow cannot exceed the green share of a reasonable saturation flow (2 lanes × 2200 veh/h × 40/90).
        Assert.True(r.VehiclesExited / (900 / 3600.0) < 2 * 2200 * 40 / 90.0 + 300);
    }

    [Fact]
    public void Slow_trucks_trigger_mobil_lane_changes()
    {
        var r = TrafficSimulation.Run(new SimulationSettings(RoadLength: 2000, Lanes: 2, Inflow: 1600, Duration: 600, TruckFraction: 0.3,
            Car: DriverParameters.HighwayCar, TruckDriver: DriverParameters.Truck with { DesiredSpeed = 70 / 3.6 }, Seed: 5));
        Assert.True(r.LaneChanges > 10);
        Assert.True(r.MinimumGap >= 0);
        Assert.Contains(r.Frames[^1].Vehicles, v => v.Lane == 1);
        Assert.All(r.Series, p => Assert.InRange(p.Density, 0, 150));
    }
}

public class NetworkTests
{
    [Fact]
    public void Dijkstra_and_astar_agree_and_astar_visits_fewer_nodes()
    {
        var net = RoadNetwork.Grid(20, 20, 200);
        var d = net.ShortestPath(0, 399);
        var a = net.AStar(0, 399);
        Assert.True(d.Found && a.Found);
        Assert.Equal(38 * 200 / (50 / 3.6), d.Cost, 1e-6); // Manhattan path of 38 links
        Assert.Equal(d.Cost, a.Cost, 1e-6);
        Assert.True(a.NodesVisited < d.NodesVisited);
        Assert.Equal(0, d.Nodes[0]);
        Assert.Equal(399, d.Nodes[^1]);
        Assert.Equal(d.Links.Count + 1, d.Nodes.Count);
    }

    [Fact]
    public void Unreachable_destination_is_reported()
    {
        var net = new RoadNetwork();
        int a = net.AddNode(new Vec2(0, 0)), b = net.AddNode(new Vec2(100, 0));
        net.AddLink(b, a, 50, 1000);
        Assert.False(net.ShortestPath(a, b).Found);
    }

    private static RoadNetwork TwoRoutes()
    {
        // Two parallel routes at 60 km/h: t0 = 600 s (10 km, c = 1000) and 900 s (15 km, c = 2000).
        var net = new RoadNetwork();
        int o = net.AddNode(new Vec2(0, 0)), d = net.AddNode(new Vec2(10000, 0));
        net.AddLink(o, d, 60, 1000, 10000);
        net.AddLink(o, d, 60, 2000, 15000);
        return net;
    }

    [Fact]
    public void All_or_nothing_loads_the_fastest_route()
    {
        var r = TrafficAssignment.AllOrNothing(TwoRoutes(), [new OdDemand(0, 1, 3000)]);
        Assert.Equal(3000, r.LinkFlows[0]);
        Assert.Equal(0, r.LinkFlows[1]);
    }

    [Fact]
    public void Frank_wolfe_reaches_wardrop_user_equilibrium()
    {
        var net = TwoRoutes();
        var r = TrafficAssignment.FrankWolfe(net, [new OdDemand(0, 1, 3000)], gapTolerance: 1e-8, maxIterations: 2000);
        // Reference: solve t1(f) = t2(3000 − f) by bisection (Wardrop's first principle).
        double lo = 0, hi = 3000;
        for (int i = 0; i < 200; i++)
        {
            double m = 0.5 * (lo + hi);
            if (net.Links[0].TravelTime(m) < net.Links[1].TravelTime(3000 - m)) lo = m; else hi = m;
        }
        Assert.Equal(lo, r.LinkFlows[0], 1.0);
        Assert.Equal(3000, r.LinkFlows.Sum(), 1e-6);
        Assert.Equal(r.LinkTimes[0], r.LinkTimes[1], 0.5);
        Assert.True(r.RelativeGap < 1e-6);
        Assert.True(r.GapHistory.Count == r.Iterations);
        // The equilibrium minimises the Beckmann objective relative to the AON solution.
        var aon = TrafficAssignment.AllOrNothing(net, [new OdDemand(0, 1, 3000)]);
        Assert.True(TrafficAssignment.BeckmannObjective(net, r.LinkFlows) < TrafficAssignment.BeckmannObjective(net, aon.LinkFlows));
    }

    [Fact]
    public void Frank_wolfe_on_grid_conserves_demand()
    {
        var net = RoadNetwork.Grid(6, 6, 500, 50, 800);
        var demand = new[] { new OdDemand(0, 35, 1500), new OdDemand(5, 30, 1200), new OdDemand(30, 5, 900) };
        var r = TrafficAssignment.FrankWolfe(net, demand, maxIterations: 300, gapTolerance: 1e-4);
        Assert.True(r.RelativeGap < 1e-3);
        // Flow leaving origin 0 equals its demand.
        double out0 = net.Links.Where(l => l.From == 0).Sum(l => r.LinkFlows[l.Id]);
        Assert.Equal(1500, out0, 1e-6);
        Assert.True(r.TotalTravelTime > 0);
    }
}
