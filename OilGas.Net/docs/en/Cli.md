# `oilgas` command-line tool

```bash
dotnet tool install -g OilGas.Cli      # or: dotnet run --project tools/OilGas.Cli -- <command>
oilgas --help
```

| Command | Purpose | Example |
|---|---|---|
| `info` | Version, runtime, Rust engine status, credits | `oilgas info` |
| `units convert` / `units list` | Unit conversion | `oilgas units convert 1 bbl m3` |
| `pvt` | Black-oil PVT table | `oilgas pvt --api 32 --gas-sg 0.8 --gor 450 --temp 180 --csv` |
| `nodal` | Nodal analysis + tubing sensitivity | `oilgas nodal --pr 3200 --pi 1.8 --tubing-id 2.992` |
| `decline <csv>` | Arps fit + EUR from `time_days,rate` | `oilgas decline prod.csv --limit 20` |
| `las info <file>` | LAS header and curve statistics | `oilgas las info well.las` |
| `las interpret <file>` | Petrophysics and pay summary; `--out` writes the interpreted LAS | `oilgas las interpret well.las --sw-model Simandoux` |
| `segy <file>` | SEG-Y headers and geometry | `oilgas segy survey.sgy` |
| `survey` | Trajectory plan (build & hold or `--horizontal`) | `oilgas survey --kop 3000 --bur 2.5 --tvd 9000 --disp 4000` |
| `volumetrics` | Monte Carlo STOIIP and 1P/2P/3P | `oilgas volumetrics --area-p90 600 --area-p10 1800 --h 40` |
| `hydrate` | Hydrate temperature, subcooling, inhibitor dosing | `oilgas hydrate --p 1500 --t 40 --inhibitor MEG` |
| `pipeline gas` | Gas line P/T profile | `oilgas pipeline gas --length 120 --id 500 --q 6 --equation PanhandleB` |
| `pipeline integrity` | MAOP (B31.8) + modified B31G | `oilgas pipeline integrity --depth 5 --defect-length 200` |
| `refinery` | Refinery run for a crude | `oilgas refinery --crude Maya --rate 100000` |
| `field` | Run the simulated digital oilfield | `oilgas field --hours 3 --fault PipelineLeak` |
| `copilot "<question>"` | Ask the LLM copilot (env: `OILGAS_LLM_*`) | `oilgas copilot "ESP risk at 7 mm/s, 300 °F?"` |
| `native bench` | Rust vs managed benchmark | `oilgas native bench --size 160` |
| `deck run` / `deck convert` | Run an Eclipse/OPM deck in the OilGas.Net simulator / normalise it | `oilgas deck run SPE1.DATA` |
| `opcua serve` / `opcua browse` | Serve the simulated field over OPC UA / browse and read a server | `oilgas opcua browse opc.tcp://localhost:4840` |

Tables print aligned in a terminal. Add `--csv` (where supported) for machine-readable output.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
