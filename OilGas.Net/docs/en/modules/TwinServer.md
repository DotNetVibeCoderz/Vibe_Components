# OilGas.TwinServer

Hosted digital-twin service: runs many fields concurrently inside an ASP.NET Core application and adds a REST API, a
SignalR hub, authentication, Viewer/Operator/Engineer/Admin roles and an audit trail. The ready-made host with the
Blazor HMI is `apps/OilGas.TwinHub`; see [TwinHub](../TwinHub.md) for configuration, API, roles and screenshots.

## Key types
| Type | Purpose |
|---|---|
| `TwinServerExtensions.AddTwinServer` / `MapTwinServer` | Register field hosting, JWT + cookie auth, policies, SignalR, health checks; map API, hub, `/health`, `/openapi/v1.json` |
| `FieldRegistry` | `IHostedService` owning all fields; concurrent start, graceful stop |
| `FieldHost` | One field: tick loop, snapshots, alarm events, role-checked and audited operations |
| `DemoFieldRuntime` / `DriverFieldRuntime` | `DemoOilfield` in simulated time / Modbus, MQTT, OPC UA or simulator drivers in real time |
| `ActionGuard` + `SafetyEnvelope` (from OilGas.Autonomy) | The only write path for set-points |
| `AuditTrail` | Thread-safe audit records (JSON lines) |
| `UserStore`, `PasswordHashing` | JSON user store, PBKDF2-SHA256, lockout |
| `JwtTokenService`, `TwinJwtHandler` | Minimal HS256 JWT issue/validate and authentication handler |
| `TwinHub`, `TwinHubBroadcaster` | SignalR hub `/hubs/twin` (`snapshot`, `alarm`) |
| `FieldsHealthCheck` | Healthy / Degraded / Unhealthy per field |

## Example
```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddTwinServer(o => o.Fields.Add(new FieldOptions { Id = "alpha", Name = "Alpha", WellCount = 4 }));
var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapTwinServer();
app.Run();
```

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
