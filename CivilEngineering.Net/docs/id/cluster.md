# Klaster simulasi terdistribusi

[English](../en/cluster.md) | Bahasa Indonesia

`CivilEngineering.Cluster` memecah studi besar menjadi tugas dan menjalankannya di banyak worker. Studi yang umum adalah setiap kombinasi beban suatu struktur, ansambel banjir Monte Carlo, atau sapuan parameter. Kode yang sama berjalan dalam satu proses untuk pengujian dan mesin tunggal, atau sebagai koordinator dengan worker lewat HTTP, di Docker, atau di Kubernetes. Beberapa tenant dapat berbagi satu klaster.

```bash
dotnet add package CivilEngineering.Cluster
```

Pustaka ini hanya memakai base class library .NET dan kompatibel dengan AOT. Host `tools/CivilEngineering.ClusterHost` adalah minimal API ASP.NET Core.

## Konsep

| Istilah | Arti |
|---|---|
| Jenis job (`IJobType`) | Memecah payload JSON menjadi input tugas (`Partition`), menjalankan satu tugas (`Execute`), dan menggabungkan hasilnya (`Aggregate`). Jenis job harus deterministik |
| Job | Satu pengiriman oleh satu tenant: jenis job dan payload. Job punya status (`Queued`, `Running`, `Succeeded`, `Failed`, `Cancelled`) dan nilai progres |
| Tugas | Satu unit kerja. Worker menyewanya (lease) untuk waktu terbatas dan memperpanjangnya dengan heartbeat. Bila lease kedaluwarsa, tugas kembali ke antrean. Tugas yang gagal diulang sampai `maxAttempts` kali |
| Koordinator (`ClusterCoordinator`) | Mengelola antrean, lease, pengulangan, pembatalan, progres, tenant, dan hasil |
| Worker (`ClusterWorker`) | Menyewa tugas, menjalankannya dengan `JobTypeRegistry` miliknya, mengirim heartbeat, dan melaporkan hasil atau kegagalan |
| Tenant | Pemilik job dan hasil, diautentikasi dengan API key, dengan batas opsional |

### Jenis job bawaan

| Nama | Tugas | Hasil |
|---|---|---|
| `structural-combinations` | Satu analisis statik linear per kasus beban atau kombinasi dari model JSON struktur (format `StructuralModelJson`) | Selubung (maks dan min dengan kasus penentu) perpindahan, reaksi, dan gaya ujung batang |
| `flood-monte-carlo` | Satu simulasi hujan-di-grid local-inertial 2D per realisasi, dengan badai yang diambil dari pembangkit acak ber-seed | Peta peluang terlampaui P(h_maks > ambang) untuk setiap ambang, serta peta kedalaman rata-rata dan maksimum |
| `parameter-sweep` | Satu jalannya jenis job lain per kombinasi nilai parameter (perkalian kartesius) | Tabel sapuan: nilai parameter diikuti keluaran skalar |

Format payload didokumentasikan pada `StructuralCombinationJobType`, `FloodMonteCarloJobType`, dan `ParameterSweepJobType`. `DelegateJobType` mengubah tiga lambda menjadi jenis job Anda sendiri.

Hasil tidak bergantung pada cara pekerjaan dibagi. `JobRunner.RunSerial` memberi JSON yang sama dengan jalannya klaster, dan pengujian memeriksa hal ini untuk setiap jenis bawaan.

## Klaster dalam proses

```csharp
using System.Text.Json.Nodes;
using CivilEngineering.Cluster;
using CivilEngineering.Cluster.JobTypes;

await using var cluster = new InProcessCluster(workerCount: 4);

JsonNode? flood = await cluster.RunAsync(FloodMonteCarloJobType.TypeName, new JsonObject
{
    ["realisations"] = 16,
    ["seed"] = 42,
    ["grid"] = new JsonObject { ["columns"] = 20, ["rows"] = 20, ["cellSize"] = 10 },
    ["thresholds"] = new JsonArray(0.05, 0.2),
});
Console.WriteLine(flood!.ToJsonString()[..120]);

// A job type of your own: each task squares one value.
var registry = JobTypeRegistry.CreateDefault().Register(new DelegateJobType("squares",
    payload => [.. payload["values"]!.AsArray().Select(v => (JsonNode)JsonValue.Create(v!.GetValue<double>()))],
    (input, ct) => JsonValue.Create(input.GetValue<double>() * input.GetValue<double>()),
    (payload, results) => JsonValue.Create(results.Sum(r => r.GetValue<double>()))));
await using var custom = new InProcessCluster(workerCount: 2, jobTypes: registry);
Console.WriteLine(await custom.RunAsync("squares", new JsonObject { ["values"] = new JsonArray(1.0, 2.0, 3.0) }));   // 14
```

