using System.Collections.Frozen;

namespace OilGas.Core.Units;

/// <summary>
/// Catalog of SI and oilfield units. Oilfield conventions follow SPE/API usage
/// (bbl, scf, psia, ft, cP, mD, °F, °R, STB/d, Mcf/d, ...).
/// </summary>
public static class U
{
    // Length
    public static readonly Unit Meter = new("m", "meter", Dimension.Length, 1);
    public static readonly Unit Kilometer = new("km", "kilometer", Dimension.Length, 1000);
    public static readonly Unit Centimeter = new("cm", "centimeter", Dimension.Length, 0.01);
    public static readonly Unit Millimeter = new("mm", "millimeter", Dimension.Length, 0.001);
    public static readonly Unit Foot = new("ft", "foot", Dimension.Length, 0.3048);
    public static readonly Unit Inch = new("in", "inch", Dimension.Length, 0.0254);
    public static readonly Unit Mile = new("mi", "mile", Dimension.Length, 1609.344);

    // Area
    public static readonly Unit SquareMeter = new("m2", "square meter", Dimension.Area, 1);
    public static readonly Unit SquareFoot = new("ft2", "square foot", Dimension.Area, 0.09290304);
    public static readonly Unit Acre = new("acre", "acre", Dimension.Area, 4046.8564224);
    public static readonly Unit Hectare = new("ha", "hectare", Dimension.Area, 10000);

    // Volume
    public static readonly Unit CubicMeter = new("m3", "cubic meter", Dimension.Volume, 1);
    public static readonly Unit Liter = new("L", "liter", Dimension.Volume, 0.001);
    public static readonly Unit Barrel = new("bbl", "barrel", Dimension.Volume, 0.158987294928);
    public static readonly Unit CubicFoot = new("ft3", "cubic foot", Dimension.Volume, 0.028316846592);
    public static readonly Unit Mcf = new("Mcf", "thousand cubic feet", Dimension.Volume, 28.316846592);
    public static readonly Unit MMcf = new("MMcf", "million cubic feet", Dimension.Volume, 28316.846592);
    public static readonly Unit UsGallon = new("gal", "US gallon", Dimension.Volume, 0.003785411784);
    public static readonly Unit AcreFoot = new("acre-ft", "acre-foot", Dimension.Volume, 1233.48183754752);

    // Mass
    public static readonly Unit Kilogram = new("kg", "kilogram", Dimension.Mass, 1);
    public static readonly Unit Gram = new("g", "gram", Dimension.Mass, 0.001);
    public static readonly Unit Tonne = new("t", "tonne", Dimension.Mass, 1000);
    public static readonly Unit PoundMass = new("lbm", "pound mass", Dimension.Mass, 0.45359237);

    // Time
    public static readonly Unit Second = new("s", "second", Dimension.Time, 1);
    public static readonly Unit Minute = new("min", "minute", Dimension.Time, 60);
    public static readonly Unit Hour = new("h", "hour", Dimension.Time, 3600);
    public static readonly Unit Day = new("d", "day", Dimension.Time, 86400);
    public static readonly Unit Year = new("yr", "year", Dimension.Time, 365.25 * 86400);

    // Temperature (affine)
    public static readonly Unit Kelvin = new("K", "kelvin", Dimension.Temperature, 1);
    public static readonly Unit Celsius = new("degC", "degree Celsius", Dimension.Temperature, 1, 273.15);
    public static readonly Unit Fahrenheit = new("degF", "degree Fahrenheit", Dimension.Temperature, 5.0 / 9.0, 273.15 - 32 * 5.0 / 9.0);
    public static readonly Unit Rankine = new("degR", "degree Rankine", Dimension.Temperature, 5.0 / 9.0);

    // Pressure
    public static readonly Unit Pascal = new("Pa", "pascal", Dimension.Pressure, 1);
    public static readonly Unit Kilopascal = new("kPa", "kilopascal", Dimension.Pressure, 1e3);
    public static readonly Unit Megapascal = new("MPa", "megapascal", Dimension.Pressure, 1e6);
    public static readonly Unit Bar = new("bar", "bar", Dimension.Pressure, 1e5);
    public static readonly Unit Psi = new("psi", "pound per square inch", Dimension.Pressure, 6894.757293168);
    public static readonly Unit Atmosphere = new("atm", "standard atmosphere", Dimension.Pressure, 101325);

