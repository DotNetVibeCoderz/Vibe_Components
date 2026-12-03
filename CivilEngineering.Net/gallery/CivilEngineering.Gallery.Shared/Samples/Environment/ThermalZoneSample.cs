using CivilEngineering.Environment;
using CivilEngineering.Environment.Thermal;
using CivilEngineering.Environment.Weather;

namespace CivilEngineering.Gallery.Shared.Samples.Environment;

public sealed class ThermalZoneSample : Sample
{
    public override string Id => "thermal-zone";
    public override SampleCategory Category => SampleCategory.Environment;
    public override LocalizedText Title => "Simulate a room for a whole year | Simulasikan ruangan selama setahun";
    public override LocalizedText Summary =>
        "Run 8,760 hours of weather through a room to compare cooling energy with and without better windows and walls. | " +
        "Jalankan 8.760 jam cuaca pada sebuah ruangan untuk membandingkan energi pendinginan dengan dan tanpa jendela serta dinding yang lebih baik.";
    public override LocalizedText About => new(
        "The simple hourly method of ISO 13790 represents the room as five resistances and one thermal mass. It solves in milliseconds, which suits comparing options early in design.\n\nWeather is a synthetic Jakarta-like year. Read a real EPW file with `EpwFile.Load`. Electricity is the sensible cooling energy divided by the coefficient of performance; latent load is not included.",
        "Metode per jam sederhana ISO 13790 menggambarkan ruangan sebagai lima hambatan dan satu massa termal. Perhitungan selesai dalam milidetik sehingga cocok untuk membandingkan pilihan pada tahap awal.\n\nCuaca adalah tahun sintetis mirip Jakarta. Baca berkas EPW nyata dengan `EpwFile.Load`. Listrik adalah energi pendinginan sensibel dibagi koefisien performa; beban laten tidak termasuk.");
    public override IReadOnlyList<string> Tags => ["ISO 13790", "energy", "8760 h"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("wwr", "Window-to-wall ratio | Rasio jendela-dinding", 40, 5, 85, 5, "%"),
        new NumberParameter("shgc", "Glass SHGC | SHGC kaca", 0.6, 0.15, 0.85, 0.05),
        new NumberParameter("setpoint", "Cooling set-point | Suhu setelan", 25, 22, 29, 0.5, "°C"),
        new NumberParameter("cop", "Chiller COP | COP pendingin", 3.2, 2, 6, 0.1),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        WeatherData weather = SyntheticWeather.Tropical(GeoLocation.Jakarta);       // or EpwFile.Load("jakarta.epw")

        ThermalZone Room(double wwr, double shgc, Construction wall) =>
            ThermalZone.Box(10, 8, 3.2, wall, Construction.InsulatedConcreteRoof, wwr, shgc: shgc) with { CoolingSetpoint = p.Number("setpoint") };

        var yours = ZoneSimulation.Run(Room(p.Number("wwr") / 100, p.Number("shgc"), Construction.PlasteredBrickWall), weather);
        var improved = ZoneSimulation.Run(Room(Math.Min(0.3, p.Number("wwr") / 100), Math.Min(0.3, p.Number("shgc")), Construction.PlasteredAacWall), weather);
        var free = ZoneSimulation.Run(Room(p.Number("wwr") / 100, p.Number("shgc"), Construction.PlasteredBrickWall) with { CoolingSetpoint = null }, weather);

        double saving = 100 * (1 - improved.CoolingEnergyKWh / yours.CoolingEnergyKWh);
        LocalizedText[] months = ["Jan", "Feb", "Mar", "Apr", "May | Mei", "Jun", "Jul", "Aug | Agu", "Sep", "Oct | Okt", "Nov", "Dec | Des"];

        // The hottest week of the year without cooling.
        int hottest = Array.IndexOf(free.AirTemperature, free.AirTemperature.Max());
        int start = Math.Clamp(hottest - 84, 0, weather.Count - 168);
        double[] hour = [.. Enumerable.Range(0, 168).Select(i => i / 24.0)];
        return new SampleResult()
            .Metrics(
                new("Cooling electricity | Listrik pendinginan", yours.CoolingEnergyKWh / p.Number("cop") / 80, 0, "kWh/m²/yr | kWh/m²/th"),
                new("Peak cooling | Beban puncak", yours.PeakCooling / 80, 0, "W/m²"),
                new("Saving with better envelope | Hemat dengan selubung lebih baik", saving, 0, "%", saving > 15 ? Status.Good : Status.None, "WWR ≤ 30 %, SHGC ≤ 0.3, AAC | WWR ≤ 30 %, SHGC ≤ 0,3, bata ringan"),
                new("Hours above 28 °C uncooled | Jam di atas 28 °C tanpa AC", free.HoursAbove(28), 0, "h | jam"))
            .Bars("Cooling energy by month | Energi pendinginan per bulan", "kWh", months,
                [
                    new("Your room | Ruangan Anda", yours.MonthlyCoolingKWh(), SeriesPalette.Indigo),
                    new("Better envelope | Selubung lebih baik", improved.MonthlyCoolingKWh(), SeriesPalette.Teal),
                ])
            .Chart("Hottest week | Minggu terpanas", "Day | Hari", "°C",
                [
                    new("Outdoors | Luar", hour, free.OutdoorTemperature[start..(start + 168)], Slot: SeriesPalette.Amber),
                    new("Room without cooling | Ruang tanpa AC", hour, free.AirTemperature[start..(start + 168)], Slot: SeriesPalette.Pink),
                    new("Room with cooling | Ruang dengan AC", hour, yours.AirTemperature[start..(start + 168)], Slot: SeriesPalette.Indigo),
                ]);
    }
}
