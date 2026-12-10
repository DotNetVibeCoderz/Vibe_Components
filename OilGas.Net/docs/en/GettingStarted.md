# Getting started

## 1. Requirements
- .NET SDK 10 (Windows, Linux or macOS)
- Optional: Rust stable (`rustup`) for the native engine. Without it every kernel runs on its managed fallback.

## 2. Install packages
Pick the domain packages you need; they pull in `OilGas.Core` and `OilGas.Math` automatically.

```bash
dotnet add package OilGas.Production      # + Thermo, Physics
dotnet add package OilGas.WellLog
dotnet add package OilGas.Reservoir
dotnet add package OilGas.Visualization   # charts, 3D scenes, HTML reports
dotnet add package OilGas.Interop.Rust    # Rust native engine (optional)
```

Or start from a template: `dotnet new install OilGas.Templates` then `dotnet new oilgas-console -n MyStudy`.

## 3. First calculation: is my well flowing?
```csharp
using OilGas.Production;
using OilGas.Thermo;

var fluid = new BlackOilFluid(apiGravity: 35, gasSpecificGravity: 0.75, solutionGorScfStb: 600, temperatureF: 200);
var well = new WellSystem(
    new CompositeVogelIpr(3500, fluid.BubblePointPsia, 2.5), fluid,
    new TubingString(LengthFt: 8000, InnerDiameterIn: 2.441), new BeggsBrill(),
    wellheadPressurePsia: 200, wellheadTemperatureF: 100, bottomholeTemperatureF: 200, waterCut: 0.3);

var op = well.Solve();
Console.WriteLine(op.Found ? $"{op.Rate:N0} STB/d at {op.FlowingPressurePsia:N0} psia" : "Needs artificial lift");
```

## 4. Units
APIs use oilfield units with the unit in the parameter name (`pressurePsia`, `temperatureF`, `rateStbD`).
Process, refinery, pipeline and CFD APIs use SI (kPa, K, m, kg/s), again stated in the parameter names. Convert with `OilGas.Core.Units`:

```csharp
using OilGas.Core.Units;
double kPa = U.Convert(1450, U.Psi, U.Kilopascal);
double bbl = 5000.0.As(U.CubicMeter).In(U.Barrel);
```

## 5. Read your data
```csharp
var log = OilGas.WellLog.LasReader.Read("well.las");                 // LAS 2.0/3.0
using var segy = new OilGas.Exploration.SegyReader("line.sgy");       // SEG-Y rev1/rev2
var field = OilGas.GIS.GeoJson.Read(File.ReadAllText("field.geojson"));
```

## 6. Check the native engine
```csharp
Console.WriteLine(OilGas.Interop.Rust.NativeEngine.IsAvailable
    ? OilGas.Interop.Rust.NativeEngine.Version
    : "managed fallback: " + OilGas.Interop.Rust.NativeEngine.LoadError);
```

## 7. Run the Gallery
```bash
git clone https://github.com/DotNetVibeCoderz/Vibe_Components && cd Vibe_Components/OilGas.Net
dotnet run --project apps/OilGas.Gallery.Web
dotnet run --project apps/OilGas.Gallery.Desktop
```

Next: [Architecture](Architecture.md) · [Tutorials](Tutorials.md) · [Module reference](README.md#module-reference)

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
