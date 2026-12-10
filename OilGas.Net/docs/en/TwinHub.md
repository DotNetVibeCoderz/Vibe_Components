# TwinHub — hosted digital twin (multi-field, roles, HMI)

TwinHub runs several digital oilfields at once as a server. Each field is either a demo simulation or a field wired to
real Modbus / MQTT / OPC UA drivers. It exposes:

- a REST API,
- a SignalR hub that streams snapshots and alarms,
- a role-based Blazor HMI that uses the Gallery's ISA-101 design tokens.

| | |
|---|---|
| Library | `src/OilGas.TwinServer`: field hosting, auth, API, hub, audit |
| Host | `apps/OilGas.TwinHub`: ASP.NET Core with API, SignalR and the Blazor Server HMI |
| Tests | `tests/OilGas.TwinServer.Tests`: 33 tests on a real Kestrel host on a loopback port |
| Run | `dotnet run --project apps/OilGas.TwinHub` then open http://localhost:5280 |

![Sign-in](../images/twinhub-login.png)

## Architecture
```
FieldRegistry (IHostedService)
 ├─ FieldHost "alpha"  ── tick loop (own background task) ── FieldRuntime
 │     │                                                     ├─ DemoFieldRuntime: DemoOilfield stepped in sim time
 │     │                                                     └─ DriverFieldRuntime: Modbus/MQTT/OPC UA/Simulator → ScadaScanner (real time)
 │     ├─ SafetyEnvelope + ActionGuard (every set-point)       → TagDatabase → AlarmEngine → Historian → DigitalTwinEngine → WorkOrders
 │     ├─ snapshot every tick ──► TwinHubBroadcaster ──► SignalR group "field:alpha"
 │     └─ AuditTrail (writes, acks, envelope, faults, users, sign-ins; JSON lines)
 └─ FieldHost "bravo" …
```
- **Lifecycle.** Fields start concurrently on application start and stop gracefully on shutdown. The current tick
  finishes, then the scanner loops stop. An Admin can stop or start each field at runtime.
- **Health.** `/health` returns JSON per field. Healthy means every enabled field is running and ticking. Degraded means
  a field is starting, stopped or stale. Unhealthy means a field is faulted or none is running. `/health/live` is a
  liveness probe.
- **Defence in depth.** Every operation on `FieldHost` takes a `TwinActor` (user + role) and checks the role again,
  behind the HTTP/hub authorization policies. The Blazor HMI calls the same methods, so it cannot skip a check either.

## Configuration (`appsettings.json`, section `TwinServer`)
```jsonc
"TwinServer": {
  "DataDirectory": "data",                // users.json, audit.jsonl, file historians (git-ignored)
  "Auth": { "SigningKey": "", "TokenLifetime": "08:00:00", "SeedDemoUsers": true },
  "Fields": [
    { "Id": "alpha", "Name": "Alpha Offshore", "Kind": "Demo", "WellCount": 4,
      "TickInterval": "00:00:01", "SimulatedStep": "00:00:30", "WarmUp": "00:30:00" },
    { "Id": "charlie", "Kind": "Drivers", "Enabled": false, "WellCount": 1,
      "Drivers": [ { "Name": "RTU1", "Type": "Modbus", "Host": "192.168.10.21", "Port": 502 },
                   { "Name": "BROKER", "Type": "Mqtt", "Host": "192.168.10.5" },
                   { "Name": "PLC", "Type": "OpcUa", "Endpoint": "opc.tcp://192.168.10.30:4840" } ],
      "Tags": [ { "Name": "WELL-01.WHP", "Driver": "RTU1", "Address": "1/hr:0:float32", "Unit": "psi", "Hi": 1500 },
                { "Name": "WELL-01.CHOKE_SP", "Driver": "RTU1", "Address": "1/hr:100:float32", "Writable": true } ] }
  ]
}
```
- **Driver fields** use the demo tag naming (`WELL-01.WHP`, `SEP-01.LEVEL`…). That way the twin graph, KPIs, anomaly
  detectors and safety envelope bind automatically. Tags without an envelope constraint cannot be written (fail-safe).
- **Simulator driver.** `"Type": "Simulator"` runs the built-in simulator in real time. Use it for bench tests without
  hardware.
