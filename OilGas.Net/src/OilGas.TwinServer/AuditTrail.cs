using System.Text.Json;
using OilGas.TwinServer.Security;

namespace OilGas.TwinServer;

/// <summary>One audit record: who did what, where, and whether it succeeded.</summary>
/// <param name="Sequence">Monotonic sequence number.</param>
/// <param name="Timestamp">Wall-clock UTC time.</param>
/// <param name="ProcessTime">Field process time (simulation time for demo fields), if the action concerned a field.</param>
/// <param name="User">User name (or <c>operations-agent (user)</c> for agent actions).</param>
/// <param name="Role">Role at the time.</param>
/// <param name="FieldId">Field, if any.</param>
/// <param name="Action">Action code, e.g. <c>setpoint.write</c>, <c>alarm.ack</c>.</param>
/// <param name="Target">Tag, alarm id, work order, user…</param>
/// <param name="Detail">Human-readable detail (guard reasons, values).</param>
/// <param name="Success">False when rejected or failed.</param>
public sealed record AuditRecord(long Sequence, DateTime Timestamp, DateTime? ProcessTime, string User, string Role, string? FieldId,
    string Action, string Target, string Detail, bool Success);

/// <summary>Bounded, thread-safe audit trail of writes, acknowledgements and administrative actions, optionally persisted as JSON lines.</summary>
public sealed class AuditTrail
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly LinkedList<AuditRecord> _entries = new();
    private readonly object _gate = new();
    private readonly string? _path;
    private long _seq;

    public AuditTrail(string? path = null, int capacity = 50_000)
    {
        _path = path;
        Capacity = capacity;
        if (path is null || !File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var r = JsonSerializer.Deserialize<AuditRecord>(line, Json);
                if (r is null) continue;
                _entries.AddLast(r);
                _seq = Math.Max(_seq, r.Sequence);
                if (_entries.Count > Capacity) _entries.RemoveFirst();
            }
            catch (JsonException) { /* skip a torn line */ }
        }
    }

    public int Capacity { get; }

    /// <summary>Raised after each record is added.</summary>
    public event Action<AuditRecord>? Added;

    public int Count { get { lock (_gate) return _entries.Count; } }

    /// <summary>Record an action.</summary>
    public AuditRecord Record(TwinActor actor, string? fieldId, DateTime? processTime, string action, string target, string detail, bool success = true) =>
        Record(actor.Name, actor.Role.ToString(), fieldId, processTime, action, target, detail, success);

    /// <summary>Record an action with an explicit user label.</summary>
    public AuditRecord Record(string user, string role, string? fieldId, DateTime? processTime, string action, string target, string detail, bool success = true)
    {
        AuditRecord r;
        lock (_gate)
        {
            r = new AuditRecord(++_seq, DateTime.UtcNow, processTime, user, role, fieldId, action, target, detail, success);
            _entries.AddLast(r);
            while (_entries.Count > Capacity) _entries.RemoveFirst();
            if (_path is not null)
            {
                try { File.AppendAllText(_path, JsonSerializer.Serialize(r, Json) + Environment.NewLine); }
                catch (IOException) { /* keep running; the in-memory trail still has it */ }
            }
        }
        Added?.Invoke(r);
        return r;
    }

    /// <summary>Most recent records first, optionally filtered.</summary>
    public IReadOnlyList<AuditRecord> Query(string? fieldId = null, string? action = null, string? user = null, int take = 200)
    {
        lock (_gate)
        {
            var list = new List<AuditRecord>(Math.Min(take, _entries.Count));
            for (var n = _entries.Last; n is not null && list.Count < take; n = n.Previous)
            {
                var r = n.Value;
                if (fieldId is not null && !string.Equals(r.FieldId, fieldId, StringComparison.OrdinalIgnoreCase)) continue;
                if (action is not null && !r.Action.StartsWith(action, StringComparison.OrdinalIgnoreCase)) continue;
                if (user is not null && !r.User.Contains(user, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(r);
            }
            return list;
        }
    }
}
