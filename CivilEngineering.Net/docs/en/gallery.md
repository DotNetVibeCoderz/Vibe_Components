# Gallery

The CivilEngineering.Net Gallery shows what the framework does through 38 runnable samples in ten engineering domains. Change an input and the sample runs again; open the Code tab and you see the C# that produced the result.

*Made by Gravicode Studios, led by Kang Fadhil.*

[Bahasa Indonesia](../id/gallery.md)

![Home page with the long section from mountain to city](../screenshots/web-home.png)

The gallery has two front ends over one sample library:

| Project | What it is |
|---|---|
| `gallery/CivilEngineering.Gallery.Shared` | The samples and their results. It contains no user interface code. |
| `gallery/CivilEngineering.Gallery.Web` | Blazor web app. 3D models use three.js, which is included; no internet connection is needed. |
| `gallery/CivilEngineering.Gallery.Desktop` | Avalonia desktop app on the same samples. |

## Run the web gallery

You need the .NET 10 SDK.

```bash
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Web
```

Open <http://localhost:5280>. Use the Release configuration: the flood and wind simulations are several times slower in Debug.

## Use it

- **Find a sample** through the section on the home page, the sidebar, or search. Search works in English and Indonesian and also finds standards such as `SNI 1726`.
- **Change inputs** with a slider or by typing. Values outside the allowed range are explained next to the field. *Reset inputs* restores the defaults.
- **Inspect a 3D model**: drag to orbit, scroll to zoom, click an element to read its properties. *Edges* draws outlines.
- **Play an animation** with the play button, the time slider and the speed button.
- **Download** IFC, DXF, GeoJSON and CSV files where a sample offers them.
- **Switch language and theme** at the top right. Both are remembered.
- **Share a result**: inputs can be part of the address, for example `/sample/portal-frame?span=30&live=6`.

| | |
|---|---|
| ![IFC viewer with element properties](../screenshots/web-ifc-viewer.png) | ![Clash detection](../screenshots/web-clash-detection.png) |
| ![Portal frame design](../screenshots/web-portal-frame.png) | ![Truss bridge in dark mode](../screenshots/web-truss-bridge.png) |
| ![Terrain relief](../screenshots/web-terrain.png) | ![Flood simulation](../screenshots/web-flood.png) |
| ![Traffic simulation](../screenshots/web-traffic.png) | ![Bridge digital twin in dark mode](../screenshots/web-bridge-twin-dark.png) |
| ![Watershed in Indonesian](../screenshots/web-watershed-id.png) | ![Code tab](../screenshots/web-code.png) |

## Run the desktop gallery

The desktop gallery is an Avalonia app on the same samples, with the same look as the web gallery. 3D models are drawn by ThreeNet, so it needs a graphics card with DirectX 12, Vulkan or Metal; without one, each 3D view explains this and the rest of the result still shows.

```bash
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Desktop
```

![Desktop home with the long section](../screenshots/desktop-home.png)

- **Find a sample** through the long section, the sidebar, or search (<kbd>Ctrl</kbd>+<kbd>F</kbd>). <kbd>Alt</kbd>+<kbd>Left</kbd> or the mouse's back button goes back.
- **Change inputs** with a slider or by typing. The sample runs again when the slider rests; samples always run off the user interface, so the window stays responsive.
- **Inspect a 3D model**: drag to orbit, right-drag to pan, scroll to zoom, click an element to read its properties. *Fit to view* restores the camera; *Turn* spins the model.
- **Play an animation** with the play button, the time slider and the speed button.
- **Save** IFC, DXF, GeoJSON and CSV files where a sample offers them.
- **Switch language and theme** at the top right. Both are remembered.

| | |
|---|---|
| ![IFC viewer with element properties](../screenshots/desktop-ifc-viewer.png) | ![Portal frame design](../screenshots/desktop-portal-frame.png) |
| ![Truss bridge in 3D](../screenshots/desktop-truss-bridge.png) | ![Flood simulation](../screenshots/desktop-flood.png) |
| ![Bridge digital twin](../screenshots/desktop-bridge-twin.png) | ![Watershed in Indonesian, dark mode](../screenshots/desktop-watershed-id-dark.png) |

### Check it from the command line