- **Signing key.** Set `TwinServer__Auth__SigningKey` (≥ 32 bytes, or `base64:…`) through an environment variable or
  user secrets, never in the repository. Without it, a random per-process key is used and tokens die on restart.

## Roles
| Capability | Viewer | Operator | Engineer | Admin |
|---|:-:|:-:|:-:|:-:|
| Fields, snapshots, tags, history, alarms, envelope, work orders, hub stream | ✅ | ✅ | ✅ | ✅ |
| Guard preview (what-if, nothing written) | ✅ | ✅ | ✅ | ✅ |
| Acknowledge / shelve / unshelve alarms | | ✅ | ✅ | ✅ |
| Write set-points (`Check` mode: rejected outside the envelope) | | ✅ | ✅ | ✅ |
| Ask the operations agent (`OILGAS_LLM_*`) | | ✅ | ✅ | ✅ |
| `Clamp` mode writes, envelope limits, permissive, manual overrides, autonomy mode | | | ✅ | ✅ |
| Create / advance work orders, read the audit trail | | | ✅ | ✅ |
| Fault injection (demo/simulator), field start/stop, user administration | | | | ✅ |

The policies are `twin.view`, `twin.operate`, `twin.engineer` and `twin.admin`. Each one requires that role or higher.

## Authentication
- **API.** `POST /api/auth/token {"userName","password"}` returns an HS256 JWT. Send it as `Authorization: Bearer …`.
  - The JWT is implemented in-house: no package dependency, constant-time signature check, plus `iss`/`aud`/`exp`/`nbf`
    validation.
  - Under `/api` only bearer tokens are accepted. Cookies are ignored there, which avoids CSRF.
- **HMI.** Cookie sign-in at `/login`: static SSR form with antiforgery, `HttpOnly`, `SameSite=Strict`, sliding 8 h.
  Sign-out is a POST to `/logout`.
- **SignalR.** `/hubs/twin` accepts the bearer token as `?access_token=` or the HMI cookie.
- **User store.** `data/users.json` holds PBKDF2-SHA256 hashes (210 000 iterations, 16-byte salt).
  - Five failed sign-ins lock the account for 5 minutes.
  - The store is authoritative on every request: a disabled or deleted user loses access immediately, including
    existing tokens and cookies, and role changes apply at once.
  - The last active Admin cannot be demoted, disabled or deleted.

### Demo users (seeded when `users.json` does not exist)
| User | Password | Role |
|---|---|---|
| `viewer` | `Viewer#2026` | Viewer |
| `operator` | `Operator#2026` | Operator |
| `engineer` | `Engineer#2026` | Engineer |
| `admin` | `Admin#2026` | Admin |

> Outside a lab, set `Auth:SeedDemoUsers=false`, change these passwords (Users page or `PUT /api/users/{name}`) and
> configure a signing key. TwinHub logs a warning at start-up while the demo users are enabled.

## REST API
OpenAPI document: `GET /openapi/v1.json`. It is generated from the endpoint table and includes each endpoint's policy
as `x-policy`.

