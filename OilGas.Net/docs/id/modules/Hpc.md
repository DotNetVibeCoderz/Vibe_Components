# OilGas.Hpc

Pustaka runner klaster HPC dan simulasi terdistribusi untuk OilGas.Net. Cakupannya ada tiga:

- solver dekomposisi domain untuk persamaan tekanan;
- klaster koordinator/worker sederhana berbasis TCP;
- alur kerja ansambel terdistribusi (volumetrik Monte Carlo, sweep simulasi reservoir, dan history matching ES-MDA).

Pustaka ini bergantung pada `OilGas.Core`, `OilGas.Math`, dan `OilGas.Reservoir`, serta ramah AOT: tanpa refleksi, dan seluruh JSON diproses lewat `Utf8JsonWriter`/`JsonDocument`.

## Fitur

- **Dekomposisi domain** (`OilGas.Hpc.DomainDecomposition`):
  - `PressureProblem` merakit sistem volume hingga berpusat sel untuk ∇·(λ∇p) = q pada grid terstruktur 2D/3D. Mobilitas di muka sel memakai rata-rata harmonik. Kondisi Dirichlet dapat dipasang di semua muka, atau hanya di muka x dengan muka lain tanpa aliran. Hasilnya berupa `CsrMatrix` SPD 7-titik (5-titik untuk 2D).
  - `GridPartition` membagi grid menjadi kotak px·py·pz dengan lapisan overlap, lalu mewarnai subdomain sehingga tidak ada dua kotak berwarna sama yang saling terkopel.
  - `SchwarzSolver` menyediakan metode Schwarz overlapping:
    - **aditif**: prekondisioner untuk CG, dengan seluruh solve subdomain berjalan paralel lewat `Parallel.For`;
    - **multiplikatif**: block Gauss-Seidel overlapping yang menyapu warna demi warna, dan subdomain dengan warna sama diselesaikan paralel.
  - Kedua metode memiliki varian **dua level** dengan ruang kasar Nicolaides (satu konstanta per subdomain). Pada varian aditif, koreksi kasar diterapkan dalam bentuk balancing simetris Q + (I − QA)M₁⁻¹(I − AQ), sehingga jumlah iterasi nyaris tidak bertambah ketika jumlah subdomain dinaikkan.
  - Solver subdomain dapat diganti melalui `ISubdomainSolver`. Bawaannya `PcgSubdomainSolver` (PCG dengan IC(0)); `BandedCholeskySubdomainSolver` tersedia sebagai alternatif eksak.
  - `SchwarzPressureSolver` mengimplementasikan `IPressureSolver`, sehingga `BlackOilSimulator` dapat menyelesaikan persamaan tekanan IMPES-nya dengan Schwarz-CG dua level.
- **Klaster** (`OilGas.Hpc.Cluster`):
  - Setiap pesan dibingkai dengan panjang 4 byte little-endian, diikuti JSON UTF-8 (`hello`, `job`, `result`, `shutdown`).
  - `ClusterCoordinator` menerima koneksi worker dan membagikan batch `JobSpec`. Distribusinya berbasis tarik: setiap worker menerima pekerjaan sebanyak slot yang masih kosong. Koordinator mengumpulkan `JobResult` dan melaporkan `ClusterProgress`. Jika sebuah worker terputus, pekerjaan yang sedang dijalankannya **dimasukkan kembali ke antrean**, maksimal sebanyak `MaxAttempts`.
  - `ClusterWorker` menjalankan pekerjaan melalui `JobHandlerRegistry` berisi handler bernama. Signaturnya `(JsonElement, CancellationToken) → ValueTask<JsonElement>`, dengan overload untuk handler yang mengembalikan teks JSON atau menulis ke `Utf8JsonWriter`.
  - `LocalCluster` menjalankan N worker loopback di dalam proses, atau N proses `OilGas.Hpc.Worker`.
  - Pekerjaan bawaan: `volumetrics-mc`, `reservoir-sim`, `poisson-subdomain`, dan `echo`.