Two switches run the real window without anyone at the keyboard:

```bash
# Open every sample with its default inputs, draw every block and 3D view, visit the Code and About tabs,
# change some inputs, switch language and theme. Exits with 1 when anything fails.
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Desktop -- --smoke

# Capture one page: a sample id, home, about or category:<slug>.
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Desktop --   --screenshot ifc-viewer docs/screenshots/desktop-ifc-viewer.png --pick 0.3,0.55 --scroll 140
```

`--screenshot` also takes `--dark`, `--lang id`, `--size 1440x900`, `--tab code|about`, `--pick x,y` (click the 3D view at that fraction of its size) and `--scroll <px>`. The page is laid out at the requested size even on a smaller screen, and the capture includes the 3D view. Set `CENET_GALLERY_NO_GPU=1` to see how the app behaves without a graphics card.

## Samples

| Domain | Sample | Id | Topics |
|---|---|---|---|
| Terrain and maps | Map terrain with hillshade and contours | `terrain-relief` | DEM, hillshade, contours, slope |
| Terrain and maps | Convert coordinates and measure distance | `coordinate-transform` | EPSG, UTM, TM-3, GeoJSON |
| Terrain and maps | Balance cut and fill on a building pad | `site-grading` | DEM, earthwork, cut and fill |
| Terrain and maps | Classify land cover from NDVI | `vegetation-index` | NDVI, remote sensing, Sentinel-2 |
| Water | Simulate a river flood | `flood-inundation` | 2D, shallow water, animation, DEM |
| Water | Delineate a watershed and its streams | `watershed` | D8, Strahler, Kirpich, rational method |
| Water | Derive IDF curves from rainfall records | `idf-curves` | SNI 2415, Gumbel, Mononobe, statistics |
| Water | Route a storm with the Nakayasu hydrograph | `nakayasu-hydrograph` | SNI 2415, unit hydrograph, SCS CN |
| Water | Size a drainage channel | `drainage-channel` | Manning, open channel, Froude |
| Structures | Design a steel warehouse portal | `portal-frame` | FEM, SNI 1729, SNI 1727, steel |
| Structures | Size a Warren truss bridge | `truss-bridge` | FEM, 3D, truss, SNI 1729 |
| Structures | See how a building vibrates | `modal-analysis` | dynamics, SNI 1726, eigenvalues, 3D |
| Structures | Build an SNI 1726 response spectrum | `sni-1726-spectrum` | SNI 1726, ELF, earthquake |
| Structures | Shake a frame with an earthquake | `time-history` | Newmark, dynamics, earthquake, animation |
| Structures | Check a concrete column | `column-interaction` | SNI 2847, ACI 318, concrete |
| Digital twins | Watch over a bridge with sensors | `bridge-twin` | DTDL, SHM, MQTT, alerts |
| Digital twins | Detect damage from vibration | `vibration-damage` | FFT, Welch, SHM |
| Digital twins | Estimate fatigue life from strain | `rainflow-fatigue` | rainflow, Miner, EN 1993-1-9 |
| Roads and traffic | Lay a road over hills | `road-alignment` | alignment, spiral, mass haul, 3D |
| Roads and traffic | Simulate vehicles at a traffic light | `traffic-simulation` | IDM, MOBIL, microsimulation, animation |
| Roads and traffic | Time a four-phase signal | `signal-timing` | Webster, HCM, intersection |
| Roads and traffic | Find where traffic will go | `traffic-assignment` | Frank–Wolfe, BPR, equilibrium, network |
| CAD drawings | Draft a column plan as DXF | `grid-plan` | DXF, AutoCAD, layers, blocks |
| CAD drawings | Turn a BIM storey into a floor plan | `ifc-to-plan` | IFC, DXF, plan |
| Building models | Open an IFC building | `ifc-viewer` | IFC4, glTF, openBIM, Pset |
| Building models | Find duct and pipe clashes | `clash-detection` | IFC, MEP, BVH, coordination |
| Building models | Take off concrete quantities | `quantity-takeoff` | QTO, IFC, AHSP, CSV |
| Building models | Query a building model | `bim-query` | IFC, Pset, query |
| Sun, wind and energy | Plot the sun path over a site | `sun-path` | NOAA, solar, stereographic, 3D |
| Sun, wind and energy | Study the shadows of a new tower | `shadow-study` | shadows, sun hours, BVH, animation |
| Sun, wind and energy | Blow wind through a city block | `urban-wind` | LBM, CFD, comfort |
| Sun, wind and energy | Check façade heat gain (OTTV) | `ottv` | SNI 6389, energy, façade |
| Sun, wind and energy | Score a building for GREENSHIP | `greenship` | GBC Indonesia, rating, certification |
| Sun, wind and energy | Simulate a room for a whole year | `thermal-zone` | ISO 13790, energy, 8760 h |
| Units and geometry | Convert engineering units | `unit-converter` | units, SI, MKS, dimensions |
| Units and geometry | Average rainfall with Thiessen polygons | `thiessen-rainfall` | Voronoi, Delaunay, rainfall |
| Units and geometry | Measure a box girder section | `section-properties` | polygon, inertia, extrusion, 3D |
| AI assistance | Ask your specifications a question | `offline-rag` | RAG, BM25, offline |