| Method & path | Policy | Purpose |
|---|---|---|
| `POST /api/auth/token` | anonymous | Bearer token |
| `GET /api/me` | view | Current user and role |
| `GET /api/fields` · `/api/fields/{id}` | view | Field list or summary (status, health, tick, headline KPIs) |
| `GET /api/fields/{id}/snapshot` | view | KPIs, wells, alarms, anomalies, work orders, models, alerts, faults |
| `GET /api/fields/{id}/tags` | view | SCADA tags with current value and quality |
| `GET /api/fields/{id}/tags/{tag}/history?from&to&pixels` | view | Historian `ReadPlot` (min/max per pixel) |
| `GET …/history?aggregate=Average&intervalSeconds=60` | view | Historian `ReadAggregates` (any `HistorianAggregate`) |
| `GET /api/fields/{id}/alarms[?includeShelved=true]` · `/alarms/journal` | view | Annunciated alarms / journal |
| `GET /api/fields/{id}/envelope` · `/workorders` | view | Safety envelope, work orders |
| `POST /api/fields/{id}/setpoints/preview` | view | Guard verdict without writing |
| `POST /api/fields/{id}/setpoints` `{tag,value,mode?,reason?}` | operate | Guarded write: 200 with the decision, **422** with the reasons when rejected |
| `POST /api/fields/{id}/alarms/{alarmId}/ack` · `/alarms/ack-all` | operate | Acknowledge (alarm id URL-encoded, e.g. `WELL-01.ESP.TEMP%23Hi`) |
| `POST /api/fields/{id}/alarms/{alarmId}/shelve` `{minutes,reason}` · `/unshelve` | operate | Shelve (≤ 24 h) / unshelve |
| `POST /api/fields/{id}/agent/ask` `{question}` | operate | LLM operations agent (409 when `OILGAS_LLM_API_KEY` is not set) |
| `PUT /api/fields/{id}/envelope/constraints/{tag}` `{min,max,maxStep}` | engineer | Change set-point limits (inside the instrument range) |
| `PUT /api/fields/{id}/envelope/permissive` · `POST/DELETE …/envelope/overrides/{assetOrTag}` | engineer | Permissive, manual override |
| `PUT /api/fields/{id}/autonomy` `{mode}` | engineer | `Advisory`, `SupervisedAutonomous` or `Autonomous` |
| `POST /api/fields/{id}/workorders` · `/workorders/{woId}/transition` | engineer | Work orders |
| `GET /api/audit?field&action&user&take` | engineer | Audit trail, newest first |
| `POST/DELETE /api/fields/{id}/faults` | admin | Inject or clear simulated faults |
| `POST /api/fields/{id}/start` · `/stop` | admin | Field lifecycle |
| `GET/POST /api/users` · `PUT/DELETE /api/users/{name}` | admin | User administration |
| `GET /health` · `/health/live` | anonymous | Health checks |

Errors are `ProblemDetails`:

| Status | Meaning |
|---|---|
| 401 | Not authenticated |
| 403 | Role too low |
| 404 | Unknown field, tag or alarm |
| 409 | Conflict, or unsupported (e.g. fault injection on a real-driver field) |
| 422 | Rejected by the guard |
| 429 | Locked out |

```bash
TOKEN=$(curl -s -X POST localhost:5280/api/auth/token -H 'content-type: application/json' \
  -d '{"userName":"operator","password":"Operator#2026"}' | jq -r .accessToken)
curl -s -X POST localhost:5280/api/fields/alpha/setpoints -H "Authorization: Bearer $TOKEN" \
  -H 'content-type: application/json' -d '{"tag":"WELL-01.CHOKE_SP","value":42,"reason":"trim"}'
```

## Set-points: always guarded
Every set-point write goes through the same path. Clients cannot bypass it.

1. `FieldHost.WriteSetpointAsync` builds a `ProposedAction` with `Source = hmi:<user>`.
2. `ActionGuard.Apply` evaluates it against the field's `SafetyEnvelope`. The checks run in this order: constraint
   exists, permissive, manual override, finite value, fresh current value, limits / max step, allowed directions,
   alarm lockout, interlocks, minimum write interval.
3. Only an allowed action is written through the SCADA scanner.

`Check` mode, the default, rejects anything outside the envelope. `Clamp` mode (Engineer) clamps into the envelope, but
hard conditions still reject. The decision is written to the guard log and to the TwinHub audit trail with the user
name, verdict and reasons. Real-driver fields with missing data reject writes, because stale data is fail-safe.

## SignalR hub `/hubs/twin`
| Client → server | Server → client |
|---|---|
| `JoinField(id)` returns the latest snapshot and joins group `field:<id>` | `snapshot` (`FieldSnapshotDto`, every tick) |
| `LeaveField(id)`, `GetFields()` | `alarm` (`AlarmEventDto`, every ISA-18.2 state change) |
| `AcknowledgeAlarm(fieldId, alarmId)` (Operator+) | |

```js
const conn = new signalR.HubConnectionBuilder()
  .withUrl("/hubs/twin", { accessTokenFactory: () => token }).build();
conn.on("snapshot", s => render(s));
await conn.start(); await conn.invoke("JoinField", "alpha");
```

## The HMI
The HMI uses the same ISA-101 tokens as the Gallery (`wwwroot/app.css` is a copy, extended in `twinhub.css`).
- **Display bar.** It replaces the Gallery's stratigraphic rail. Status lamps show field health: grey is normal, amber
  is a warning, a blinking red lamp is a high-priority unacknowledged alarm, a dashed lamp is offline.