    // Density
    public static readonly Unit KgPerM3 = new("kg/m3", "kilogram per cubic meter", Dimension.Density, 1);
    public static readonly Unit GPerCm3 = new("g/cm3", "gram per cubic centimeter", Dimension.Density, 1000);
    public static readonly Unit LbmPerFt3 = new("lbm/ft3", "pound mass per cubic foot", Dimension.Density, 16.01846337);
    public static readonly Unit Ppg = new("ppg", "pound per US gallon", Dimension.Density, 119.826427);

    // Viscosity
    public static readonly Unit PascalSecond = new("Pa.s", "pascal second", Dimension.Viscosity, 1);
    public static readonly Unit Centipoise = new("cP", "centipoise", Dimension.Viscosity, 0.001);

    // Permeability
    public static readonly Unit Darcy = new("D", "darcy", Dimension.Permeability, 9.869233e-13);
    public static readonly Unit Millidarcy = new("mD", "millidarcy", Dimension.Permeability, 9.869233e-16);

    // Volume rate
    public static readonly Unit CubicMeterPerSecond = new("m3/s", "cubic meter per second", Dimension.VolumeRate, 1);
    public static readonly Unit CubicMeterPerDay = new("m3/d", "cubic meter per day", Dimension.VolumeRate, 1.0 / 86400);
    public static readonly Unit BarrelPerDay = new("bbl/d", "barrel per day", Dimension.VolumeRate, 0.158987294928 / 86400);
    public static readonly Unit McfPerDay = new("Mcf/d", "thousand cubic feet per day", Dimension.VolumeRate, 28.316846592 / 86400);
    public static readonly Unit MMcfPerDay = new("MMcf/d", "million cubic feet per day", Dimension.VolumeRate, 28316.846592 / 86400);
    public static readonly Unit GallonPerMinute = new("gpm", "US gallon per minute", Dimension.VolumeRate, 0.003785411784 / 60);

    // Mass rate
    public static readonly Unit KgPerSecond = new("kg/s", "kilogram per second", Dimension.MassRate, 1);
    public static readonly Unit TonnePerDay = new("t/d", "tonne per day", Dimension.MassRate, 1000.0 / 86400);

    // Energy & power
    public static readonly Unit Joule = new("J", "joule", Dimension.Energy, 1);
    public static readonly Unit Kilojoule = new("kJ", "kilojoule", Dimension.Energy, 1e3);
    public static readonly Unit Btu = new("Btu", "British thermal unit", Dimension.Energy, 1055.05585262);
    public static readonly Unit KilowattHour = new("kWh", "kilowatt hour", Dimension.Energy, 3.6e6);
    public static readonly Unit Watt = new("W", "watt", Dimension.Power, 1);
    public static readonly Unit Kilowatt = new("kW", "kilowatt", Dimension.Power, 1e3);
    public static readonly Unit Horsepower = new("hp", "horsepower", Dimension.Power, 745.69987158227);

    // Mechanics
    public static readonly Unit MeterPerSecond = new("m/s", "meter per second", Dimension.Velocity, 1);
    public static readonly Unit FootPerSecond = new("ft/s", "foot per second", Dimension.Velocity, 0.3048);
    public static readonly Unit Newton = new("N", "newton", Dimension.Force, 1);
    public static readonly Unit Kilonewton = new("kN", "kilonewton", Dimension.Force, 1e3);
    public static readonly Unit PoundForce = new("lbf", "pound force", Dimension.Force, 4.4482216152605);
    public static readonly Unit KiloPoundForce = new("klbf", "kilo pound force", Dimension.Force, 4448.2216152605);
    public static readonly Unit NewtonMeter = new("N.m", "newton meter", Dimension.Torque, 1);
    public static readonly Unit FootPound = new("ft.lbf", "foot pound force", Dimension.Torque, 1.3558179483314);

    // Ratios & gradients
    public static readonly Unit M3PerM3 = new("m3/m3", "cubic meter per cubic meter", Dimension.GasOilRatio, 1);
    public static readonly Unit ScfPerStb = new("scf/STB", "standard cubic feet per stock tank barrel", Dimension.GasOilRatio, 0.028316846592 / 0.158987294928);
    public static readonly Unit PaPerM = new("Pa/m", "pascal per meter", Dimension.PressureGradient, 1);
    public static readonly Unit PsiPerFt = new("psi/ft", "psi per foot", Dimension.PressureGradient, 6894.757293168 / 0.3048);
    public static readonly Unit PerPascal = new("1/Pa", "per pascal", Dimension.Compressibility, 1);
    public static readonly Unit PerPsi = new("1/psi", "per psi", Dimension.Compressibility, 1 / 6894.757293168);

