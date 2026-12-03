# CLI and MCP server

English | [Bahasa Indonesia](../id/cli.md)

`cenet` runs CivilEngineering.Net from the command line. It inspects IFC models, analyses frames, processes terrain, designs drains and signals, and answers engineering questions. It is also a Model Context Protocol (MCP) server, so AI assistants such as Claude can use the same calculations.

## Install

```bash
dotnet tool install --global CivilEngineering.Cli
cenet --version
```

To install from a clone of the repository:

```bash
dotnet pack tools/CivilEngineering.Cli -c Release
dotnet tool install --global CivilEngineering.Cli --add-source artifacts/packages
```

## First steps

```bash
cenet ifc sample -o office.ifc
cenet ifc clash office.ifc --clearance 0.05
cenet struct example -o portal.json
cenet struct analyze portal.json --report report.md
cenet ask "Design discharge for C 0.7, 100 mm/h, 12 ha, rational method"
```

## Conventions

- `--help` works at every level: `cenet --help`, `cenet ifc --help`, `cenet ifc clash --help`.
- `--lang id` switches help and messages to Indonesian. Set `CENET_LANG=id` to make it permanent. Field names in results stay in English.
- `--json` prints machine-readable output. Status messages go to stderr, so stdout can be piped.
- Colours are used only in a terminal. Turn them off with `--no-color` or the `NO_COLOR` variable.
- Numbers use a decimal point: `0.002`, `5e6`. Units are fixed per option and shown in the help.
- IFC commands accept `sample` in place of a file, to try them without a model.

| Exit code | Meaning |
|---|---|
| 0 | Success |
| 1 | The command failed, or `ask` could not answer |
| 2 | Mistake on the command line |
| 130 | Cancelled with Ctrl+C |

A failed design check, such as an overstressed member, is a result and still exits with 0. Read the `ok` fields in `--json` output to act on it in a script.

## Commands

### units

```bash
cenet units convert 25 MPa kgf/cm2
cenet units convert 12 tf*m kN*m
cenet units list
```

### ifc

| Command | Purpose |
|---|---|
| `ifc sample -o office.ifc` | Write the sample three-storey office |
| `ifc info <file>` | Schema, storeys, element counts, materials |
| `ifc query <file> "<query>" [--limit n]` | Select elements |
| `ifc clash <file> [--clearance 0.05] [--csv out.csv]` | Hard clashes, and MEP elements too close to the structure |
| `ifc qto <file> [--by type\|storey\|material] [--csv out.csv] [--items out.csv]` | Quantities in groups, or per element |
| `ifc export <file> -o out.glb` | Convert to `.glb`, `.gltf` or Three.js `.json` |
| `ifc export <file> --tiles dir` | Write a 3D Tiles 1.1 tileset |

```bash
cenet ifc query office.ifc "IfcWall[Pset_WallCommon.IsExternal=true]"
cenet ifc query office.ifc "IfcBeam[Storey='Level 2'][Qto_BeamBaseQuantities.Length>5]"
```

The query operators are `=`, `!=`, `<`, `<=`, `>`, `>=` and `~=` (contains).

### struct

| Command | Purpose |
|---|---|
| `struct example -o portal.json` | Write an example model |
| `struct analyze <model>` | Linear analysis and SNI 1729 steel checks |
| `struct spectrum --ss --s1 --site` | SNI 1726:2019 design spectrum |
| `struct section ["WF 300x150"]` | Steel section properties, or the catalogue |
| `struct steel --section --length --mu ...` | Check one steel member |
| `struct beam --width --height --fc --mu ...` | Reinforcement of a concrete beam, SNI 2847 |

```bash
cenet struct analyze portal.json --combo "1.2D + 1.6L" --report report.md --json results.json
cenet struct spectrum --ss 0.8 --s1 0.4 --site SD --svg spectrum.svg
cenet struct steel --section "WF 300x150" --length 4 --mu 60 --vu 40
cenet struct beam --width 300 --height 500 --fc 30 --mu 150 --vu 120
```

In `struct analyze`, `--json` takes a file name and writes the full results. `--json -` prints the summary as JSON. With `--combo`, the steel checks use only that combination.

### gis

```bash
cenet gis dem --synthetic -o dem.asc --size 200 --cell 10
cenet gis info dem.asc
cenet gis hillshade dem.asc -o shade.png --color --z 2
cenet gis slope dem.asc -o slope.png
cenet gis contours dem.asc --interval 5 -o contours.geojson
cenet gis transform --from 4326 --to 32748 106.8272 -6.1754
```

Elevation grids are Esri ASCII (`.asc`). `gis slope` also writes `.asc`, and `gis contours` also writes `.svg`. Geographic coordinates are given as longitude, then latitude.

### hydro

```bash
cenet hydro frequency --series rain.csv --periods 2,10,50
cenet hydro idf --r24 120
cenet hydro idf --series rain.csv --periods 2,10,25 --svg idf.svg
cenet hydro rational --c 0.7 --i 100 --area 12
cenet hydro rational --c 0.6 --area 50 --r24 120 --length 1000 --slope 0.01
cenet hydro size --q 2.5 --slope 0.002
cenet hydro manning --width 3 --depth 1.5 --slope 0.001 --n 0.013
```

A rainfall series has one year per line. The last column holds the annual maximum in mm, and a header line is allowed. Areas are in hectares.

### solar and green

```bash
cenet solar position --lat -6.2 --lon 106.82 --date 2026-06-21 --time 14:00 --tz 7
cenet solar sunpath --lat -6.2 --lon 106.82 --svg sunpath.svg
cenet green ottv --facade West=200/80 --facade North=150/30 --sc 0.4
cenet green ship EEC1=15 EEC2=4 WAC1=8 ASD5=3
```

