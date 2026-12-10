# OilGas.Core

The foundation every other OilGas.Net package builds on: units of measure, physical constants, a domain event bus,
a plugin system, a memory-efficient time series and JSON serialization.

## Features
- **Units of measure**: ~80 SI and oilfield units across 22 dimensions (bbl, scf, Mcf/d, psia, ppg, mD, cP, °F/°R, …),
  LAS-style aliases (`M`, `F`, `psia`, `STB`), dimension-checked conversion, in-place span conversion with FMA.
- **`Quantity`**: an immutable value stored in SI with dimension safety (`3000.0.Psi() + 10.0.Bar()`).
- **Constants**: gas constant (SI and field), standard conditions, Darcy and radial-flow constants.
- **`EventBus`**: thread-safe publish/subscribe with base-type and interface dispatch, sync and async handlers.
- **Plugins**: `IOilGasPlugin` + `PluginHost` with a calculator registry and isolated, collectible `AssemblyLoadContext` loading.
- **`TimeSeries`**: struct-of-arrays storage, binary-search lookup, linear interpolation, slicing, resampling and
  aggregates (average, min, max, sum, count, first, last, time-weighted average).
- **Serialization**: shared `JsonSerializerOptions` and an AOT-safe source-generated `CoreJsonContext`.
- **Branding**: `OilGasInfo` exposes the product name, version and the credit line in English and Indonesian.

## Quick start
```csharp
using OilGas.Core.Data;
using OilGas.Core.Events;
using OilGas.Core.Units;

double bar = U.Convert(3000, U.Psi, U.Bar);                       // 206.84
var whp = 1450.0.Psi() + 5.0.Bar();
Console.WriteLine(whp.ToString(U.Psi));                           // 1522.52 psi

var ts = new TimeSeries("WHP", "psi");
var t0 = DateTime.UtcNow;
for (int i = 0; i < 600; i++) ts.Add(t0.AddSeconds(i), 1450 + Math.Sin(i / 30.0) * 20);
var hourly = ts.Resample(TimeSpan.FromMinutes(5), Aggregate.TimeWeightedAverage);

var bus = new EventBus();
bus.Subscribe<IDomainEvent>(e => Console.WriteLine($"event at {e.OccurredAt:O}"));
```

## Key API
| Type | Purpose |
|---|---|
| `U` | Unit catalog, `Parse`, `TryParse`, `Convert` (scalar and span) |
| `Unit`, `Dimension`, `Quantity` | Unit definition, dimension enum, dimension-safe value |
| `Constants` | Physical and oilfield constants |
| `EventBus`, `DomainEvent` | In-process domain events |
| `IOilGasPlugin`, `PluginHost` | Plugin contract and host |
| `TimeSeries`, `Sample`, `Aggregate` | Time series storage and analytics |
| `OilGasJson`, `CoreJsonContext` | JSON options and source-generated context |
| `Guard` | Validation of engineering inputs |

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
