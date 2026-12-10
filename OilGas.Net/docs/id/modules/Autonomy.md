# OilGas.Autonomy

## Ikhtisar

`OilGas.Autonomy` menyerahkan kendali digital twin kepada agen AI, dengan sistem keselamatan di sekelilingnya. Setiap set-point yang ingin diubah agen harus melewati `ActionGuard`. Guard memeriksa perubahan itu terhadap `SafetyEnvelope`: batas keras, batas laju perubahan, interlock, alarm lockout, manual override, dan permissive global. Guard lalu men-clamp atau menolak perubahan dan mencatat hasilnya di log audit. Bawaannya fail-safe: tag tanpa constraint, atau data yang hilang, buruk, atau basi, akan ditolak.

Di atas guard tersebut, modul ini menyediakan:

- **`OilfieldControlEnv`**: environment reinforcement learning di atas `DemoOilfield`. Aksinya berupa langkah choke dan frekuensi ESP. Reward-nya bersifat ekonomi, dikurangi penalti.
- **`RlSetpointPolicy`**: agen DQN (double + dueling) berbasis [RLNet](https://github.com/DotNetVibeCoderz/Vibe_Library/tree/main/RLNet).
- **`SetpointOptimizer` / `OptimizerPolicy`**: optimiser klasik dengan Nelder-Mead dari `OilGas.Numerics`.
- **`OperationsAgent`**: agen LLM yang memakai tool twin live dan tiga mode otonomi.
- **`AutonomousController`**: loop supervisi. Ia bereaksi terhadap gangguan ESP dan menjalankan policy setiap N siklus scan.

## Fitur

- **Safety envelope.** `SafetyConstraint` mengatur min/maks, perubahan maksimum per aksi, interval tulis minimum, arah yang diizinkan (misalnya *hanya stop* untuk `RUN`) dan arah aman. `Interlock` memblokir gerakan ke satu arah selama tag yang dipantau berada di atas/bawah suatu batas; data yang tak terbaca juga memicu interlock. Alarm lockout memblokir penulisan ke aset selama aset itu punya alarm aktif berprioritas High atau lebih tinggi. Gerakan ke arah aman tetap bisa diizinkan selama lockout (`AllowSafeDirectionUnderAlarm`). Envelope juga mendukung manual override per aset atau tag, flag `Permissive`, dan batas proses yang diperiksa `FindViolations`.
- **`SafetyEnvelope.ForDemoOilfield(n)`** membangun envelope untuk lapangan demo:
  - Batas: choke 20–100 % (±10 % per aksi); frekuensi ESP 40–62 Hz (±1,5 Hz); `RUN` hanya boleh stop.
  - Interlock: menaikkan frekuensi dan membuka choke diblokir bila salah satu terpenuhi: arus > 69 A, suhu motor > 235 °F, vibrasi > 4,0 mm/s, atau tekanan intake < 500 psi.
  - Batas proses: arus 78 A, suhu motor 280 °F, tekanan intake 250 psi, WHP 1500 psi.
  - Alarm lockout aktif. Menurunkan frekuensi atau mematikan pompa tetap diizinkan selama lockout.
- **`ActionGuard`** punya tiga cara mengevaluasi perubahan:
  - `Check` memvalidasi secara ketat.
  - `Clamp` men-clamp nilai ke dalam batas dan menerapkan batas laju.
  - `Apply` mengevaluasi perubahan, menuliskannya, dan mencatatnya.

  `Preview` mengevaluasi tanpa mencatat. `ActionAuditLog` menyimpan nilai usulan, nilai yang diterapkan, verdict, apakah ditulis, dan alasannya. `TwinActuator` adalah satu-satunya jalur yang dipakai kode autonomy untuk menulis ke `DemoOilfield`.
- **`OilfieldControlEnv`** punya dua mode:
  - Mode owned membuat lapangan baru (ber-seed dan sudah stabil) di setiap reset.
  - Mode attached membungkus lapangan live.

  Observasinya berisi 10 fitur per sumur (set-point choke dan frekuensi, WHP, QO, QW, arus ESP, suhu, vibrasi, tekanan intake, status run) ditambah progres episode. Aksi: tahan, atau satu langkah choke/frekuensi pada satu sumur (1 + 4·N aksi). Reward-nya adalah (pendapatan minyak − energi − penanganan air − referensi) / normaliser, dikurangi penalti untuk intervensi guard, pelanggaran envelope, alarm, dan trip. `OilfieldRlEnvironment` mengadaptasinya ke `IDiscreteEnvironment` RLNet.
- **`RlSetpointPolicy`** membungkus `DqnAgent` RLNet. Gunakan `Train` (`Trainer` RLNet) untuk melatihnya, `Save`/`Load` untuk menyimpannya sebagai checkpoint RLNet, dan aksi greedy saat runtime.
- **`SetpointOptimizer`** menjalankan Nelder-Mead pada choke dan frekuensi tiap sumur. Setiap kandidat dinilai dengan simulasi bebas-noise berhorizon pendek, dengan penalti kuadratik di luar batas interlock. Semua sumur berbagi separator bertekanan konstan, sehingga masalahnya terpecah menjadi satu masalah kecil per sumur yang diselesaikan paralel. `OptimizerPolicy` mengikuti rencana itu dengan langkah ber-guard yang sama seperti agen RL.
- **`PolicyBenchmark`** menjalankan policy pada episode ber-seed yang sama. Ia melaporkan return, laju minyak, USD/hari bersih, pelanggaran, penolakan, clamp, dan langkah beralarm.
- **`OperationsAgent`** adalah `OilGasCopilot` dengan tool berikut: `get_kpis`, `get_well_status`, `list_alarms`, `propose_setpoint`, `apply_setpoint` dan `create_work_order`. Perilaku `apply_setpoint` bergantung pada `AutonomyMode`:
  - `Advisory`: tidak pernah menulis.
  - `SupervisedAutonomous`: menulis hanya jika `ApprovalCallback` menyetujui; tanpa callback, tidak ada yang ditulis.
  - `Autonomous`: menulis apa pun yang diizinkan guard.

  Setiap panggilan tool dicatat di `DecisionLog`.
- **`AutonomousController`** berjalan setiap N siklus scan. Ia bisa dijalankan bertahap dengan `StepAsync`/`RunAsync` atau secara live dengan `Start`. Setiap keputusan melakukan ini:
  1. Proteksi ESP: menurunkan frekuensi bila suhu, vibrasi, atau arus naik; mematikan pompa pada suhu trip; membuat work order prediktif atau darurat, tanpa duplikat.
  2. Menjalankan policy pada sumur yang sehat. Kenaikan pada sumur yang terdegradasi diredam.

  Setiap penulisan melewati guard.

## Benchmark (angka Gallery)

Empat sumur, episode 64 × 10 menit, 3 episode ber-seed yang sama untuk setiap policy, dan reward bawaan (70 USD/bbl, 0,08 USD/kWh, air 1,5 USD/bbl):

| Policy | Return rata-rata | Minyak rata-rata (bbl/d) | Minyak akhir (bbl/d) | Bersih (kUSD/d) | Pelanggaran envelope |
|---|---:|---:|---:|---:|---:|
| Baseline (set-point tetap) | −0,02 | 3 169 | 3 168 | 217,1 | 0 |
| Acak | 4,93 | 3 287 | 3 420 | 225,3 | 0 |
| Optimiser Nelder-Mead | 52,73 | 4 372 | 4 982 | 299,6 | 0 |
| RL (RLNet DQN, 30 rb langkah) | **52,91** | **4 424** | 4 931 | **303,2** | 0 |

Dibanding baseline, RL menaikkan laju minyak rata-rata sebesar **+39,6 %** (+1 255 bbl/d) dan nilai bersih sebesar **+86 kUSD/hari**. Optimiser menaikkan laju minyak rata-rata sebesar +38,0 %. Laju akhir keduanya sekitar +56 % di atas baseline. Guard menolak 57 usulan RL dan men-clamp 9, masing-masing terkena penalti. Pelatihan memakan 30 000 langkah (468 episode, sekitar 3 menit pada Debug) dengan `Trainer` RLNet.

Rencana optimiser membuka penuh semua choke (100 %) dan menjalankan setiap pompa pada 58 Hz. Pada titik itu arus motor mencapai interlock kenaikan 69 A. Untuk semua policy, proses tidak pernah melewati batas envelope dan tidak ada alarm yang muncul.

## Mulai cepat

```csharp
using OilGas.AI.Llm;
using OilGas.Autonomy;
using OilGas.Autonomy.Agents;
using OilGas.Autonomy.Environment;
using OilGas.Autonomy.Safety;
using OilGas.DigitalTwin;

// 1) Latih policy RL pada twin dan bandingkan dengan baseline dan optimiser
var options = new OilfieldControlEnvOptions { EpisodeSteps = 64 };
var rl = RlSetpointPolicy.Create(wellCount: 4);
using (var env = new OilfieldControlEnv(options with { Seed = 11 }))
    Console.WriteLine(rl.Train(env, steps: 30_000));
rl.Save("choke-esp.rlnet");
foreach (var e in PolicyBenchmark.Compare([new FixedSetpointPolicy(), new OptimizerPolicy(), rl], options))
    Console.WriteLine(e);

// 2) Jalankan secara otonom pada lapangan dengan ESP yang memburuk
await using var field = DemoOilfield.Create(new DemoOilfieldOptions { RandomUpsets = false });
await field.StepAsync(TimeSpan.FromSeconds(1));
var envelope = SafetyEnvelope.ForDemoOilfield(4);
await using var controller = new AutonomousController(field, rl, envelope, new AutonomousControllerOptions { ScanCyclesPerDecision = 3 });
field.InjectFault(DemoScenario.EspDegradation, target: 0, severity: 2);
await controller.RunAsync(TimeSpan.FromHours(12), TimeSpan.FromMinutes(5));
foreach (var ev in controller.Events.TakeLast(5)) Console.WriteLine($"{ev.Timestamp:HH:mm} {ev.Kind} {ev.Message}");
foreach (var a in controller.Guard.Audit.Entries.TakeLast(3)) Console.WriteLine(a);

// 3) Guard aksi apa pun secara langsung
var guard = new ActionGuard(envelope);
var view = TagDatabaseProcessView.For(field);
GuardDecision d = guard.Clamp(new ProposedAction("WELL-02.ESP.FREQ_SP", 70, "operator-tool"), view);
Console.WriteLine(d); // Clamped / dibatasi laju, atau Rejected oleh interlock

// 4) Agen operasi LLM (variabel lingkungan OILGAS_LLM_*)
using var chat = new OpenAiChatClient(LlmOptions.FromEnvironment());
var agent = new OperationsAgent(field, chat, envelope, AutonomyMode.SupervisedAutonomous)
{
    ApprovalCallback = req => { Console.WriteLine($"Setujui {req.Preview}? (otomatis ya di demo)"); return true; },
};
Console.WriteLine(await agent.AskAsync("WELL-01 tampak panas. Periksa, bertindak dalam batas, dan buat work order bila perlu."));
foreach (var rec in agent.DecisionLog) Console.WriteLine($"{rec.Tool} applied={rec.Applied} {rec.Result}");
```

## Catatan keselamatan

- Guard adalah satu-satunya jalur tulis. Policy, LLM, dan controller semuanya melewatinya. Menyalakan pompa, menulis ke tag tanpa constraint, dan menulis dengan data basi tidak pernah diotomasi.
- Policy RL belajar *di dalam* envelope. Intervensi guard dikenai penalti pada reward, sehingga agen belajar mendekati interlock tanpa menabraknya. Bahkan policy yang belum dilatih atau yang sengaja agresif pun tidak bisa melanggar batas (lihat `ControllerTests`).
- `AllowSafeDirectionUnderAlarm` mati pada `SafetyEnvelope` polos (lockout ketat) dan hidup pada preset demo. Pada preset demo, menurunkan frekuensi ESP atau mematikan pompa saat alarm High adalah tindakan yang akan diambil operator.

## Referensi

- ISA-18.2 / IEC 62682, *Management of Alarm Systems for the Process Industries*
- IEC 61511, *Functional safety: Safety instrumented systems for the process industry sector*
- Mnih, V. dkk. (2015), *Human-level control through deep reinforcement learning*, Nature 518; van Hasselt, H. dkk. (2016), *Deep RL with Double Q-learning*; Wang, Z. dkk. (2016), *Dueling Network Architectures*
- Nelder, J.A., Mead, R. (1965), *A Simplex Method for Function Minimization*, The Computer Journal 7
- Takacs, G. (2018), *Electrical Submersible Pumps Manual*, edisi ke-2, Gulf Professional Publishing

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
