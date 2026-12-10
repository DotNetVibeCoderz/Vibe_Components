using System.Buffers;
using System.Text;
using System.Text.Json;
using OilGas.AI.Llm;
using OilGas.AssetManagement;
using OilGas.Autonomy.Safety;
using OilGas.DigitalTwin;
using OilGas.SCADA;

namespace OilGas.Autonomy.Agents;

/// <summary>How much authority the operations agent has over set-points.</summary>
public enum AutonomyMode : byte
{
    /// <summary>Recommendations only: <c>apply_setpoint</c> never writes.</summary>
    Advisory,
    /// <summary>Writes within the envelope only after the approval callback approves (no callback = never).</summary>
    SupervisedAutonomous,
    /// <summary>Writes anything the guard allows (clamped into the envelope).</summary>
    Autonomous,
}

/// <summary>A set-point change awaiting human approval (supervised mode).</summary>
/// <param name="Action">Proposed action.</param>
/// <param name="Preview">Guard preview (what would be written).</param>
public sealed record ApprovalRequest(ProposedAction Action, GuardDecision Preview);

/// <summary>One entry of the operations agent's decision log.</summary>
/// <param name="Timestamp">Process time.</param>
/// <param name="Tool">Tool name.</param>
/// <param name="Arguments">Arguments JSON as sent by the model.</param>
/// <param name="Result">Result JSON returned to the model.</param>
/// <param name="Mode">Autonomy mode at the time.</param>
/// <param name="Applied">True if a set-point was written.</param>
/// <param name="Tag">Set-point tag, if any.</param>
/// <param name="Value">Written value, if any.</param>
public sealed record DecisionRecord(DateTime Timestamp, string Tool, string Arguments, string Result, AutonomyMode Mode, bool Applied, string? Tag = null, double? Value = null);

/// <summary>
/// LLM operations agent: an <see cref="OilGasCopilot"/> bound to the live twin with tools <c>get_kpis</c>,
/// <c>get_well_status</c>, <c>list_alarms</c>, <c>propose_setpoint</c>, <c>apply_setpoint</c> and <c>create_work_order</c>.
/// Every set-point goes through the <see cref="ActionGuard"/>, and <see cref="Mode"/> decides whether it may be written.
/// Every tool call is recorded in <see cref="DecisionLog"/>.
/// </summary>
public sealed class OperationsAgent
{
    /// <summary>System prompt of the operations agent.</summary>
    public const string SystemPrompt =
        "You are the OilGas.Net operations agent for a live ESP-lifted oilfield digital twin. Use the tools to read KPIs, well " +
        "status and alarms before recommending anything. Set-point changes (WELL-xx.CHOKE_SP in %, WELL-xx.ESP.FREQ_SP in Hz, " +
        "WELL-xx.RUN 0 to stop) must go through propose_setpoint or apply_setpoint; a safety envelope may clamp or reject them " +
        "and you must report the guard's verdict honestly. Never claim a change was applied unless the tool says applied=true. " +
        "Raise a work order for equipment showing degradation. Be concise and quantitative.";

    private readonly List<DecisionRecord> _log = [];

    /// <summary>Create an agent.</summary>
    /// <param name="field">Live (or stepped) demo oilfield.</param>
    /// <param name="client">OpenAI-compatible chat client.</param>
    /// <param name="envelope">Safety envelope (default <see cref="SafetyEnvelope.ForDemoOilfield"/>).</param>
    /// <param name="mode">Initial autonomy mode (default advisory).</param>
    /// <param name="baseTools">Optional registry to extend (e.g. <see cref="CopilotTools.CreateDefault"/>).</param>
    public OperationsAgent(DemoOilfield field, OpenAiChatClient client, SafetyEnvelope? envelope = null, AutonomyMode mode = AutonomyMode.Advisory, ToolRegistry? baseTools = null)
    {
        Field = field ?? throw new ArgumentNullException(nameof(field));
        ArgumentNullException.ThrowIfNull(client);
        Mode = mode;
        Guard = new ActionGuard(envelope ?? SafetyEnvelope.ForDemoOilfield(field.Driver.WellCount));
        Actuator = new TwinActuator(field, Guard);
        Tools = baseTools ?? new ToolRegistry();
        RegisterTools(Tools);
        Copilot = new OilGasCopilot(client, Tools, SystemPrompt);
    }