    // Angle & dimensionless
    public static readonly Unit Radian = new("rad", "radian", Dimension.Angle, 1);
    public static readonly Unit Degree = new("deg", "degree", Dimension.Angle, Math.PI / 180);
    public static readonly Unit Fraction = new("frac", "fraction", Dimension.Dimensionless, 1);
    public static readonly Unit Percent = new("%", "percent", Dimension.Dimensionless, 0.01);

    private static readonly Unit[] Catalog =
    [
        Meter, Kilometer, Centimeter, Millimeter, Foot, Inch, Mile,
        SquareMeter, SquareFoot, Acre, Hectare,
        CubicMeter, Liter, Barrel, CubicFoot, Mcf, MMcf, UsGallon, AcreFoot,
        Kilogram, Gram, Tonne, PoundMass,
        Second, Minute, Hour, Day, Year,
        Kelvin, Celsius, Fahrenheit, Rankine,
        Pascal, Kilopascal, Megapascal, Bar, Psi, Atmosphere,
        KgPerM3, GPerCm3, LbmPerFt3, Ppg,
        PascalSecond, Centipoise, Darcy, Millidarcy,
        CubicMeterPerSecond, CubicMeterPerDay, BarrelPerDay, McfPerDay, MMcfPerDay, GallonPerMinute,
        KgPerSecond, TonnePerDay,
        Joule, Kilojoule, Btu, KilowattHour, Watt, Kilowatt, Horsepower,
        MeterPerSecond, FootPerSecond, Newton, Kilonewton, PoundForce, KiloPoundForce, NewtonMeter, FootPound,
        M3PerM3, ScfPerStb, PaPerM, PsiPerFt, PerPascal, PerPsi,
        Radian, Degree, Fraction, Percent,
        // Aliases (LAS mnemonics and oilfield shorthand)
        Psi with { Symbol = "psia" }, Barrel with { Symbol = "STB" }, Barrel with { Symbol = "RB" },
        BarrelPerDay with { Symbol = "STB/d" }, BarrelPerDay with { Symbol = "bpd" },
        Celsius with { Symbol = "°C" }, Fahrenheit with { Symbol = "°F" }, Rankine with { Symbol = "°R" },
        Degree with { Symbol = "°" }, CubicFoot with { Symbol = "scf" }, Meter with { Symbol = "M" }, Foot with { Symbol = "F" },
        Meter with { Symbol = "meters" }, Foot with { Symbol = "feet" }, Fraction with { Symbol = "v/v" }, Fraction with { Symbol = "dec" }
    ];

    private static readonly FrozenDictionary<string, Unit> BySymbol = Catalog
        .GroupBy(u => u.Symbol, StringComparer.OrdinalIgnoreCase)
        .ToFrozenDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    /// <summary>All registered units (including aliases).</summary>
    public static IReadOnlyList<Unit> All => Catalog;

    /// <summary>Look up a unit by symbol (case-insensitive). Supports LAS-style mnemonics like "M", "F", "psia".</summary>
    public static bool TryParse(string symbol, out Unit unit) => BySymbol.TryGetValue(symbol.Trim(), out unit!);

    public static Unit Parse(string symbol) =>
        TryParse(symbol, out var u) ? u : throw new FormatException($"Unknown unit symbol '{symbol}'.");

    /// <summary>Convert a value between two units of the same dimension.</summary>
    public static double Convert(double value, Unit from, Unit to)
    {
        if (from.Dimension != to.Dimension)
            throw new InvalidOperationException($"Cannot convert {from.Dimension} ({from}) to {to.Dimension} ({to}).");
        return to.FromSI(from.ToSI(value));
    }

    /// <summary>Convert a span of values in place (single fused multiply-add per element).</summary>
    public static void Convert(Span<double> values, Unit from, Unit to)
    {
        if (from.Dimension != to.Dimension)
            throw new InvalidOperationException($"Cannot convert {from.Dimension} to {to.Dimension}.");
        double a = from.Factor / to.Factor;
        double b = (from.Offset - to.Offset) / to.Factor;
        for (int i = 0; i < values.Length; i++) values[i] = Math.FusedMultiplyAdd(values[i], a, b);
    }
}
