# OilGas.XrViewer: HoloLens / OpenXR twin viewer

`apps/OilGas.XrViewer` is a standalone ThreeNet app (no UI toolkit). It loads an OilGas.Net 3D scene and overlays a live digital-oilfield HUD on it. It reuses the desktop Gallery's `ThreeNetSceneBuilder`, linked as source, so scenes look the same as in the Gallery.

![Live facility layout with a compressor trip](../images/xr-viewer-field.png)

## Scenes

| `--scene` | Content |
|---|---|
| `field` (default) | Schematic layout of the `DemoOilfield` facility. Wells feed flowlines into the manifold, then the separator, which sends gas to the compressor and flare and oil to the export pipeline. **Equipment colour follows twin node health** (grey normal, amber warning, red alarm). Projected labels show live values (WHP and oil rate, separator level, compressor discharge, flare rate, pipeline outlet pressure). |
| `RS-220` | Waterflood simulation grid (water saturation) |
| `DR-110` | Well trajectories and the target horizon |
| `EX-440` | Kriged geomodel: top structure, porosity grid and wells |

The demo scenes run the Gallery use case with its default parameters (`Demo.RunCached`).

![RS-220 waterflood grid](../images/xr-viewer-waterflood.png)

## HUD (ThreeNet `Overlay`)

The HUD follows ISA-101 and uses the Gallery tokens, with Barlow Condensed and IBM Plex Mono loaded through `Overlay.LoadFont`:
- **Scene faceplate:** the `XR-01` tag and the scene title.
- **Live-field KPI faceplate:** refreshed every 2 s, each refresh advancing 60 s of simulated field time. A value is coloured, and gets a state bar, only when it is abnormal.
- **Alarm banner:** active and unacknowledged alarm counts plus the highest-priority message.
- **OpenXR status:** what the runtime probe found.
- **Controls help.**

## Modes

1. **OpenXR probe.** `XrRuntime.Probe()` looks for the OpenXR loader, an active runtime (Windows Mixed Reality / Holographic Remoting for HoloLens 2, SteamVR, Meta Link) and a connected headset, and reads the recommended per-eye resolution. Run `--probe` to print the result.
2. **Stereo (`StereoRig`).** This mode is used when a headset is found, or when you pass `--stereo`.
   - The scene is treated as a ~2 m tabletop hologram: the interpupillary distance is scaled to scene units, and the focal distance follows the orbit distance.
   - The two off-axis eye cameras render through `StereoRig.RenderSideBySide`.
   - The HUD is drawn once per eye.
3. **Desktop fallback.** When there is no runtime or headset, or you pass `--desktop`, the scene opens in a ThreeNet `AppWindow` with an orbit camera. Drag to orbit, right-drag to pan, use the wheel to zoom.

Keys: **Space** toggles auto-rotate, **R** resets the view, **1–4** switch scenes (built on a background thread), **S** toggles the stereo mirror, **Esc** quits.

![Stereo side-by-side mirror (StereoRig)](../images/xr-viewer-stereo.png)

## Command line

```bash
dotnet build apps/OilGas.XrViewer
dotnet run --project apps/OilGas.XrViewer -- --scene field|RS-220|DR-110|EX-440 [--desktop] [--stereo]
    [--screenshot out.png] [--width 1600 --height 900] [--fault CompressorTrip] [--probe]
```

`--screenshot` renders offscreen with `Renderer.CreateOffscreen` and `ReadPixels`, writes the PNG with a small built-in encoder, and exits without opening a window. In stereo mode the screenshot is the side-by-side image.

## Verified here vs. needs a headset

| Verified on this machine (Windows, no OpenXR loader installed) | Needs a headset / runtime |
|---|---|
| The build (`net10.0`), and `--probe` reporting "no OpenXR loader" without crashing | Probe results with a real runtime (runtime name, HMD, per-eye resolution) |
| The desktop window (orbit, keys, live HUD) and offscreen screenshots of all four scenes | Head-tracked rendering in the headset |
| Stereo side-by-side rendering via `StereoRig.RenderSideBySide`, both offscreen and as the windowed mirror (`--stereo`) | Frame submission to the HMD: implemented with ThreeNet 0.13 `XrSession` (D3D12 or Vulkan swapchain, head-tracked eye poses, projection layer), **not yet run on a headset**. HoloLens 2 also needs Holographic Remoting (player app on the device plus the remoting runtime on the PC). |
| `--headset` fallback: `XrSession` reports status -6 without a loader, and the viewer opens the desktop window | |
| Live twin data, health colours and alarm banner (`--fault CompressorTrip`) | |

With a headset (or `--headset`), `TwinViewer.TryRunHeadset` creates an `XrSession` and renders the twin straight into the headset at the display rate. The reference-space origin starts at the desktop overview pose, and the live HUD and health colours keep updating. Ctrl+C ends the session. If no session can be created, the viewer prints the reason and falls back to the window: verified here, where the status is -6 because there is no loader.

**Notes:**
- The windowed stereo mirror reads each frame back to the CPU and uploads it as an overlay texture. It is meant for preview and uses about 1 GB of working memory at 1600×900.
- The native Rust engine is optional: the RS-220 scene falls back to the managed pressure solver.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