    /// <summary>The oilfield.</summary>
    public DemoOilfield Field { get; }
    /// <summary>Authority level.</summary>
    public AutonomyMode Mode { get; set; }
    /// <summary>Approval callback for <see cref="AutonomyMode.SupervisedAutonomous"/> (null = every request is denied).</summary>
    public Func<ApprovalRequest, bool>? ApprovalCallback { get; set; }
    /// <summary>Guard (and audit log).</summary>
    public ActionGuard Guard { get; }
    /// <summary>Actuator bound to the field.</summary>
    public TwinActuator Actuator { get; }
    /// <summary>Tool registry (live tools plus any base tools).</summary>
    public ToolRegistry Tools { get; }
    /// <summary>Underlying copilot.</summary>
    public OilGasCopilot Copilot { get; }
    /// <summary>Decision log.</summary>
    public IReadOnlyList<DecisionRecord> DecisionLog { get { lock (_log) return [.. _log]; } }

    /// <summary>Ask the agent; tool calls are executed against the live twin.</summary>
    public Task<string> AskAsync(string question, CancellationToken ct = default) => Copilot.AskAsync(question, ct);

    /// <summary>Invoke a tool directly (same path as the model; recorded in the decision log).</summary>
    public string InvokeTool(string name, string argumentsJson) => Tools.Invoke(name, argumentsJson);

    private void Log(string tool, JsonElement args, string result, bool applied = false, string? tag = null, double? value = null)
    {
        lock (_log) _log.Add(new DecisionRecord(Field.SimulationTime, tool, args.ValueKind == JsonValueKind.Undefined ? "{}" : args.GetRawText(), result, Mode, applied, tag, value));
    }

    private static string Json(Action<Utf8JsonWriter> write)
    {
        var buf = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buf)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static void Num(Utf8JsonWriter w, string name, double v)
    {
        if (double.IsFinite(v)) w.WriteNumber(name, Math.Round(v, 3)); else w.WriteNull(name);
    }

    private static string Str(JsonElement a, string name, string? fallback = null) =>
        a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback ?? throw new ArgumentException($"Missing string argument '{name}'.");

