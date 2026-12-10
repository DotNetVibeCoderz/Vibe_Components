using OilGas.Core;
using OilGas.Core.Data;
using OilGas.Core.Events;
using OilGas.Core.Plugins;
using OilGas.Core.Units;

namespace OilGas.Core.Tests;

public class UnitTests
{
    [Theory]
    [InlineData(1.0, "bbl", "m3", 0.158987294928)]
    [InlineData(1000.0, "psi", "bar", 68.94757293168)]
    [InlineData(212.0, "degF", "degC", 100.0)]
    [InlineData(0.0, "degC", "degR", 491.67)]
    [InlineData(1.0, "Mcf/d", "m3/d", 28.316846592)]
    [InlineData(1.0, "ppg", "g/cm3", 0.119826427)]
    public void Converts_between_units(double v, string from, string to, double expected) =>
        Assert.Equal(expected, U.Convert(v, U.Parse(from), U.Parse(to)), 6);

    [Fact]
    public void Las_mnemonic_aliases_resolve()
    {
        Assert.True(U.TryParse("M", out var m));
        Assert.Equal(Dimension.Length, m.Dimension);
        Assert.True(U.TryParse("psia", out var p));
        Assert.Equal(U.Psi.Factor, p.Factor);
    }

    [Fact]
    public void Span_conversion_matches_scalar()
    {
        double[] v = [32, 212, 60];
        U.Convert(v, U.Fahrenheit, U.Celsius);
        Assert.Equal(0, v[0], 9);
        Assert.Equal(100, v[1], 9);
        Assert.Equal(15.5555555, v[2], 5);
    }

    [Fact]
    public void Quantity_arithmetic_requires_same_dimension()
    {
        var a = 3000.0.Psi() + 10.0.Bar();
        Assert.Equal(3145.0377, a.In(U.Psi), 3);
        Assert.Throws<InvalidOperationException>(() => 1.0.Psi() + 1.0.Feet());
    }

    [Fact]
    public void Credit_is_present() => Assert.Contains("Kang Fadhil", OilGasInfo.CreditId);
}

public class TimeSeriesTests
{
    private static TimeSeries Build()
    {
        var ts = new TimeSeries("WHP", "psi", 2);
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 10; i++) ts.Add(t0.AddMinutes(i), i * 10);
        return ts;
    }

    [Fact]
    public void Interpolates_and_grows()
    {
        var ts = Build();
        Assert.Equal(10, ts.Count);
        Assert.Equal(15, ts.Interpolate(ts.Start.AddSeconds(90)), 9);
    }

    [Fact]
    public void Resamples_with_aggregates()
    {
        var ts = Build();
        var r = ts.Resample(TimeSpan.FromMinutes(5));
        Assert.Equal(2, r.Count);
        Assert.Equal(20, r[0].Value, 9);
        Assert.Equal(70, r[1].Value, 9);
        Assert.Equal(90, ts.Reduce(Aggregate.Max));
        Assert.Equal(45, ts.Reduce(Aggregate.TimeWeightedAverage), 9);
    }

    [Fact]
    public void Rejects_out_of_order_samples()
    {
        var ts = Build();
        Assert.Throws<ArgumentException>(() => ts.Add(ts.Start, 1));
    }
}

public class EventAndPluginTests
{
    private sealed record AlarmRaised(string Tag) : DomainEvent;

    [Fact]
    public void Base_subscribers_receive_derived_events()
    {
        var bus = new EventBus();
        int any = 0, specific = 0;
        using var s1 = bus.Subscribe<IDomainEvent>(_ => any++);
        var s2 = bus.Subscribe<AlarmRaised>(_ => specific++);
        bus.Publish(new AlarmRaised("PT-101"));
        s2.Dispose();
        bus.Publish(new AlarmRaised("PT-102"));
        Assert.Equal(2, any);
        Assert.Equal(1, specific);
    }

    private sealed class HydrostaticPlugin : IOilGasPlugin
    {
        public PluginInfo Info { get; } = new("hydro", "Hydrostatic", "1.0", "Hydrostatic pressure", "Drilling");
        public void Initialize(IPluginHost host) =>
            host.RegisterCalculator("hydrostatic", i => new Dictionary<string, double> { ["psi"] = 0.052 * i["ppg"] * i["tvd_ft"] });
    }

    [Fact]
    public void Plugin_calculators_run()
    {
        var host = new PluginHost();
        host.Register(new HydrostaticPlugin());
        var r = host.Run("hydrostatic", new Dictionary<string, double> { ["ppg"] = 10, ["tvd_ft"] = 10000 });
        Assert.Equal(5200, r["psi"], 6);
    }
}