Terrain, rainfall records and sensor data in the samples are synthetic. A licensed engineer must verify any calculation used in design or construction.

## Add a sample

1. Create one file in `gallery/CivilEngineering.Gallery.Shared/Samples/<Domain>/`. The file name must match the class name, because the file is embedded and its `Run` method becomes the Code tab.
2. Add the class to `SampleCatalog.All`.
3. Run the tests. They run every sample with its defaults and at both ends of every input, and check that all text exists in both languages.

```bash
dotnet test tests/CivilEngineering.Gallery.Shared.Tests
```

A text such as `"Area | Luas"` holds English and Indonesian, separated by ` | `. A text without the separator is used in both languages.

```csharp
using CivilEngineering.Hydrology.Runoff;

namespace CivilEngineering.Gallery.Shared.Samples.Hydrology;

public sealed class RationalMethodSample : Sample
{
    public override string Id => "rational-method";
    public override SampleCategory Category => SampleCategory.Hydrology;
    public override LocalizedText Title => "Estimate peak runoff | Perkirakan limpasan puncak";
    public override LocalizedText Summary => "Peak discharge of a small catchment. | Debit puncak DAS kecil.";
    public override LocalizedText About => "Q = 0.278·C·I·A for small catchments. | Q = 0,278·C·I·A untuk DAS kecil.";
    public override IReadOnlyList<string> Tags => ["rational method"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("area", "Area | Luas", 1.2, 0.1, 3, 0.1, "km²"),
        new NumberParameter("intensity", "Intensity | Intensitas", 60, 10, 200, 5, "mm/h | mm/jam"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double[] c = [0.2, 0.4, 0.6, 0.8];
        double[] q = [.. c.Select(x => RationalMethod.PeakDischarge(x, p.Number("intensity"), p.Number("area")))];
        return new SampleResult()
            .Metrics(new Metric("Peak for C = 0.6 | Puncak untuk C = 0,6", q[2], 1, "m³/s"))
            .Chart("Peak discharge | Debit puncak", "C", "Q (m³/s)", [new("Q", c, q, SeriesStyle.LinePoints)]);
    }
}
```

`Run` must be deterministic and thread-safe. It returns a `SampleResult` made of these blocks:

| Method | Shows |
|---|---|
| `Metrics` | Headline numbers, optionally with a status (good, warning, critical) |
| `Table` | Formatted rows; numeric columns are right-aligned |
| `Chart`, `Bars` | Line, area, step and point series; grouped or stacked bars |
| `Svg`, `Image` | A drawing, or a PNG with its colour scale |
| `Model` | A 3D scene as GLB, with a camera position and legend |
| `Map` | GeoJSON features, optionally over an image |
| `Note` | Markdown text |
| `File` | A download |
| `Add(new AnimationBlock(…))` | Frames of shapes or images with playback |

## Update the pictures

Start the web gallery, then run the capture script. It needs Python with `playwright` and `pillow`.

```bash
python gallery/CivilEngineering.Gallery.Web/scripts/capture.py thumbnails      # pictures on the cards
python gallery/CivilEngineering.Gallery.Web/scripts/capture.py screenshots     # docs/screenshots/web-*.png
```