- **Ansambel** (`OilGas.Hpc.Ensembles`):
  - `DistributedMonteCarlo` menjalankan volumetrik dalam potongan (chunk) dengan seed deterministik, lalu menggabungkan sampel sesuai urutan chunk. Karena itu P90/P50/P10 **identik bit demi bit** dengan `RunLocal` yang memakai partisi sama.
  - `ParameterSweep` menjalankan sweep `ReservoirScenario` di klaster, atau secara lokal sebagai pembanding.
  - `EnsembleHistoryMatcher` mengimplementasikan ES-MDA (Emerick & Reynolds 2013) pada parameter berbatas yang ditransformasi logit. Pada setiap asimilasi, seluruh ansambel dievaluasi paralel di klaster. Hasilnya berupa riwayat misfit rata-rata dan terbaik, ansambel posterior, serta anggota terbaik.
- **Host worker**: `tools/OilGas.Hpc.Worker`. Jalankan `OilGas.Hpc.Worker --coordinator host:port [--slots N] [--name NAMA]` agar sebuah mesin bergabung ke klaster.

## Mulai cepat

```csharp
using OilGas.Hpc.Cluster;
using OilGas.Hpc.DomainDecomposition;
using OilGas.Hpc.Ensembles;
using OilGas.Hpc.Jobs;
using OilGas.Numerics;
using OilGas.Reservoir;

// 1) Two-level additive Schwarz on a heterogeneous 2D pressure problem (16 subdomains, overlap 2)
int n = 128;
var problem = PressureProblem.Create(n, n, 1, 1, 1, 1, PressureProblem.RandomMobility(n * n, sigmaLn: 1.0),
    pLeft: 3000, pRight: 1500, boundary: PressureBoundary.XFaces);
var dd = SchwarzSolver.Create(n, n, 1, subdomains: 16, overlap: 2, new SchwarzOptions(CoarseCorrection: true, Tolerance: 1e-10)).Solve(problem);
Console.WriteLine($"Schwarz: {dd.Iterations} CG iterations, residual {dd.RelativeResidual:E1}");

// 2) A 4-worker loopback cluster: distributed Monte Carlo volumetrics + a reservoir-simulation sweep
await using var cluster = await LocalCluster.StartAsync(workers: 4);
var dist = new VolumetricDistributions(new TriangularDist(800, 1000, 1500), LogNormalDist.FromP90P10(30, 80),
    new NormalDist(0.2, 0.02), new UniformDist(0.2, 0.35), new Constant(1.25), new TriangularDist(0.2, 0.3, 0.45));
var mc = await DistributedMonteCarlo.RunAsync(cluster.Coordinator, dist, chunks: 8, iterationsPerChunk: 5000);
Console.WriteLine($"OOIP P90/P50/P10 = {mc.InPlace.P90 / 1e6:F1}/{mc.InPlace.P50 / 1e6:F1}/{mc.InPlace.P10 / 1e6:F1} MMSTB");

var sweep = ReservoirScenario.Sweep(new ReservoirScenario(Nx: 15, Ny: 15, Nz: 2, EndTimeDays: 1825), [0.5, 1, 2], [600, 1200]);
var progress = new Progress<ClusterProgress>(p => Console.WriteLine($"{p.Completed}/{p.Total} done"));
foreach (var r in await ParameterSweep.RunAsync(cluster.Coordinator, sweep, progress))
    Console.WriteLine($"{r.Name}: Np = {r.CumulativeOilStb / 1e3:F0} MSTB, RF = {r.RecoveryFactor:P1}");

// 3) Ensemble history matching (ES-MDA) on the cluster
double[] times = [90, 180, 365, 545, 730];
ReservoirScenario Build(double[] x) => new(Nx: 8, Ny: 8, Nz: 1, PermMultiplier: x[0], ProducerRateStbPerDay: 1e5,
    ProducerMinBhpPsi: 2000, InjectionRateStbPerDay: 600, EndTimeDays: 730, ReportTimesDays: times);
var observed = Build([1.7]).Run().OilRateStbPerDay;
var hm = await EnsembleHistoryMatcher.RunOnClusterAsync(cluster.Coordinator, Build, SimObservable.FieldOilRate, observed,
    [new HistoryMatchParameter("PermMultiplier", 1.0, 0.2, 5.0)], new EsMdaOptions(EnsembleSize: 20, Assimilations: 4));
Console.WriteLine($"k-mult = {hm.BestParameters[0]:F2}, misfit {hm.InitialMeanMisfit:F1} -> {hm.FinalMeanMisfit:F1}");
```

