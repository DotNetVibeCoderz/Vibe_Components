# Getting started

English | [Bahasa Indonesia](../id/getting-started.md)

## Requirements

- .NET 10 SDK. The repository pins version 10.0.401 in `global.json` and accepts later feature bands.
- Optional: a Rust toolchain (`cargo`), only to rebuild the native kernels from source.

## Install the packages

Install only the modules you need. Their dependencies come along.

```bash
dotnet new console -n MyBeam
cd MyBeam
dotnet add package CivilEngineering.Structural
```

The packages are on nuget.org. To try unreleased changes, build them yourself and use them as a local source; see [Publishing packages](publishing.md#use-the-packages-locally). The [project templates](templates.md) are a faster way to start a complete application.

## First program

A simply supported steel beam of 6 m carries a live load of 20 kN/m.

```csharp
using CivilEngineering.Core.Units;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Builders;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

Frame2D beam = ContinuousBeam.Create([6.0], Material.SteelGrade("BJ 41"), SteelShapes.Get("WF 300x150"));
beam.AddLoadCase("L", LoadType.Live);
beam.AddUniformLoadAllSpans("L", -20e3); // N/m, gravity is negative

AnalysisResults results = beam.Analyze();
MemberDiagram diagram = results["L"].Diagram(beam.Model.Members[0].Name);

Console.WriteLine($"Mmax = {diagram.MaxAbs(ForceComponent.Mz) / 1e3:F1} kN.m");
Console.WriteLine($"Deflection = {Math.Abs(diagram.MaxDeflection().Value) * 1e3:F1} mm");
```

Output:

```text
Mmax = 90.0 kN.m
Deflection = 23.4 mm
```

The moment matches the hand calculation wL²/8 = 20 × 6² / 8 = 90 kN.m.

## Units

Every API takes and returns SI values (m, N, Pa, kg, s) unless its name or documentation says otherwise. For example, `RationalMethod.PeakDischarge` takes mm/h and km², and the AASHTO 93 functions take psi and inches. Use `Quantity` or `UnitConverter` at the edges of your program:

```csharp
double load = Quantity.Of(800, "kgf/m").SiValue;                 // 7845.32 N/m
double stress = UnitConverter.Convert(25, "MPa", "kgf/cm2");     // 254.93

Quantity moment = Quantity.Of(120, "kN") * Quantity.Of(2.5, "m");
Console.WriteLine(moment.ToString("kN*m"));                      // 300 kN*m
Console.WriteLine(moment.ToString(UnitSystem.MKS.Moment));       // 30.5915 tf*m
```

Adding quantities of different dimensions, such as kN and m, throws a `UnitException`.

## Build from source

```bash
dotnet build CivilEngineering.Net.slnx -c Release
```

The build runs `cargo build --release` for `native/cenet_native` when `cargo` is on the PATH and the Rust sources have changed. Without `cargo` the build still succeeds, and the managed implementations are used. To skip the Rust step explicitly:

```bash
dotnet build CivilEngineering.Net.slnx -c Release -p:SkipRustBuild=true
```

See [Native kernels](native.md) for how the library is found at run time.

## Run the tests

```bash
dotnet test CivilEngineering.Net.slnx                                    # everything
dotnet test tests/CivilEngineering.Structural.Tests                      # one module
dotnet test tests/CivilEngineering.Structural.Tests --filter "FullyQualifiedName~DesignTests"
```

## Run the samples

```bash
dotnet run --project samples/QuickStart
dotnet run --project samples/PortalFrameDesign
```

The [samples page](../../samples/README.md) lists them all. Each one prints its results, and some write files to an `output` folder next to the executable.

## Next steps

- [Architecture](architecture.md) explains how the modules fit together.
- [Project templates](templates.md) create a console, Blazor or Avalonia application.
- [Documentation index](index.md) lists the page for each module.
