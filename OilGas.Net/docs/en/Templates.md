# Project templates

```bash
dotnet new install OilGas.Templates
# or from source:  dotnet pack templates/OilGas.Templates -o artifacts && dotnet new install artifacts/OilGas.Templates.1.0.0.nupkg
```

| Short name | Creates | Uses |
|---|---|---|
| `oilgas-console` | Console well study: PVT → nodal analysis → decline forecast → `report.html` | Production, Visualization |
| `oilgas-blazor` | Blazor Server dashboard in the ISA-101 HMI style with a live trend | Visualization, Production |
| `oilgas-avalonia` | Avalonia desktop app showing a nodal-analysis chart | Avalonia, Svg.Skia, Production |
| `oilgas-plugin` | Class library implementing `IOilGasPlugin` with registered calculators | Core |

```bash
dotnet new oilgas-console -n WellStudy && cd WellStudy && dotnet run
```

Load a plugin from a host application:
```csharp
var host = new OilGas.Core.Plugins.PluginHost();
host.LoadFromDirectory("plugins");
var r = host.Run("hydrostatic", new Dictionary<string, double> { ["mud_weight_ppg"] = 10.5, ["tvd_ft"] = 9000 });
```

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