`green ottv` takes each facade as `orientation=wall area/glass area` in m², where the wall area includes the glass. `green ship` without arguments lists the GREENSHIP credits. It assumes that all prerequisites are met.

### transport

```bash
cenet transport webster --phase NS=700/1800 --phase EW=500/1800
cenet transport pkji --type 4/2T --flow 2500 --friction low --city 2
cenet transport pavement --esal 5e6 --cbr 6
```

### cost

```bash
cenet cost estimate office.ifc
cenet cost estimate office.ifc --rates rates.json --overhead 10 --tax 11
cenet cost rates
```

The built-in unit rates are **illustrative. They are not official AHSP prices** and are not suitable for a tender or a budget. Supply your own in a JSON file:

```json
{
  "currency": "IDR",
  "source": "Unit prices, Bandung 2026",
  "replaceDefaults": false,
  "rates": [
    { "code": "CON-02", "description": "RC beam", "ifcType": "IfcBeam", "material": "concrete", "basis": "volume", "rate": 6100000 }
  ]
}
```

`basis` is `volume`, `area`, `length`, `count` or `steelMass`. The first matching rate prices an element, and your rates come before the built-in ones. Set `replaceDefaults` to `true` to use only your own. Elements without a price are listed under "Unpriced".

### twin

```bash
cenet twin demo --minutes 10 --delay 300
```

The demo streams data from a synthetic bridge through the digital twin runtime. Halfway through, the strain jumps and the bridge loses stiffness. The output shows the alert and the drop in the natural frequencies.

### ask

```bash
cenet ask "Check WF 300x150 with Mu 60 kNm and length 4 m"
cenet ask "Hitung debit rencana metode rasional dengan C = 0,7, intensitas 100 mm/jam dan luas 12 ha"
cenet ask --provider anthropic --verbose "Summarise office.ifc and list its clashes"
```

Without a language model, `ask` works offline. It recognises keywords in English and Indonesian, reads the numbers and units, runs one tool and lists every value it assumed. When an input is missing, it tells you which. Ask something it does not recognise to see the supported questions.

With a language model, the model picks an agent, and the agent calls the tools. Your question and the tool results, including data from your files, are sent to that provider. `--offline` prevents this.

The provider comes from these variables, or from `--provider` and `--model`:

| Provider | Variables |
|---|---|
| `anthropic` | `ANTHROPIC_API_KEY`, and `ANTHROPIC_WORKSPACE_ID` if the key is not scoped to a workspace |
| `openai` | `OPENAI_API_KEY` |
| `azure` | `AZURE_OPENAI_ENDPOINT`, `AZURE_OPENAI_KEY`, `AZURE_OPENAI_DEPLOYMENT` |
| `gemini` | `GEMINI_API_KEY` |
| `ollama` | `OLLAMA_BASE_URL`, `OLLAMA_MODEL` |
| `openai-compatible` | `OPENAI_BASE_URL`, `OPENAI_MODEL`, and `OPENAI_API_KEY` if needed |

`CENET_LLM_PROVIDER` and `CENET_LLM_MODEL` set the defaults. [AI and agents](ai-agents.md) describes the clients.

### rag

```bash
cenet rag ask --docs docs/ "What concrete cover is required for footings?"
```

`rag ask` searches the `.md` and `.txt` files in a folder and answers with sources. Offline, it quotes the best matching sentences.

## MCP server

`cenet mcp` speaks the Model Context Protocol over stdin and stdout. An assistant starts it for you, so you do not need to run it yourself.

**Claude Code**

```bash
claude mcp add cenet -- cenet mcp
```

**Claude Desktop**: open Settings, Developer, Edit Config, and add the server to `claude_desktop_config.json`. Then restart Claude Desktop.

```json
{
  "mcpServers": {
    "cenet": {
      "command": "cenet",
      "args": ["mcp", "--root", "C:\\Projects\\models"]
    }
  }
}
```

If the assistant cannot find `cenet`, give the full path: `C:\\Users\\<you>\\.dotnet\\tools\\cenet.exe` on Windows, `/home/<you>/.dotnet/tools/cenet` on Linux, or `/Users/<you>/.dotnet/tools/cenet` on macOS.

The tools only read files. With `--root`, they can read only inside that folder, and relative paths start there. Without it, they can open any `.ifc` or `.json` file that your account can read.

| Discipline | Tools |
|---|---|
| Structural | `structural_analyze_model`, `structural_design_spectrum`, `structural_steel_section`, `structural_steel_member_check`, `structural_concrete_beam` |
| BIM | `bim_summary`, `bim_query`, `bim_clash`, `bim_quantity_takeoff` |
| Hydrology | `hydrology_frequency_analysis`, `hydrology_idf`, `hydrology_rational`, `hydrology_channel_sizing`, `hydrology_manning_flow` |
| Environment | `environment_solar_position`, `environment_ottv`, `environment_greenship` |
| Transport | `transport_webster`, `transport_pkji_capacity`, `transport_aashto93` |
| Cost | `cost_estimate`, `cost_unit_rates` |
| General | `convert_units` |

To check the server by hand, send it a line of JSON:

```bash
echo '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | cenet mcp
```

The server supports protocol versions 2024-11-05, 2025-03-26, 2025-06-18 and 2025-11-25.

## Use the agents in your own program

```csharp
using CivilEngineering.Agents;

var copilot = new EngineeringCopilot();   // offline; pass an ILlmClient to use a language model
CopilotAnswer answer = await copilot.AskAsync("IDF curve for R24 = 120 mm");
Console.WriteLine(answer.Text);
```

`EngineeringAgents.CreateToolRegistry()` returns the tools above for your own agent loop.

Results support a qualified engineer and do not replace their review.

---

Made by Gravicode Studios, led by Kang Fadhil