Untuk memakai mesin lain, jalankan koordinator pada port yang dapat dijangkau:

```csharp
var coordinator = new ClusterCoordinator(port: 5900).Start();
await coordinator.WaitForWorkersAsync(4);
```

Lalu jalankan satu worker di setiap node: `OilGas.Hpc.Worker --coordinator head-node:5900 --slots 8`.

Jenis pekerjaan kustom cukup didaftarkan sebagai handler biasa:

```csharp
var registry = JobHandlerRegistry.CreateDefault()
    .Register("npv", (System.Text.Json.JsonElement p, System.Text.Json.Utf8JsonWriter w, CancellationToken ct) =>
    {
        double rate = p.GetProperty("rate").GetDouble();
        w.WriteStartObject(); w.WriteNumber("npv", rate * 1.23); w.WriteEndObject();
    });
```

## Hasil pengukuran skalabilitas

Berikut sweep 12 pekerjaan `reservoir-sim` (grid 18×18×2, 1500 hari) pada satu workstation 4+ inti dengan build Debug, memakai worker loopback di dalam proses dengan masing-masing 1 slot:

| Worker | Waktu | Percepatan |
|---|---|---|
| 1 | 24,4 dtk | 1,00× |
| 2 | 11,8 dtk | 2,07× |
| 4 | 6,9 dtk | 3,56× |

Pada solver Schwarz, varian dua level menjaga jumlah iterasi CG hampir konstan ketika subdomain ditambah. Pada masalah 48×48 dengan sisi tanpa aliran, menaikkan jumlah subdomain dari 4 ke 16 lalu 64 membutuhkan 16/21/22 iterasi dengan level kasar, dan 22/30/38 iterasi tanpa level kasar.

## API utama

| Tipe | Anggota | Kegunaan |
|---|---|---|
| `PressureProblem` | `Create`, `RandomMobility`, `SolveSingleDomain`, `RelativeResidual` | Sistem VH ∇·(λ∇p) = q |
| `GridPartition` / `SubdomainBox` | `Subdomains`, `Owner`, `Colors`, `ExtendedCells`, `Factor` | Partisi kotak overlapping |
| `SchwarzSolver` / `SchwarzOptions` / `SchwarzResult` | `Create`, `Solve`, `Setup`, `ApplyAdditive` | Schwarz aditif/multiplikatif satu dan dua level |
| `ISubdomainSolver` | `PcgSubdomainSolver`, `BandedCholeskySubdomainSolver` | Solver lokal yang dapat diganti |
| `SchwarzPressureSolver` | `IPressureSolver.Solve` | Schwarz untuk `BlackOilSimulator` |
| `ClusterCoordinator` | `Start`, `WaitForWorkersAsync`, `RunAsync`, `SubmitAsync`, `Workers`, `WorkerJoined`, `WorkerLost` | Distribusi pekerjaan dengan retry |
| `ClusterWorker` | `RunAsync`, `Abort`, `ParseAddress` | Eksekusi pekerjaan |
| `JobHandlerRegistry` / `BuiltInJobs` | `Register`, `CreateDefault`, `VolumetricsPayload`, `ScenarioPayload`, `PoissonPayload` | Handler bernama |
| `LocalCluster` | `StartAsync`, `StartProcessesAsync`, `AddWorker`, `KillWorker` | Klaster loopback |
| `ReservoirScenario` / `ReservoirScenarioResult` | `Run`, `BuildSimulator`, `Sweep`, `Series`, JSON | Waterflood berparameter |
| `DistributedMonteCarlo`, `ParameterSweep`, `ClusterMap` | `RunAsync`, `RunLocal`, `Merge` | Ansambel terdistribusi |
| `EnsembleHistoryMatcher` | `RunEsMdaAsync`, `RunOnClusterAsync` (`EnsembleEvaluators.Local/Cluster`) | History matching ES-MDA |

## Referensi

- Smith, Bjørstad & Gropp, *Domain Decomposition* (1996); Toselli & Widlund, *Domain Decomposition Methods — Algorithms and Theory* (2005).
- Nicolaides, SIAM J. Numer. Anal. 24 (1987); Mandel, *Balancing domain decomposition* (1993).
- Emerick & Reynolds, *Ensemble smoother with multiple data assimilation*, Computers & Geosciences 55 (2013).

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
