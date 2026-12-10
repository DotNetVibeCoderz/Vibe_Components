# OilGas.Net

## Unified Open Platform for Upstream, Midstream, Downstream & Digital Oilfield on .NET 10 + Rust

### Vision
OilGas.Net adalah platform dan ekosistem library .NET untuk kebutuhan industri minyak dan gas secara menyeluruh:

- Exploration
- Seismic Processing
- Reservoir Engineering
- Drilling Engineering
- Production Engineering
- Asset Management
- Process Engineering
- Refinery
- Pipeline
- SCADA
- Distribution
- Trading
- Digital Twin
- AI & Predictive Analytics

Target:

> Open-source .NET equivalent of Petrel + Eclipse + OLGA + PipeSim + HYSYS + PI System + Maximo.

---

# Architecture

```text
OilGas.Apps
 ├─ Desktop (Avalonia)
 ├─ Web (Blazor)
 ├─ Mobile (MAUI)
 ├─ HoloLens
 ├─ Digital Twin
 ├─ AI
 ├─ SCADA / MES / ERP / GIS
 ├─ Exploration / Drilling / Refinery / Reservoir
 ├─ Math / CFD / Thermodynamics
 └─ Rust Native Engine
```

---

# Solution Structure

```text
OilGas.Core
OilGas.Math
OilGas.Physics
OilGas.Thermo
OilGas.CFD
OilGas.Exploration
OilGas.Seismic
OilGas.Geology
OilGas.Reservoir
OilGas.Drilling
OilGas.WellLog
OilGas.Production
OilGas.Process
OilGas.Refinery
OilGas.Pipeline
OilGas.FlowAssurance
OilGas.SCADA
OilGas.Historian
OilGas.AssetManagement
OilGas.GIS
OilGas.AI
OilGas.DigitalTwin
OilGas.Visualization
OilGas.Interop.Rust
```

---

# Core Modules

## OilGas.Core
- Units & Measurements
- Domain Events
- Plugin System
- Time Series
- Serialization

## OilGas.Math
- Linear Algebra
- Statistics
- Optimization
- Kalman Filter
- Interpolation

## OilGas.Exploration
- SEG-Y
- SEG-D
- OpenVDS
- ZGY
- Seismic Survey Processing

## OilGas.Seismic
- Migration
- Velocity Modeling
- Horizon Tracking
- Fault Detection

## OilGas.Geology
- 3D Geological Modeling
- Facies Modeling
- Structural Modeling

## OilGas.Reservoir
- Black Oil Simulation
- Compositional Simulation
- Thermal Simulation
- EOR Modeling
- History Matching
- Reserve Estimation

## OilGas.Drilling
- Well Design
- Trajectory Planning
- Torque & Drag
- Hydraulics
- Directional Drilling

## OilGas.WellLog
- LAS Reader
- DLIS Reader
- Petrophysics
- Porosity Calculation
- Water Saturation

## OilGas.Production
- Nodal Analysis
- Artificial Lift
- ESP
- Gas Lift
- PCP
- Production Forecast

## OilGas.Process
- Distillation
- Pump
- Compressor
- Reactor
- Heat Exchanger

## OilGas.Thermo
- Peng Robinson EOS
- SRK EOS
- Flash Calculations
- PVT Calculations

## OilGas.Refinery
- Atmospheric Distillation
- Vacuum Distillation
- FCC
- Hydrocracker
- Reformer
- Coker

## OilGas.Pipeline
- Steady State Analysis
- Transient Simulation
- Leak Detection

## OilGas.FlowAssurance
- Hydrate Prediction
- Wax Deposition
- Asphaltene
- Slugging

## OilGas.SCADA
- OPC UA
- Modbus
- MQTT
- DNP3

## OilGas.Historian
- Time Series Storage
- Compression
- Aggregation
- Analytics

## OilGas.AssetManagement
- Asset Registry
- Work Order
- Maintenance Planning
- Inspection System

## OilGas.GIS
- Pipeline Mapping
- Well Locations
- Facility Mapping
- Satellite Layers

## OilGas.AI
- Production Forecasting
- Failure Prediction
- Drilling Optimization
- Reservoir Prediction

## OilGas.DigitalTwin
- Real-Time Monitoring
- Facility Twin
- Refinery Twin
- Pipeline Twin

## OilGas.Visualization
- Reservoir Viewer
- Pipeline Viewer
- Refinery Viewer
- Digital Twin Viewer

---

# Rust Native Performance Engine

Modules:

- OilGas.Native.CFD
- OilGas.Native.Reservoir
- OilGas.Native.Thermo
- OilGas.Native.Seismic
- OilGas.Native.Optimizer

Interop melalui P/Invoke dan NativeAOT.

---

# Sample Applications

## Exploration Studio
- Seismic Viewer
- Horizon Picking
- Reservoir Builder

## Drilling Studio
- Well Planning
- Directional Drilling

## Reservoir Studio
- History Matching
- Production Forecasting

## Refinery Studio
- Process Flow Diagram
- Equipment Sizing

## Pipeline Studio
- Hydraulic Analysis
- Leak Detection

## Digital Oilfield Center
- SCADA Dashboard
- Historian
- AI Analytics
- Digital Twin

---

# Documentation Structure

```text
/docs
 ├─ GettingStarted
 ├─ Architecture
 ├─ Exploration
 ├─ Reservoir
 ├─ Drilling
 ├─ Production
 ├─ Refinery
 ├─ Pipeline
 ├─ SCADA
 ├─ DigitalTwin
 ├─ AI
 ├─ Tutorials
 ├─ SampleApps
 └─ API
```

---

# Roadmap

## Phase 1
- Core
- Thermo
- WellLog
- Production
- GIS

## Phase 2
- Drilling
- Reservoir
- Process
- Refinery

## Phase 3
- Pipeline
- CFD
- Flow Assurance
- Digital Twin

## Phase 4
- HPC Cluster
- AI Agents
- Autonomous Oilfield

---

# Technology Stack

- .NET 10
- Avalonia UI
- Blazor
- .NET MAUI
- Rust
- CUDA
- OpenFOAM
- OPM
- DWSIM
- CesiumJS
- HelixToolkit
- VTK
- ONNX Runtime
- ML.NET