`cluster.Coordinator` memberi akses ke `Submit`, `GetJob` (progres), `Cancel`, `GetTasks`, dan `GetResult`.

## Menjalankan secara lokal lewat HTTP

```bash
export CENET_CLUSTER_WORKER_TOKEN=local-secret
export CENET_CLUSTER_TENANTS='[{"id":"acme","apiKey":"acme-key"}]'
dotnet run --project tools/CivilEngineering.ClusterHost -- coordinator --port 8080
# in two more terminals
dotnet run --project tools/CivilEngineering.ClusterHost -- worker --coordinator-url http://localhost:8080 --port 8081
dotnet run --project tools/CivilEngineering.ClusterHost -- worker --coordinator-url http://localhost:8080 --port 8082
```

Klien memakai `ClusterClient`:

```csharp
using CivilEngineering.Cluster.Http;

using var http = new HttpClient { BaseAddress = new Uri("http://localhost:8080/") };
var client = new ClusterClient(http, apiKey: "acme-key");
try
{
    JobInfo job = await client.SubmitAsync(FloodMonteCarloJobType.TypeName, new JsonObject { ["realisations"] = 32 });
    JobInfo done = await client.WaitForCompletionAsync(job.Id);
    Console.WriteLine($"{done.Status} {done.Progress:P0}: {(await client.GetResultAsync(job.Id)).Result?.ToJsonString().Length} bytes");
}
catch (HttpRequestException ex)
{
    Console.WriteLine($"No coordinator at {http.BaseAddress}: {ex.Message}");
}
```

## Konfigurasi

Semua pengaturan berupa variabel environment. Argumen baris perintah menimpanya.

| Variabel | Argumen | Bawaan | Arti |
|---|---|---|---|
| `CENET_CLUSTER_MODE` | `coordinator` / `worker` | coordinator | Peran |
| `CENET_CLUSTER_PORT` | `--port` | 8080 | Mendengarkan di `http://0.0.0.0:PORT` |
| `CENET_CLUSTER_URLS` | `--urls` | | URL yang didengarkan (menimpa port) |
| `CENET_CLUSTER_WORKER_TOKEN` | | wajib | Rahasia bersama antara koordinator dan worker-nya |
| `CENET_CLUSTER_TENANTS` | | | Tenant sebagai array JSON |
| `CENET_CLUSTER_TENANTS_FILE` | `--tenants-file` | | Jalur berkas JSON tenant |
| `CENET_CLUSTER_COORDINATOR_URL` | `--coordinator-url` | http://localhost:8080 | URL koordinator, dipakai worker |
| `CENET_CLUSTER_WORKER_CONCURRENCY` | `--concurrency` | jumlah prosesor | Tugas yang dijalankan worker secara bersamaan |
| `CENET_CLUSTER_LEASE_SECONDS` | `--lease-seconds` | 30 | Lama lease. Worker mengirim heartbeat setiap sepertiganya |
| `CENET_CLUSTER_MAX_ATTEMPTS` | | 3 | Jumlah percobaan bawaan per tugas |
| `CENET_CLUSTER_POLL_SECONDS` | | 1 | Seberapa sering worker yang menganggur menanyai koordinator |
| `CENET_CLUSTER_WORKER_ID` | `--worker-id` | nama host ditambah akhiran acak | Nama worker |

## Endpoint API

Koordinator menyajikan deskripsi OpenAPI 3.1 di `/openapi.json`. Panggilan tenant mengirim `X-Api-Key`. Panggilan worker mengirim `X-Worker-Token`.

