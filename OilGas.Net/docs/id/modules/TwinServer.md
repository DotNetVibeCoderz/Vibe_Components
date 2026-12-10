# OilGas.TwinServer

Layanan digital twin terhosting. Ia menjalankan banyak lapangan sekaligus di dalam aplikasi ASP.NET Core, lalu
menambahkan REST API, hub SignalR, autentikasi, peran Viewer/Operator/Engineer/Admin dan audit trail. Host siap pakai
beserta HMI Blazor-nya adalah `apps/OilGas.TwinHub`. Lihat [TwinHub](../TwinHub.md).

## Tipe utama
| Tipe | Fungsi |
|---|---|
| `AddTwinServer` / `MapTwinServer` | Registrasi hosting lapangan, auth JWT + cookie, policy, SignalR, health check; pemetaan API, hub, `/health`, `/openapi/v1.json` |
| `FieldRegistry` | `IHostedService` pemilik semua lapangan; start bersamaan, stop rapi |
| `FieldHost` | Satu lapangan: loop tick, snapshot, event alarm, aksi yang diperiksa perannya dan diaudit |
| `DemoFieldRuntime` / `DriverFieldRuntime` | `DemoOilfield` (waktu simulasi) / driver Modbus, MQTT, OPC UA atau simulator (real time) |
| `AuditTrail`, `UserStore`, `JwtTokenService` | Audit (JSON lines), pengguna PBKDF2, JWT HS256 |
| `TwinHub` | Hub SignalR `/hubs/twin` (`snapshot`, `alarm`) |

Setiap set-point selalu melewati `ActionGuard` + `SafetyEnvelope` dari OilGas.Autonomy.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
