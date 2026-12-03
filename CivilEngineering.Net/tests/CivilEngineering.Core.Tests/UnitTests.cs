using CivilEngineering.Core.Units;

namespace CivilEngineering.Core.Tests;

public class UnitTests
{
    [Theory]
    [InlineData(1, "m", "mm", 1000)]
    [InlineData(1, "kN", "kgf", 101.9716213)]
    [InlineData(25, "MPa", "kgf/cm2", 254.9290532)]
    [InlineData(1, "kN*m", "tf*m", 0.1019716213)]
    [InlineData(1, "m3/s", "L/s", 1000)]
    [InlineData(1, "kip", "kN", 4.4482216153)]
    [InlineData(1, "ksi", "MPa", 6.894757293)]
    [InlineData(100, "degC", "degF", 212)]
    [InlineData(0, "degC", "K", 273.15)]
    [InlineData(1, "ha", "m^2", 10000)]
    [InlineData(1, "kN/m^2", "kPa", 1)]
    [InlineData(2400, "kg/m3", "t/m3", 2.4)]
    public void Converts_between_compatible_units(double value, string from, string to, double expected)
    {
        Assert.Equal(expected, UnitConverter.Convert(value, from, to), 6);
    }

    [Fact]
    public void Rejects_incompatible_dimensions()
    {
        Assert.Throws<UnitException>(() => UnitConverter.Convert(1, "kN", "m"));
    }

    [Fact]
    public void Rejects_unknown_symbols()
    {
        Assert.Throws<UnitException>(() => Unit.Parse("furlongs/fortnight"));
    }

    [Fact]
    public void Quantity_arithmetic_tracks_dimensions()
    {
        var force = Quantity.Of(10, "kN");
        var arm = Quantity.Of(2, "m");
        var moment = force * arm;
        Assert.Equal(20, moment.In("kN*m"), 9);
        Assert.Equal(Dimension.Energy, moment.Dimension);
        Assert.Throws<UnitException>(() => force + arm);
    }

    [Fact]
    public void Stress_from_force_over_area()
    {
        var stress = Quantity.Of(300, "kN") / Quantity.Of(0.1, "m^2");
        Assert.Equal(3, stress.In("MPa"), 9);
    }

    [Fact]
    public void Square_root_of_area_is_length()
    {
        Assert.Equal(3, Quantity.Of(9, "m2").Sqrt().In("m"), 12);
    }

    [Fact]
    public void Unit_systems_resolve_by_name()
    {
        Assert.Same(UnitSystem.MKS, UnitSystem.FromName("mks"));
        foreach (var system in UnitSystem.All)
            Assert.True(UnitConverter.AreCompatible(system.Moment, "kN*m"), system.Name);
    }
}
