# OilGas.Visualization

Dependency-free visualization for engineering results: SVG charts that work in Blazor, Avalonia (via Svg.Skia),
HTML reports and files; perceptual colormaps; and a renderer-agnostic 3D scene model consumed by Three.js (web)
and ThreeNet (desktop).

## Features
- **Charts** (`Chart`, `Series`, `Axis`, `Annotation`): line, scatter, area, bar and step series; secondary Y axis;
  log axes; inverted axes (depth); "nice" ticks; annotations for operating points and limits.
- **Heatmaps** for maps, property grids and seismic variable-density sections, with colour bar.
- **Well-log layouts** (`LogLayout`, `LogTrack`, `LogCurve`): multi-track composite logs with log-scale resistivity,
  reversed scales, shading (GR sand fill, porosity/Sw fill) and zone flags.
- **Seismic wiggle** display with positive fill.
- **Colormaps**: viridis, inferno, turbo, seismic, grayscale, saturation, terrain.
- **Themes**: `ChartTheme.Hmi` (ISA-101 high-performance HMI, used by the Gallery), `ControlRoom` (dark), `Report` (print).
- **3D scene model** (`Scene3D`): tubes (wells, pipelines, coloured by a scalar), surfaces (horizons, seabed), block grids
  (reservoir cells), markers (platforms, vessels) and point clouds; AOT-safe JSON export (`ToJson`).
- **`HtmlReport`**: single-file HTML engineering report with charts, tables and the OilGas.Net credit footer.

## Quick start
```csharp
using OilGas.Visualization;

var chart = new Chart { Title = "Inflow vs outflow", XAxis = new Axis("Rate (STB/d)"), YAxis = new Axis("Pwf (psia)") }
    .Add(new Series("IPR", rates, iprPwf))
    .Add(new Series("VLP", rates, vlpPwf))
    .Annotate(new Annotation("Operating point", 2550, 2478));
string svg = new SvgRenderer(ChartTheme.Hmi).Render(chart);

var scene = new Scene3D { Title = "Field" }
    .Add(new TubeObject("A-1", trajectory, 30) { Color = "#E39B12" })
    .Add(new SurfaceObject("Top reservoir", nx, ny, x0, z0, dx, dz, heights) { ColorMap = "terrain" });
string json = scene.ToJson();   // load with wwwroot/js/oilgas-three.js render(elementId, json)

File.WriteAllText("report.html", new HtmlReport("Well study").Chart(chart).Build());
```

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
