using System.Text.Json.Nodes;

namespace CivilEngineering.Cluster;

/// <summary>Worker-side view of a coordinator, in process or over HTTP.</summary>
public interface ICoordinatorClient
{
    /// <summary>Leases the next task, or returns null when none is available.</summary>
    Task<TaskLease?> LeaseAsync(string workerId, TimeSpan? leaseDuration, CancellationToken cancellationToken);

    /// <summary>Renews a lease.</summary>
    Task<HeartbeatResult> HeartbeatAsync(string workerId, string taskId, CancellationToken cancellationToken);

    /// <summary>Reports a result; false when the lease was lost meanwhile.</summary>
    Task<bool> CompleteAsync(string workerId, string taskId, JsonNode? result, CancellationToken cancellationToken);

    /// <summary>Reports a failed attempt; false when the lease was lost meanwhile.</summary>
    Task<bool> FailAsync(string workerId, string taskId, string error, CancellationToken cancellationToken);
}

/// <summary>Calls a <see cref="ClusterCoordinator"/> in the same process.</summary>
/// <param name="coordinator">The coordinator.</param>
public sealed class InProcessCoordinatorClient(ClusterCoordinator coordinator) : ICoordinatorClient
{
    private readonly ClusterCoordinator _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

    /// <inheritdoc />
    public Task<TaskLease?> LeaseAsync(string workerId, TimeSpan? leaseDuration, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_coordinator.Lease(workerId, leaseDuration));
    }

    /// <inheritdoc />
    public Task<HeartbeatResult> HeartbeatAsync(string workerId, string taskId, CancellationToken cancellationToken) =>
        Task.FromResult(_coordinator.Heartbeat(workerId, taskId));

    /// <inheritdoc />
    public Task<bool> CompleteAsync(string workerId, string taskId, JsonNode? result, CancellationToken cancellationToken) =>
        Task.FromResult(_coordinator.Complete(workerId, taskId, result));

    /// <inheritdoc />
    public Task<bool> FailAsync(string workerId, string taskId, string error, CancellationToken cancellationToken) =>
        Task.FromResult(_coordinator.Fail(workerId, taskId, error));
}