    private string ResolveWell(JsonElement a)
    {
        if (a.TryGetProperty("well", out var v))
        {
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n)) return OilGas.SCADA.Simulation.SimulatedOilfieldDriver.WellName(n - 1);
            if (v.ValueKind == JsonValueKind.String) return v.GetString()!.Trim().ToUpperInvariant();
        }
        throw new ArgumentException("Missing argument 'well' (e.g. \"WELL-01\").");
    }

    private void RegisterTools(ToolRegistry r)
    {
        r.Register("get_kpis", "Current field KPIs of the digital twin (oil/gas rate, efficiency, water cut, energy intensity, ...).",
            """{"type":"object","properties":{}}""", a =>
            {
                var k = Field.Twin.EvaluateKpis();
                var res = Json(w =>
                {
                    w.WriteString("time", Field.SimulationTime.ToString("u"));
                    w.WriteStartObject("kpis");
                    foreach (var kv in k) Num(w, kv.Key, kv.Value);
                    w.WriteEndObject();
                    w.WriteNumber("active_alarms", Field.Alarms.ActiveAlarms.Count);
                });
                Log("get_kpis", a, res);
                return res;
            });

        r.Register("get_well_status", "Live status of one ESP well: set-points, rates, wellhead pressure and ESP condition.",
            """{"type":"object","properties":{"well":{"type":"string","description":"Well id, e.g. WELL-01"}},"required":["well"]}""", a =>
            {
                var well = ResolveWell(a);
                if (!Field.Tags.Contains(well + ".QO")) throw new ArgumentException($"Unknown well '{well}'.");
                var res = Json(w =>
                {
                    w.WriteString("well", well);
                    foreach (var s in new[] { "CHOKE_SP", "CHOKE", "ESP.FREQ_SP", "ESP.FREQ", "WHP", "WHT", "QO", "QW", "QG", "ESP.AMPS", "ESP.TEMP", "ESP.VIB", "ESP.PIP", "RUN" })
                        Num(w, s, Actuator.Read($"{well}.{s}"));
                    w.WriteBoolean("manual_override", Guard.Envelope.OverrideReason(well + ".CHOKE_SP") is not null);
                });
                Log("get_well_status", a, res);
                return res;
            });

        r.Register("list_alarms", "Active alarms (condition active), optionally filtered by minimum priority (Low, Medium, High, Critical).",
            """{"type":"object","properties":{"min_priority":{"type":"string","enum":["Low","Medium","High","Critical"]}}}""", a =>
            {
                var min = Enum.TryParse<AlarmPriority>(Str(a, "min_priority", "Low"), true, out var p) ? p : AlarmPriority.Low;
                var res = Json(w =>
                {
                    w.WriteStartArray("alarms");
                    foreach (var al in Actuator.View.ActiveAlarms)
                    {
                        if (al.Priority < min) continue;
                        w.WriteStartObject();
                        w.WriteString("tag", al.Tag);
                        w.WriteString("priority", al.Priority.ToString());
                        w.WriteString("message", al.Message);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                });
                Log("list_alarms", a, res);
                return res;
            });

        const string setpointSchema = """{"type":"object","properties":{"tag":{"type":"string","description":"Set-point tag, e.g. WELL-01.ESP.FREQ_SP"},"value":{"type":"number","description":"Requested absolute value"},"reason":{"type":"string"}},"required":["tag","value","reason"]}""";

        r.Register("propose_setpoint", "Preview a set-point change against the safety envelope. Never writes.", setpointSchema, a =>
        {
            var act = new ProposedAction(Str(a, "tag"), a.GetProperty("value").GetDouble(), "operations-agent:propose", Str(a, "reason", ""));
            var d = Guard.Clamp(act, Actuator.View);
            var res = Json(w => WriteDecision(w, d, applied: false, status: "proposal"));
            Log("propose_setpoint", a, res, false, act.Tag);
            return res;
        });

        r.Register("apply_setpoint", "Apply a set-point change through the safety guard. Depending on the autonomy mode it is only recorded (advisory), needs operator approval (supervised) or is written (autonomous).",
            setpointSchema, a =>
            {
                var act = new ProposedAction(Str(a, "tag"), a.GetProperty("value").GetDouble(), "operations-agent:" + Mode, Str(a, "reason", ""));
                GuardDecision d;
                bool applied = false;
                string status;
                switch (Mode)
                {
                    case AutonomyMode.Advisory:
                        d = Guard.Clamp(act, Actuator.View);
                        status = "advisory mode: recommendation recorded, not applied";
                        break;
                    case AutonomyMode.SupervisedAutonomous:
                        d = Actuator.Preview(act);
                        if (!d.Allowed) { d = Guard.Clamp(act, Actuator.View); status = "rejected by safety guard"; break; }
                        bool ok;
                        try { ok = ApprovalCallback?.Invoke(new ApprovalRequest(act, d)) ?? false; }
                        catch (Exception) { ok = false; }
                        if (!ok) { status = ApprovalCallback is null ? "awaiting approval: no approver configured, not applied" : "operator denied approval, not applied"; Guard.Clamp(act, Actuator.View); break; }
                        d = Actuator.Apply(act);
                        applied = d.ChangesValue && d.Allowed;
                        status = applied ? "approved and applied" : d.Allowed ? "approved; no change needed" : "rejected by safety guard";
                        break;
                    default:
                        d = Actuator.Apply(act);
                        applied = d.ChangesValue && d.Allowed;
                        status = applied ? "applied" : d.Allowed ? "no change needed" : "rejected by safety guard";
                        break;
                }
                var res = Json(w => WriteDecision(w, d, applied, status));
                Log("apply_setpoint", a, res, applied, act.Tag, applied ? d.Value : null);
                return res;
            });

        r.Register("create_work_order", "Create a maintenance work order for an asset (e.g. ESP-01 for WELL-01's pump, COMP-01, SEP-01).",
            """{"type":"object","properties":{"asset_id":{"type":"string"},"title":{"type":"string"},"priority":{"type":"string","enum":["Low","Medium","High","Emergency"]},"type":{"type":"string","enum":["Corrective","Preventive","Predictive","Inspection","Emergency"]},"description":{"type":"string"}},"required":["asset_id","title"]}""",
            a =>
            {
                var prio = Enum.TryParse<WorkOrderPriority>(Str(a, "priority", "Medium"), true, out var p) ? p : WorkOrderPriority.Medium;
                var type = Enum.TryParse<WorkOrderType>(Str(a, "type", "Predictive"), true, out var t) ? t : WorkOrderType.Predictive;
                var wo = Field.WorkOrders.Create(Str(a, "asset_id"), Str(a, "title"), type, prio, createdAt: Field.SimulationTime,
                    description: Str(a, "description", "Raised by the OilGas.Autonomy operations agent."), source: "OPS-AGENT");
                var res = Json(w =>
                {
                    w.WriteString("work_order_id", wo.Id);
                    w.WriteString("asset_id", wo.AssetId);
                    w.WriteString("priority", wo.Priority.ToString());
                    w.WriteString("status", wo.Status.ToString());
                });
                Log("create_work_order", a, res);
                return res;
            });
    }

    private void WriteDecision(Utf8JsonWriter w, GuardDecision d, bool applied, string status)
    {
        w.WriteString("tag", d.Proposed.Tag);
        w.WriteString("mode", Mode.ToString());
        Num(w, "requested", d.Proposed.Value);
        Num(w, "current", d.Current);
        Num(w, "allowed_value", d.Value);
        w.WriteString("verdict", d.Verdict.ToString());
        w.WriteString("reasons", d.ReasonText);
        w.WriteBoolean("applied", applied);
        w.WriteString("status", status);
    }
}
