using OilGas.Core.Units;
using OilGas.Drilling;
using OilGas.FlowAssurance;
using OilGas.Gallery.Shared;
using OilGas.Production;
using OilGas.Thermo;

namespace OilGas.FieldApp.Services;

/// <summary>A calculator input.</summary>
public sealed record CalcInput(string Key, string Label, double Default, string Unit);

/// <summary>An offline engineering calculator built directly on the OilGas.Net libraries.</summary>
public sealed record Calculator(string Tag, string Title, string Library, IReadOnlyList<CalcInput> Inputs,
    Func<IReadOnlyDictionary<string, double>, IReadOnlyList<Readout>> Compute);

public static class Calculators
{
    public static IReadOnlyList<Calculator> All { get; } =
    [
        new("CA-110", "Hydrostatic & kill mud weight", "OilGas.Drilling",
            [new("mw", "Mud weight", 10, "ppg"), new("tvd", "True vertical depth", 10000, "ft"), new("sidpp", "SIDPP", 520, "psi"),
             new("scr", "Slow circulating rate pressure", 600, "psi"), new("sicp", "SICP", 720, "psi"), new("pit", "Pit gain", 20, "bbl"),
             new("shoe", "Shoe TVD", 6000, "ft"), new("lot", "Leak-off test EMW", 14.5, "ppg")],
            p =>
            {
                double tvd = p["tvd"], mw = p["mw"];
                var k = WellControl.Compute(new KillSheetInput(tvd, tvd * 1.05, mw, p["sidpp"], p["sicp"], p["scr"], 0.1,
                    DrillStringVolumeBbl: tvd * 0.01776, AnnulusVolumeBbl: tvd * 0.0459, PitGainBbl: p["pit"], ShoeTvdFt: p["shoe"], LeakOffEmwPpg: p["lot"]));
                double hyd = Hydraulics.Hydrostatic(mw, tvd);
                return
                [
                    new Readout("Hydrostatic pressure", hyd, "psi", "N0"),
                    new Readout("Formation pressure", hyd + p["sidpp"], "psi", "N0"),
                    new Readout("Kill mud weight", k.KillMudWeightPpg, "ppg", "N2", k.KillMudWeightPpg >= p["lot"] ? ReadoutState.Alarm : ReadoutState.Normal),
                    new Readout("ICP", k.InitialCirculatingPressurePsi, "psi", "N0"),
                    new Readout("FCP", k.FinalCirculatingPressurePsi, "psi", "N0"),
                    new Readout("MAASP (kill mud)", k.MaaspKillMudPsi, "psi", "N0", k.MaaspKillMudPsi < 200 ? ReadoutState.Warn : ReadoutState.Normal),
                    new Readout("Influx", double.NaN, "", "") { TextValue = k.InfluxType },
                ];
            }),
        new("CA-120", "Nodal operating point", "OilGas.Production",
            [new("pr", "Reservoir pressure", 3500, "psia"), new("pi", "Productivity index", 2.5, "STB/d/psi"), new("api", "Oil gravity", 35, "°API"),
             new("gor", "Solution GOR", 600, "scf/STB"), new("whp", "Wellhead pressure", 200, "psia"), new("id", "Tubing ID", 2.441, "in"),
             new("depth", "Tubing length", 8000, "ft"), new("wc", "Water cut", 30, "%")],
            p =>
            {
                var fluid = new BlackOilFluid(p["api"], 0.75, p["gor"], 200);
                var ipr = new CompositeVogelIpr(ReservoirPressurePsia: p["pr"], BubblePointPsia: fluid.BubblePointPsia, ProductivityIndex: p["pi"]);
                var well = new WellSystem(ipr, fluid, new TubingString(LengthFt: p["depth"], InnerDiameterIn: p["id"]), new BeggsBrill(),
                    wellheadPressurePsia: p["whp"], wellheadTemperatureF: 100, bottomholeTemperatureF: 200, waterCut: Math.Clamp(p["wc"] / 100, 0, 0.99));
                var op = well.Solve();
                return
                [
                    new Readout("Liquid rate", op.Found ? op.Rate : double.NaN, "STB/d", "N0", op.Found ? ReadoutState.Normal : ReadoutState.Alarm),
                    new Readout("Flowing BHP", op.Found ? op.FlowingPressurePsia : double.NaN, "psia", "N0"),
                    new Readout("Bubble point", fluid.BubblePointPsia, "psia", "N0"),
                    new Readout("Natural flow", double.NaN) { TextValue = op.Found ? "YES" : "NO — needs lift", State = op.Found ? ReadoutState.Normal : ReadoutState.Warn },
                ];
            }),
        new("CA-130", "Hydrate formation temperature", "OilGas.FlowAssurance",
            [new("p", "Line pressure", 1200, "psia"), new("t", "Operating temperature", 45, "°F"), new("sg", "Gas specific gravity", 0.68, "air=1"),
             new("qw", "Water rate", 150, "bbl/d")],
            p =>
            {
                double th = Hydrate.FormationTemperatureF(p["p"], p["sg"]);
                double sub = Hydrate.SubcoolingF(p["p"], p["t"], p["sg"]);
                var dose = HydrateInhibition.Dosing(p["qw"], Math.Max(0, sub + 5), Inhibitor.Methanol);
                return
                [
                    new Readout("Hydrate temperature", th, "°F", "N1"),
                    new Readout("Subcooling", sub, "°F", "N1", sub > 0 ? ReadoutState.Alarm : sub > -5 ? ReadoutState.Warn : ReadoutState.Normal),
                    new Readout("Risk", double.NaN) { TextValue = sub > 0 ? "INSIDE HYDRATE ZONE" : sub > -5 ? "MARGIN < 5 °F" : "OUTSIDE", State = sub > 0 ? ReadoutState.Alarm : sub > -5 ? ReadoutState.Warn : ReadoutState.Normal },
                    new Readout("MeOH injection (+5 °F)", sub > -5 ? dose.TotalInjectionGalPerDay : 0, "gal/d", "N0"),
                ];
            }),
        new("CA-140", "Gas Z-factor", "OilGas.Thermo",
            [new("p", "Pressure", 2000, "psia"), new("t", "Temperature", 180, "°F"), new("sg", "Gas specific gravity", 0.70, "air=1"),
             new("co2", "CO₂", 2, "mol %"), new("h2s", "H₂S", 0, "mol %")],
            p =>
            {
                double co2 = p["co2"] / 100, h2s = p["h2s"] / 100;
                double z = GasPvt.ZFactor(p["p"], p["t"], p["sg"], co2, h2s);
                double zHy = GasPvt.ZFactor(p["p"], p["t"], p["sg"], co2, h2s, ZFactorCorrelation.HallYarborough);
                double bg = 0.02827 * z * (p["t"] + 459.67) / p["p"];
                return
                [
                    new Readout("Z (Dranchuk-Abou-Kassem)", z, "", "N4"),
                    new Readout("Z (Hall-Yarborough)", zHy, "", "N4"),
                    new Readout("Bg", bg, "ft³/scf", "N5"),
                    new Readout("Gas density", 2.7 * p["sg"] * p["p"] / (z * (p["t"] + 459.67)), "lbm/ft³", "N2"),
                ];
            }),
    ];