| Metode dan jalur | Siapa | Kegunaan |
|---|---|---|
| `GET /healthz` | siapa saja | Liveness |
| `GET /readyz` | siapa saja | Readiness. Worker siap setelah berhasil menghubungi koordinator |
| `GET /openapi.json` | siapa saja | Deskripsi API |
| `GET /api/v1/job-types` | tenant | Jenis job yang terdaftar |
| `POST /api/v1/jobs` | tenant | Kirim `{ "jobType", "payload", "name"?, "maxAttempts"? }`. Mengembalikan 202 dengan job, 400 untuk job tidak valid, 429 bila batas tercapai |
| `GET /api/v1/jobs` | tenant | Job milik pemanggil |
| `GET /api/v1/jobs/{id}` | tenant | Status dan progres |
| `GET /api/v1/jobs/{id}/result` | tenant | Hasil. Nilainya null sampai job berhasil |
| `GET /api/v1/jobs/{id}/tasks` | tenant | Tugas dengan input, percobaan, dan hasil |
| `DELETE /api/v1/jobs/{id}` atau `POST /api/v1/jobs/{id}/cancel` | tenant | Membatalkan job |
| `POST /api/v1/worker/lease` | worker | Menyewa tugas berikutnya `{ "workerId", "leaseSeconds"? }`. Mengembalikan 204 bila tidak ada pekerjaan |
| `POST /api/v1/worker/tasks/{taskId}/heartbeat` | worker | Memperpanjang lease. Jawabannya `Active`, `Lost`, atau `Cancelled` |
| `POST /api/v1/worker/tasks/{taskId}/complete` | worker | Melaporkan hasil |
| `POST /api/v1/worker/tasks/{taskId}/fail` | worker | Melaporkan percobaan yang gagal |
| `GET /api/v1/cluster/status` | token worker | Penghitung dan worker yang aktif |

## Multi-tenant

```json
[
  { "id": "acme", "apiKeySha256": "<lower-case hex SHA-256 of the key>", "maxConcurrentTasks": 16, "maxActiveJobs": 8 },
  { "id": "demo", "apiKey": "demo-key", "maxConcurrentTasks": 2, "taskQuota": 10000 }
]
```

- **Kunci.** Klaster hanya menyimpan hash SHA-256 dari kunci dan membandingkannya dalam waktu konstan. `ApiKeyHasher.Hash(key)` menghitung nilai untuk `apiKeySha256`. Kunci tidak pernah dicatat di log.
- **Isolasi.** Tenant hanya melihat dan membatalkan job, tugas, dan hasilnya sendiri. Job tenant lain tampak sama dengan job yang tidak ada (404).
- **Batas.**
  - `maxConcurrentTasks` membatasi berapa tugas sebuah tenant yang berjalan sekaligus.
  - `maxActiveJobs` membatasi berapa job-nya yang belum selesai.
  - `taskQuota` membatasi berapa tugas yang boleh dikirimnya secara total.
  - Melampaui batas mengembalikan HTTP 429 (`ClusterQuotaExceededException` dalam proses).
- **Keadilan.** Lease bergiliran round-robin di antara tenant, sehingga job besar satu tenant tidak membuat tenant lain kelaparan.

## Docker dan Kubernetes

`deploy/` berisi berkas berikut:

- `Dockerfile` multi-tahap yang berjalan sebagai pengguna non-root.
- `docker-compose.yml` dengan satu koordinator dan N worker.
- Manifest Kubernetes: namespace, ConfigMap dan Secret, Deployment dan Service koordinator, Deployment worker, dan HorizontalPodAutoscaler.

```bash
docker build -f deploy/Dockerfile -t cenet-cluster:0.2.0 .
CENET_CLUSTER_WORKER_TOKEN=$(openssl rand -hex 24) docker compose -f deploy/docker-compose.yml up --scale worker=4
kubectl apply -k deploy/kubernetes
```

Lihat [deploy/README.md](../../deploy/README.md) untuk secret dan registry image.

## Batasan

- Koordinator menyimpan state di memori. Jalankan satu replika. Restart menghilangkan job yang belum selesai, dan klien harus mengirimnya lagi.
- Input dan hasil tugas dikirim sebagai JSON, yang cocok untuk studi berisi banyak simulasi berukuran sedang. Cara ini tidak cocok untuk satu model raksasa.
- Sebuah tugas dapat berjalan lebih dari sekali (setelah lease hilang). Karena itu jenis job harus deterministik dan tanpa efek samping.
- Host berbicara HTTP biasa. Pasang TLS di depannya.
- Worker menjalankan jenis job yang dikompilasi ke dalam host. Untuk menambah jenis kustom, bangun host sendiri yang memanggil `ClusterHostApp.Build` dengan `settings.JobTypes` diisi.

Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
