using OilGas.Production;
using OilGas.Thermo;
using OilGas.Visualization;

// 1. Fluid
var fluid = new BlackOilFluid(apiGravity: 35, gasSpecificGravity: 0.75, solutionGorScfStb: 600, temperatureF: 200);
Console.WriteLine($"Bubble point: {fluid.BubblePointPsia:N0} psia");

// 2. Nodal analysis
var ipr = new CompositeVogelIpr(ReservoirPressurePsia: 3500, BubblePointPsia: fluid.BubblePointPsia, ProductivityIndex: 2.5);
var well = new WellSystem(ipr, fluid, new TubingString(LengthFt: 8000, InnerDiameterIn: 2.441), new BeggsBrill(),
    wellheadPressurePsia: 200, wellheadTemperatureF: 100, bottomholeTemperatureF: 200, waterCut: 0.3);
var op = well.Solve();
Console.WriteLine($"Operating point: {op.Rate:N0} STB/d at {op.FlowingPressurePsia:N0} psia");

// 3. Decline forecast from the initial rate
var decline = ArpsDecline.Hyperbolic(op.Rate * 0.7, Decline.PerYearToPerDay(0.6), 0.8);
var forecast = ProductionForecast.Generate(decline, periods: 120, uptimeFraction: 0.95, economicLimitRate: 30);
Console.WriteLine($"10-year cumulative: {forecast[^1].CumulativeVolume:N0} STB");

// 4. HTML report
var curves = well.Curves();
var report = new HtmlReport("OilGasConsole1 — well study")
    .KeyValues([("Bubble point", $"{fluid.BubblePointPsia:N0} psia"), ("Operating rate", $"{op.Rate:N0} STB/d"), ("Flowing BHP", $"{op.FlowingPressurePsia:N0} psia")])
    .Chart(new Chart { Title = "Nodal analysis", XAxis = new Axis("Liquid rate (STB/d)"), YAxis = new Axis("Pwf (psia)") }
        .Add(new Series("IPR", curves.Rates, curves.InflowPwfPsia))
        .Add(new Series("VLP", curves.Rates, curves.OutflowPwfPsia))
        .Annotate(new Annotation("Operating point", op.Rate, op.FlowingPressurePsia)))
    .Chart(new Chart { Title = "Forecast", XAxis = new Axis("Month"), YAxis = new Axis("STB/month") }
        .Add(new Series("Volume", forecast.Select(f => (double)f.Period).ToArray(), forecast.Select(f => f.Volume).ToArray(), SeriesKind.Bar)));
File.WriteAllText("report.html", report.Build());
Console.WriteLine("Report written to report.html");
