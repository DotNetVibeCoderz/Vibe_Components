# OilGas.FieldApp: .NET MAUI app for field operators

`apps/OilGas.FieldApp` is a .NET MAUI app for operators and engineers working on a tablet or phone. It uses the Gallery's ISA-101 HMI look, adapted for touch:
- console-grey surfaces and raised faceplates;
- Barlow Condensed for headings and IBM Plex Mono for numbers;
- amber for attention and red for critical, and no other colour;
- touch targets of at least 48 dp.

Each page header carries a stratigraphic band, which is the colour of that domain in the Gallery's depth column.

![Field status, phone](../images/fieldapp-home-phone.png)

## Pages

| Tab | What it does | OilGas.Net APIs used |
|---|---|---|
| **Field** (`FA-01`) | Shows active alarms first: priority chip, tag, message, and **ACK** / **ACK ALL**. Below them are the KPI tiles (a state bar appears only when a KPI is abnormal) and the wells with their health. Tap a well to open its detail page. The page refreshes itself every 3 s. | `LiveField` → `DigitalTwin.DemoOilfield`, `AlarmEngine.Acknowledge` |
| **Well detail** (`WL-xx`) | 11 live readings (WHP, rates, ESP frequency, amps, intake, motor temperature, vibration) and 30-minute trends | `Historian.ReadPlot` → `Visualization.Chart` → `Microsoft.Maui.Graphics` |
| **Rounds** (`OR-02`) | A checklist for each piece of equipment (4 ESP wells, separator, compressor, export pipeline). Each point has LL/L/H/HH limits and shows the live DCS value next to the entry. A reading outside L/H turns **amber**; outside LL/HH it turns **red**. **Complete round** saves the round to `rounds.json` in `FileSystem.AppDataDirectory` and raises a corrective work order for each abnormal reading. | `AssetManagement.WorkOrderManager.Create` (priority High for critical readings, Medium for attention) |
| **Calculators** (`CA-100`) | Work offline. Hydrostatic pressure and kill mud weight (with ICP/FCP, MAASP and influx type), nodal operating point, hydrate formation temperature with methanol dosing, gas Z-factor (DAK and Hall-Yarborough, Wichert-Aziz sour correction), and a unit converter. On a tablet the inputs and results sit side by side. | `Drilling.WellControl`, `Hydraulics.Hydrostatic`, `Production.WellSystem`, `FlowAssurance.Hydrate`/`HydrateInhibition`, `Thermo.GasPvt.ZFactor`, `Core.Units.U` |

![Field status, tablet](../images/fieldapp-home-tablet.png)
![Operator round with out-of-range readings](../images/fieldapp-rounds.png)
![Offline calculators](../images/fieldapp-calculators.png)
![Well detail with historian trends](../images/fieldapp-well.png)

**Charts.** MAUI has no built-in SVG view. The app therefore draws the same `OilGas.Visualization.Chart` model the Gallery renders to SVG, using `Microsoft.Maui.Graphics` (`Controls/ChartView.cs`) and the `ChartTheme.Hmi` palette. It needs no WebView, works offline and behaves the same on every platform.

**Data source.** `Services/FieldService.cs` wraps the in-process `LiveField`:
- it warms up for 10 simulated minutes;
- it then advances 60 s of field time every 3 s.

A production deployment would replace `FieldService` with a client for the plant historian or twin API, keeping the same members.

## Build and run

The project multi-targets `net10.0-android` and, on Windows, `net10.0-windows10.0.19041.0`. The Windows build is unpackaged (`WindowsPackageType=None`).

```bash
# Windows desktop (also used for the screenshots)
dotnet build apps/OilGas.FieldApp -f net10.0-windows10.0.19041.0
apps/OilGas.FieldApp/bin/Debug/net10.0-windows10.0.19041.0/win-x64/OilGas.FieldApp.exe \
    --page home|rounds|calc|well [--fault CompressorTrip] [--size 480x1000] [--screenshot out.png]

# Android (needs the maui-android workload, an Android SDK and JDK 17+)
dotnet build apps/OilGas.FieldApp -f net10.0-android -p:AndroidSdkDirectory="C:\Program Files (x86)\Android\android-sdk"
```

`--screenshot` captures the window with `VisualElement.CaptureAsync` and then quits. `--fault` injects a `DemoScenario` so the alarm paths are visible.

**Requirements:**
- the `maui-android` workload (plus `maui-windows` on Windows);
- for Android, an Android SDK (API 36 platform) and a JDK; set `AndroidSdkDirectory` or `ANDROID_HOME`.

iOS and Mac Catalyst are not targeted.

**Verified:**
- Both targets build.
- The Windows app runs, and the screenshots above come from it.
- The four calculators were also checked headlessly against the libraries.
- The Android APK builds (`net.gravicode.oilgas.fieldapp-Signed.apk`) but has not been run on a device or emulator in this pass.

## Files
- `App.cs`: launch options, Shell (Field / Rounds / Calculators tabs plus the `well` route), screenshot capture.
- `Hmi.cs`: HMI tokens and C# markup helpers (header with stratigraphic band, tag eyebrow, faceplate, KPI tile, touch buttons).
- `Services/`: `FieldService` (live field, acknowledge, trends, work orders), `Rounds.cs` (checklist model, limit evaluation, JSON store with source-generated serialization), `Calculators.cs`.
- `Pages/`: `HomePage`, `WellPage`, `RoundsPage`, `CalculatorsPage`.
- `Resources/Fonts`: Barlow Condensed and IBM Plex (SIL OFL; see `FONTS-LICENSE.txt`). The XR viewer uses them too.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