- **Field overview.** Shows every field: status, health, process time, oil/gas rate, production efficiency, alarms.

  ![Overview](../images/twinhub-overview.png)

- **Field dashboard.** Shows:
  - KPIs, a wells table, and ISA-18.2 alarms with Ack/Shelve per role;
  - four historian trends, anomalies and work orders (Engineer can create and advance them);
  - Engineer controls: autonomy mode and permissive;
  - Admin controls: fault injection and field start/stop.

  Live updates come over the Blazor circuit, from `FieldHost.SnapshotPublished`, throttled to 2 Hz.

  | Operator | Viewer |
  |---|---|
  | ![Operator](../images/twinhub-dashboard-operator.png) | ![Viewer](../images/twinhub-dashboard-viewer.png) |

- **Set-point panel.** It shows the tag, current value, limits, max step, allowed directions, any override, and every
  interlock with its live monitored value and trip state. "Preview guard" shows the verdict without writing. "Write"
  applies it, and the guard decision (verdict, applied value, reasons) is displayed. For a Viewer the panel is hatched
  and read-only.
- **Audit trail** (Engineer+): filter by field, action and user. Rejected actions are highlighted.
- **Users** (Admin): create users, change roles, enable/disable, reset passwords, delete.

### Screenshots of authenticated pages
For demos and documentation there is a **development-only** auto-login, `/account/dev-login?user=<name>&returnUrl=/…`.
It is mapped only when **all** of these hold:
- `ASPNETCORE_ENVIRONMENT=Development`;
- `TwinHub__EnableDevAutoLogin=true` (it is `false` in `appsettings.json`);
- the request comes from loopback.

It is audited as `auth.dev-login`.

```powershell
$env:ASPNETCORE_ENVIRONMENT="Development"; $env:TwinHub__EnableDevAutoLogin="true"
dotnet run --project apps/OilGas.TwinHub --no-launch-profile --urls http://localhost:5280
./build/screenshot.ps1 -Url "http://localhost:5280/account/dev-login?user=operator&returnUrl=/fields/alpha" `
  -Out C:/full/path/docs/images/twinhub-dashboard-operator.png -Height 1250
```
(`screenshot.ps1` resolves `-Out` against the process directory, so pass an absolute path.)

## Tests (`tests/OilGas.TwinServer.Tests`, 33)
- **Authentication:** token issue and refusal, tampered token, role matrix (10 policy cases → 401/403/200), a disabled
  user's token stops working.
- **Fields:** two fields (4 and 3 wells) run concurrently and their snapshots advance; field stop/start changes status
  and health; a simulator-driver field scans in real time; an unreachable Modbus field stays up and rejects writes
  fail-safe.
- **Set-points:** a write inside the envelope is Accepted, written and audited; a write outside it is rejected with 422
  and the reasons; a tag without a constraint is rejected; `Clamp` needs Engineer.
- **Alarms and audit:** an alarm ack is recorded with the user (alarm `AcknowledgedBy` plus audit), a Viewer gets 403,
  shelving works; the audit trail can be queried and is persisted to `audit.jsonl`.
- **Platform:** history (plot and aggregates, 404/400 cases), health, OpenAPI, user administration, SignalR via a raw
  WebSocket with the JSON protocol (auth required, group snapshot received, Viewer ack refused), JWT and PBKDF2 unit
  tests.

`Microsoft.AspNetCore.Mvc.Testing` and `Microsoft.AspNetCore.SignalR.Client` are not in `Directory.Packages.props`.
The tests therefore start a real Kestrel host on `127.0.0.1:0` and speak the SignalR JSON protocol over
`ClientWebSocket`.

## Limits
- OPC UA runs with security None (see `PLAN.md`); MQTT runs without TLS. Run driver fields on an isolated OT network.
- The LLM operations agent is available on demo fields only, because `OperationsAgent` is bound to `DemoOilfield`.
- The audit trail is append-only JSON lines and has no tamper sealing. Forward it to a SIEM for regulated use.
- HMI sessions keep the role they started with until the circuit reconnects. Operations still re-check that role, and
  the cookie is re-validated on every HTTP request.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
