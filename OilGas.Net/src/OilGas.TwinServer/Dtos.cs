using OilGas.AssetManagement;
using OilGas.Autonomy.Safety;
using OilGas.DigitalTwin;
using OilGas.SCADA;

namespace OilGas.TwinServer;

// Wire contracts of the REST API and the SignalR hub. Non-finite numbers are sent as null.

public sealed record KpiDto(string Name, double? Value, string Unit);

public sealed record WellDto(string Id, string Name, string Health, double? Whp, double? OilRate, double? GasRate, double? WaterRate,
    double? Choke, double? ChokeSetpoint, double? Frequency, double? FrequencySetpoint, double? Amps, double? IntakePressure,
    double? MotorTemperature, double? Vibration, bool Running);

public sealed record AlarmDto(string Id, string Tag, string Type, string Priority, string State, double? Value, double? Limit,
    DateTime? ActivatedAt, DateTime? AcknowledgedAt, string? AcknowledgedBy, DateTime? ShelvedUntil, string? ShelveReason, string Message)
{
    public static AlarmDto From(Alarm a) => new(a.Id, a.TagName, a.Type.ToString(), a.Priority.ToString(), a.State.ToString(), Dto.N(a.Value), Dto.N(a.Limit),
        a.ActivatedAt, a.AcknowledgedAt, a.AcknowledgedBy, a.ShelvedUntil, a.ShelveReason, a.Message);
}

/// <summary>Alarm state change pushed on the hub.</summary>
public sealed record AlarmEventDto(string FieldId, string Id, string Tag, string Type, string Priority, string State, double? Value, double? Limit, DateTime Timestamp, string Message)
{
    public static AlarmEventDto From(string fieldId, AlarmSnapshot s) =>
        new(fieldId, s.Id, s.TagName, s.Type.ToString(), s.Priority.ToString(), s.State.ToString(), Dto.N(s.Value), Dto.N(s.Limit), s.Timestamp, s.Message);
}

public sealed record AnomalyDto(DateTime Timestamp, string NodeId, string Tag, double? Value, double? Score, double? Expected, string Detector, string? WorkOrderId)
{
    public static AnomalyDto From(AnomalyRecord a) => new(a.Timestamp, a.NodeId, a.Tag, Dto.N(a.Value), Dto.N(a.Score), Dto.N(a.Expected), a.Detector, a.WorkOrderId);
}

public sealed record WorkOrderDto(string Id, string AssetId, string Title, string Type, string Priority, string Status, DateTime CreatedAt,
    DateTime? DueDate, string? Source, string Description)
{
    public static WorkOrderDto From(WorkOrder w) => new(w.Id, w.AssetId, w.Title, w.Type.ToString(), w.Priority.ToString(), w.Status.ToString(),
        w.CreatedAt, w.DueDate, w.Source, w.Description);
}

public sealed record ModelDto(string Name, string ActualTag, double? Predicted, double? Actual, double? RelativeError, bool Deviating);

/// <summary>Complete field snapshot (REST <c>/snapshot</c> and hub <c>snapshot</c> message).</summary>
public sealed record FieldSnapshotDto(
    string FieldId, string Name, string Kind, string Status, string Health, long Tick, DateTime Time,
    IReadOnlyList<KpiDto> Kpis, IReadOnlyList<WellDto> Wells, IReadOnlyList<AlarmDto> Alarms, int ActiveAlarms, int UnackedAlarms, int ShelvedAlarms,
    IReadOnlyList<AnomalyDto> Anomalies, IReadOnlyList<WorkOrderDto> WorkOrders, IReadOnlyList<ModelDto> Models,
    IReadOnlyList<string> Alerts, IReadOnlyList<string> ActiveFaults, string AutonomyMode, bool Permissive);

/// <summary>Field list entry.</summary>
public sealed record FieldSummaryDto(string Id, string Name, string Kind, string Status, string Health, long Tick, DateTime? Time,
    DateTime? LastTickUtc, int WellCount, int ActiveAlarms, int UnackedAlarms, double? OilRate, double? GasRate, double? ProductionEfficiency,
    string? LastError, bool SupportsFaultInjection, bool AgentAvailable);

public sealed record TagDto(string Name, string Unit, string Description, bool Writable, double? Value, DateTime Timestamp, string Quality);

public sealed record SampleDto(DateTime Time, double? Value, string Quality);

public sealed record TagHistoryDto(string FieldId, string Tag, string Unit, DateTime From, DateTime To, string Mode, IReadOnlyList<SampleDto> Samples);

public sealed record ConstraintDto(string Tag, double? Min, double? Max, double? MaxStep, bool Writable, string Directions, string SafeDirection, string Unit,
    double? Current, string? Override);

public sealed record InterlockDto(string Name, string TargetTag, string MonitoredTag, string Comparison, double Limit, string Blocks);

public sealed record EnvelopeDto(string FieldId, bool Permissive, string LockoutPriority, bool AllowSafeDirectionUnderAlarm,
    IReadOnlyList<ConstraintDto> Constraints, IReadOnlyList<InterlockDto> Interlocks, IReadOnlyDictionary<string, string> Overrides);

/// <summary>ActionGuard verdict for a set-point request.</summary>
public sealed record GuardDecisionDto(string FieldId, string Tag, double Requested, string Verdict, bool Allowed, bool Written, double? Value,
    double? Current, IReadOnlyList<string> Reasons, DateTime Timestamp, string Mode, string User)
{
    public static GuardDecisionDto From(string fieldId, GuardDecision d, bool written, GuardMode mode, string user) =>
        new(fieldId, d.Proposed.Tag, d.Proposed.Value, d.Verdict.ToString(), d.Allowed, written, Dto.N(d.Value), Dto.N(d.Current),
            d.Reasons.Count == 0 ? ["within envelope"] : d.Reasons, d.Timestamp, mode.ToString(), user);
}

// requests
public sealed record TokenRequest(string UserName, string Password);
public sealed record SetpointRequest(string Tag, double Value, string? Mode = null, string? Reason = null);
public sealed record ShelveRequest(double Minutes = 60, string? Reason = null);
public sealed record FaultRequest(string Scenario, int Target = 0, double Severity = 1);
public sealed record ConstraintUpdateRequest(double? Min = null, double? Max = null, double? MaxStep = null);
public sealed record PermissiveRequest(bool Permissive);
public sealed record OverrideRequest(string? Reason = null);
public sealed record AutonomyModeRequest(string Mode);
public sealed record WorkOrderCreateRequest(string AssetId, string Title, string? Type = null, string? Priority = null, string? Description = null);
public sealed record WorkOrderTransitionRequest(string Status);
public sealed record AgentAskRequest(string Question);
public sealed record AgentAnswerDto(string FieldId, string Question, string Answer, string Mode, DateTime Timestamp);
public sealed record UserCreateRequest(string UserName, string Password, string Role, string? DisplayName = null);
public sealed record UserUpdateRequest(string? Role = null, string? Password = null, bool? Disabled = null, string? DisplayName = null);

internal static class Dto
{
    public static double? N(double v) => double.IsFinite(v) ? v : null;
}
