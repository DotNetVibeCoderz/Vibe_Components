using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using OilGas.TwinServer.Hosting;
using OilGas.TwinServer.Security;

namespace OilGas.TwinServer.Hubs;

/// <summary>
/// SignalR hub (<c>/hubs/twin</c>). Clients call <c>JoinField(id)</c> and then receive <c>snapshot</c>
/// (<see cref="FieldSnapshotDto"/>, every tick) and <c>alarm</c> (<see cref="AlarmEventDto"/>, every state change) for
/// that field. Every method requires at least Viewer; <c>AcknowledgeAlarm</c> requires Operator.
/// </summary>
[Authorize(Policy = TwinPolicies.View)]
public sealed class TwinHub(FieldRegistry registry) : Hub
{
    public const string Path = "/hubs/twin";

    public static string Group(string fieldId) => "field:" + fieldId.ToLowerInvariant();

    /// <summary>Field summaries.</summary>
    public IReadOnlyList<FieldSummaryDto> GetFields() => [.. registry.Fields.Select(f => f.GetSummary())];

    /// <summary>Subscribe to a field; returns its latest snapshot.</summary>
    public async Task<FieldSnapshotDto?> JoinField(string fieldId)
    {
        var f = registry.Find(fieldId) ?? throw new HubException($"Unknown field '{fieldId}'.");
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(f.Id)).ConfigureAwait(false);
        return f.Latest;
    }

    public Task LeaveField(string fieldId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(fieldId));

    /// <summary>Acknowledge an alarm (Operator+).</summary>
    [Authorize(Policy = TwinPolicies.Operate)]
    public bool AcknowledgeAlarm(string fieldId, string alarmId)
    {
        var f = registry.Find(fieldId) ?? throw new HubException($"Unknown field '{fieldId}'.");
        var actor = TwinActor.FromPrincipal(Context.User) ?? throw new HubException("Not authenticated.");
        try { return f.AcknowledgeAlarm(actor, alarmId); }
        catch (TwinForbiddenException ex) { throw new HubException(ex.Message); }
    }
}

/// <summary>Forwards field snapshots and alarm changes to the hub groups.</summary>
public sealed class TwinHubBroadcaster(FieldRegistry registry, IHubContext<TwinHub> hub) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var f in registry.Fields)
        {
            f.SnapshotPublished += OnSnapshot;
            f.AlarmChanged += OnAlarm;
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var f in registry.Fields)
        {
            f.SnapshotPublished -= OnSnapshot;
            f.AlarmChanged -= OnAlarm;
        }
        return Task.CompletedTask;
    }

    private void OnSnapshot(FieldHost f, FieldSnapshotDto s) => _ = hub.Clients.Group(TwinHub.Group(f.Id)).SendAsync("snapshot", s);

    private void OnAlarm(FieldHost f, SCADA.AlarmSnapshot a) => _ = hub.Clients.Group(TwinHub.Group(f.Id)).SendAsync("alarm", AlarmEventDto.From(f.Id, a));
}