    /// <summary>Unit-converter dimensions shown in the app (subset of <see cref="U.All"/>).</summary>
    public static IReadOnlyList<(string Dimension, Unit[] Units)> UnitGroups { get; } =
    [
        ("Pressure", [U.Psi, U.Bar, U.Kilopascal, U.Megapascal, U.Atmosphere]),
        ("Length / depth", [U.Foot, U.Meter, U.Inch, U.Kilometer, U.Mile]),
        ("Temperature", [U.Fahrenheit, U.Celsius, U.Kelvin, U.Rankine]),
        ("Volume", [U.Barrel, U.CubicMeter, U.Liter, U.UsGallon, U.CubicFoot, U.Mcf]),
        ("Liquid rate", [U.BarrelPerDay, U.CubicMeterPerDay, U.GallonPerMinute]),
        ("Gas rate", [U.McfPerDay, U.MMcfPerDay, U.CubicMeterPerDay]),
        ("Density / mud weight", [U.Ppg, U.GPerCm3, U.KgPerM3, U.LbmPerFt3]),
        ("Pressure gradient", [U.PsiPerFt, U.PaPerM]),
        ("Power", [U.Horsepower, U.Kilowatt, U.Watt]),
    ];

    public static double Convert(double v, Unit from, Unit to) => U.Convert(v, from, to);
}
