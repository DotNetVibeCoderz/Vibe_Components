# OilGas.Autonomy

## Overview

`OilGas.Autonomy` puts AI agents in charge of the digital twin, with a safety system around them. Every set-point an agent wants to change goes through an `ActionGuard`. The guard checks the change against a `SafetyEnvelope`: hard limits, rate limits, interlocks, alarm lockout, manual overrides and a global permissive. It then clamps or rejects the change and writes the outcome to an audit log. The default is fail-safe: a tag without a constraint, or data that is missing, bad or stale, is rejected.

On top of that guard the module provides:

- **`OilfieldControlEnv`**: a reinforcement-learning environment over `DemoOilfield`. Actions are choke and ESP-frequency moves. The reward is economic, minus penalties.
- **`RlSetpointPolicy`**: a DQN agent (double + dueling) built on [RLNet](https://github.com/DotNetVibeCoderz/Vibe_Library/tree/main/RLNet).
- **`SetpointOptimizer` / `OptimizerPolicy`**: a classic optimiser using Nelder-Mead from `OilGas.Numerics`.
- **`OperationsAgent`**: an LLM agent that uses live-twin tools and three autonomy modes.
- **`AutonomousController`**: a supervisory loop. It reacts to ESP faults and runs a policy every N scan cycles.

## Features

- **Safety envelope.** `SafetyConstraint` sets min/max, max change per action, minimum write interval, allowed directions (for example, *stop-only* for `RUN`) and a safe direction. An `Interlock` blocks a move in one direction while a monitored tag is above or below a limit; unreadable data trips it. Alarm lockout blocks writes to an asset while it has a condition-active alarm at High priority or above. Moves in the safe direction can still be allowed during lockout (`AllowSafeDirectionUnderAlarm`). The envelope also supports manual override per asset or tag, the `Permissive` flag, and process limits checked by `FindViolations`.
- **`SafetyEnvelope.ForDemoOilfield(n)`** builds the envelope for the demo field:
  - Limits: choke 20–100 % (±10 % per action); ESP frequency 40–62 Hz (±1.5 Hz); `RUN` is stop-only.
  - Interlocks: frequency increases and choke opening are blocked when any of these holds: current > 69 A, motor temperature > 235 °F, vibration > 4.0 mm/s, or intake pressure < 500 psi.
  - Process limits: current 78 A, motor temperature 280 °F, intake pressure 250 psi, WHP 1500 psi.
  - Alarm lockout is on. Lowering frequency or stopping a pump is still allowed during lockout.
- **`ActionGuard`** has three ways to evaluate a change:
  - `Check` validates strictly.
  - `Clamp` clamps the value into the limits and applies the rate limit.
  - `Apply` evaluates the change, writes it, and records it.

  `Preview` evaluates without recording. `ActionAuditLog` stores the proposed value, the applied value, the verdict, whether it was written, and the reasons. `TwinActuator` is the only path autonomy code uses to write to a `DemoOilfield`.
- **`OilfieldControlEnv`** has two modes:
  - Owned mode creates a fresh, seeded, settled field at every reset.
  - Attached mode wraps a live field.

  The observation has 10 features per well (choke and frequency set-points, WHP, QO, QW, ESP current, temperature, vibration, intake pressure, run status) plus episode progress. Actions: hold, or one choke/frequency step on one well (1 + 4·N actions). The reward is (oil revenue − energy − water handling − reference) / normaliser, minus penalties for guard interventions, envelope violations, alarms and trips. `OilfieldRlEnvironment` adapts it to RLNet `IDiscreteEnvironment`.
- **`RlSetpointPolicy`** wraps RLNet `DqnAgent`. Use `Train` (RLNet `Trainer`) to train it, `Save`/`Load` to persist it as an RLNet checkpoint, and act greedily at run time.
- **`SetpointOptimizer`** runs Nelder-Mead on each well's choke and frequency. Each candidate is scored by a short-horizon, noise-free simulation, with quadratic penalties beyond the interlocks. The wells share a separator held at constant pressure, so the problem splits into one small problem per well, solved in parallel. `OptimizerPolicy` follows the plan using the same guarded moves as the RL agent.
- **`PolicyBenchmark`** runs policies on the same seeded episodes. It reports return, oil rate, net USD/day, violations, rejections, clamps and alarm steps.
- **`OperationsAgent`** is an `OilGasCopilot` with these tools: `get_kpis`, `get_well_status`, `list_alarms`, `propose_setpoint`, `apply_setpoint` and `create_work_order`. What `apply_setpoint` does depends on `AutonomyMode`:
  - `Advisory`: never writes.
  - `SupervisedAutonomous`: writes only if `ApprovalCallback` approves; with no callback, nothing is written.
  - `Autonomous`: writes whatever the guard allows.

  Every tool call is recorded in `DecisionLog`.
- **`AutonomousController`** runs every N scan cycles. It can be stepped with `StepAsync`/`RunAsync` or run live with `Start`. Each decision does this:
  1. ESP protection: lower frequency when temperature, vibration or current rises; stop the pump at the trip temperature; raise predictive or emergency work orders, without duplicates.
  2. Run the policy on healthy wells. Increases on degraded wells are suppressed.

  Every write goes through the guard.

## Benchmark (Gallery numbers)

Four wells, episodes of 64 × 10 min, the same 3 seeded episodes for every policy, and the default reward (70 USD/bbl, 0.08 USD/kWh, 1.5 USD/bbl water):

| Policy | Mean return | Mean oil (bbl/d) | Final oil (bbl/d) | Net (kUSD/d) | Envelope violations |
|---|---:|---:|---:|---:|---:|
| Baseline (fixed set-points) | −0.02 | 3 169 | 3 168 | 217.1 | 0 |
| Random | 4.93 | 3 287 | 3 420 | 225.3 | 0 |
| Nelder-Mead optimiser | 52.73 | 4 372 | 4 982 | 299.6 | 0 |
| RL (RLNet DQN, 30 k steps) | **52.91** | **4 424** | 4 931 | **303.2** | 0 |

Compared with the baseline, RL raises the mean oil rate by **+39.6 %** (+1 255 bbl/d) and the net value by **+86 kUSD/d**. The optimiser raises the mean oil rate by +38.0 %. Both final rates are about +56 % above the baseline. RL had 57 proposals rejected and 9 clamped by the guard, each of them penalised. Training took 30 000 steps (468 episodes, about 3 min in Debug) using RLNet `Trainer`.

The optimiser's plan opens every choke fully (100 %) and runs each pump at 58 Hz. At that point the motor current reaches the 69 A raise interlock. The process never crossed an envelope limit and no alarm was raised, for any policy.

## Quick start

```csharp
using OilGas.AI.Llm;
using OilGas.Autonomy;
using OilGas.Autonomy.Agents;
using OilGas.Autonomy.Environment;
using OilGas.Autonomy.Safety;
using OilGas.DigitalTwin;

// 1) Train an RL policy on the twin and compare it with the baseline and the optimiser
var options = new OilfieldControlEnvOptions { EpisodeSteps = 64 };
var rl = RlSetpointPolicy.Create(wellCount: 4);
using (var env = new OilfieldControlEnv(options with { Seed = 11 }))
    Console.WriteLine(rl.Train(env, steps: 30_000));
rl.Save("choke-esp.rlnet");
foreach (var e in PolicyBenchmark.Compare([new FixedSetpointPolicy(), new OptimizerPolicy(), rl], options))
    Console.WriteLine(e);

// 2) Run it autonomously on a field with an ESP going bad
await using var field = DemoOilfield.Create(new DemoOilfieldOptions { RandomUpsets = false });
await field.StepAsync(TimeSpan.FromSeconds(1));
var envelope = SafetyEnvelope.ForDemoOilfield(4);
await using var controller = new AutonomousController(field, rl, envelope, new AutonomousControllerOptions { ScanCyclesPerDecision = 3 });
field.InjectFault(DemoScenario.EspDegradation, target: 0, severity: 2);
await controller.RunAsync(TimeSpan.FromHours(12), TimeSpan.FromMinutes(5));
foreach (var ev in controller.Events.TakeLast(5)) Console.WriteLine($"{ev.Timestamp:HH:mm} {ev.Kind} {ev.Message}");
foreach (var a in controller.Guard.Audit.Entries.TakeLast(3)) Console.WriteLine(a);

// 3) Guard any action yourself
var guard = new ActionGuard(envelope);
var view = TagDatabaseProcessView.For(field);
GuardDecision d = guard.Clamp(new ProposedAction("WELL-02.ESP.FREQ_SP", 70, "operator-tool"), view);
Console.WriteLine(d); // Clamped / rate-limited, or Rejected by an interlock

// 4) LLM operations agent (OILGAS_LLM_* environment variables)
using var chat = new OpenAiChatClient(LlmOptions.FromEnvironment());
var agent = new OperationsAgent(field, chat, envelope, AutonomyMode.SupervisedAutonomous)
{
    ApprovalCallback = req => { Console.WriteLine($"Approve {req.Preview}? (auto-yes in demo)"); return true; },
};
Console.WriteLine(await agent.AskAsync("WELL-01 looks hot. Check it, act within limits and raise a work order if needed."));
foreach (var rec in agent.DecisionLog) Console.WriteLine($"{rec.Tool} applied={rec.Applied} {rec.Result}");
```

## Safety notes

- The guard is the only write path. Policies, the LLM and the controller all go through it. Starting a pump, writing to a tag with no constraint, and writing with stale data are never automated.
- The RL policy learns *within* the envelope. Guard interventions are penalised in the reward, so the agent learns to approach the interlocks without hitting them. Even an untrained or adversarial policy cannot break a limit (see `ControllerTests`).
- `AllowSafeDirectionUnderAlarm` is off in a bare `SafetyEnvelope` (strict lockout) and on in the demo preset. In the demo preset, lowering ESP frequency or stopping a pump under a High alarm is what an operator would do.

## References

- ISA-18.2 / IEC 62682, *Management of Alarm Systems for the Process Industries*
- IEC 61511, *Functional safety: Safety instrumented systems for the process industry sector*
- Mnih, V. et al. (2015), *Human-level control through deep reinforcement learning*, Nature 518; van Hasselt, H. et al. (2016), *Deep RL with Double Q-learning*; Wang, Z. et al. (2016), *Dueling Network Architectures*
- Nelder, J.A., Mead, R. (1965), *A Simplex Method for Function Minimization*, The Computer Journal 7
- Takacs, G. (2018), *Electrical Submersible Pumps Manual*, 2nd ed., Gulf Professional Publishing

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
