using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;

namespace OilGas.Hpc.Cluster;

/// <summary>Coordinator options.</summary>
/// <param name="MaxAttempts">Dispatch attempts per job before it is abandoned (a worker disconnect consumes one attempt).</param>
/// <param name="RetryFailedJobs">Also retry jobs whose handler threw (default: only worker losses are retried).</param>
/// <param name="ShutdownWorkersOnDispose">Send <c>shutdown</c> to connected workers when the coordinator is disposed.</param>
public sealed record ClusterCoordinatorOptions(int MaxAttempts = 3, bool RetryFailedJobs = false, bool ShutdownWorkersOnDispose = true);

/// <summary>
/// Cluster coordinator: listens on TCP, accepts <see cref="ClusterWorker"/> connections, distributes <see cref="JobSpec"/> batches
/// (pull-based: each worker gets as many jobs as it has free slots, so fast workers take more), collects <see cref="JobResult"/>s,
/// and re-queues the in-flight jobs of any worker that disconnects. Messages are length-prefixed UTF-8 JSON (<see cref="JsonWire"/>).
/// Several batches may run concurrently.
/// </summary>
public sealed class ClusterCoordinator : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly ClusterCoordinatorOptions _opt;
    private readonly Channel<PendingJob> _queue = Channel.CreateUnbounded<PendingJob>();
    private readonly ConcurrentDictionary<int, Connection> _workers = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _connectionTasks = [];
    private Task? _acceptTask;
    private int _nextWorkerId, _nextJobId;
    private event Action? WorkersChanged;

    private sealed class PendingJob
    {
        public required JobSpec Spec;
        public required Batch Batch;
        public int Attempts;
        public readonly TaskCompletionSource<JobResult> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Batch
    {
        public required int Total;
        public required IProgress<ClusterProgress>? Progress;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public int Completed, Failed, Reassigned;
    }

    private sealed class Connection
    {
        public required TcpClient Client;
        public required NetworkStream Stream;
        public string Name = "";
        public string Remote = "";
        public int Slots = 1;
        public string[] Handlers = [];
        public int Completed;
        public readonly ConcurrentDictionary<string, PendingJob> InFlight = new();
        public readonly SemaphoreSlim WriteLock = new(1, 1);
        public SemaphoreSlim FreeSlots = new(1);
    }

    /// <summary>Create a coordinator bound to <paramref name="endpoint"/> (port 0 = any free port).</summary>
    public ClusterCoordinator(IPEndPoint endpoint, ClusterCoordinatorOptions? options = null)
    {
        _listener = new TcpListener(endpoint);
        _opt = options ?? new ClusterCoordinatorOptions();
    }

    /// <summary>Create a coordinator on all interfaces at <paramref name="port"/>.</summary>
    public ClusterCoordinator(int port, ClusterCoordinatorOptions? options = null) : this(new IPEndPoint(IPAddress.Any, port), options) { }

    /// <summary>Bound endpoint (valid after <see cref="Start"/>).</summary>
    public IPEndPoint LocalEndPoint => (IPEndPoint)_listener.LocalEndpoint;

    /// <summary>Connected workers.</summary>
    public int WorkerCount => _workers.Count;

    /// <summary>Total job slots across connected workers.</summary>
    public int TotalSlots => _workers.Values.Sum(w => w.Slots);

    /// <summary>Snapshot of connected workers.</summary>
    public IReadOnlyList<WorkerInfo> Workers =>
        _workers.Values.Select(w => new WorkerInfo(w.Name, w.Remote, w.Slots, w.Handlers, w.InFlight.Count, Volatile.Read(ref w.Completed))).ToArray();

    /// <summary>Raised (on a pool thread) when a worker joins.</summary>
    public event Action<WorkerInfo>? WorkerJoined;

    /// <summary>Raised (on a pool thread) when a worker leaves; the argument is the number of in-flight jobs that were re-queued.</summary>
    public event Action<WorkerInfo, int>? WorkerLost;

    /// <summary>Start listening and accepting workers.</summary>
    public ClusterCoordinator Start()
    {
        if (_acceptTask is not null) return this;
        _listener.Start();
        _acceptTask = Task.Run(AcceptLoopAsync);
        return this;
    }

    /// <summary>Wait until at least <paramref name="count"/> workers are connected.</summary>
    public async Task WaitForWorkersAsync(int count, CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check() { if (_workers.Count >= count) tcs.TrySetResult(); }
        WorkersChanged += Check;
        try
        {
            Check();
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            await tcs.Task.ConfigureAwait(false);
        }
        finally { WorkersChanged -= Check; }
    }

    /// <summary>Submit one job; completes when its result arrives.</summary>
    public Task<JobResult> SubmitAsync(JobSpec job, CancellationToken cancellationToken = default) =>
        SubmitBatch([job], null, cancellationToken)[0];

    /// <summary>Create a job with an auto-generated id.</summary>
    public JobSpec CreateJob(string kind, JsonElement payload) => new($"job-{Interlocked.Increment(ref _nextJobId)}", kind, payload);

    /// <summary>
    /// Run a batch: queue every job, wait for all results (returned in submission order) and report progress after each completion.
    /// Jobs whose worker disconnects are re-dispatched (up to <see cref="ClusterCoordinatorOptions.MaxAttempts"/>).
    /// </summary>
    public async Task<IReadOnlyList<JobResult>> RunAsync(IEnumerable<JobSpec> jobs, IProgress<ClusterProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var tasks = SubmitBatch(jobs.ToArray(), progress, cancellationToken);
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private Task<JobResult>[] SubmitBatch(JobSpec[] jobs, IProgress<ClusterProgress>? progress, CancellationToken ct)
    {
        if (_acceptTask is null) throw new InvalidOperationException("Call Start() first.");
        var batch = new Batch { Total = jobs.Length, Progress = progress };
        var tasks = new Task<JobResult>[jobs.Length];
        for (int i = 0; i < jobs.Length; i++)
        {
            var pj = new PendingJob { Spec = jobs[i], Batch = batch };
            if (ct.CanBeCanceled) ct.Register(() => pj.Done.TrySetCanceled(ct));
            tasks[i] = pj.Done.Task;
            _queue.Writer.TryWrite(pj);
        }
        return tasks;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (_cts.IsCancellationRequested) break; continue; }
            client.NoDelay = true;
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            var conn = new Connection { Client = client, Stream = client.GetStream(), Remote = client.Client.RemoteEndPoint?.ToString() ?? "?" };
            lock (_connectionTasks) _connectionTasks.Add(Task.Run(() => ServeAsync(conn)));
        }
    }

    private async Task ServeAsync(Connection conn)
    {
        int id = Interlocked.Increment(ref _nextWorkerId);
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        Task? dispatch = null;
        bool registered = false;
        try
        {
            // handshake
            using (var hello = await JsonWire.ReadMessageAsync(conn.Stream, connCts.Token).ConfigureAwait(false))
            {
                if (hello is null || hello.RootElement.GetProperty("type").GetString() != "hello") return;
                var root = hello.RootElement;
                conn.Name = root.TryGetProperty("name", out var n) ? n.GetString() ?? $"worker-{id}" : $"worker-{id}";
                conn.Slots = root.TryGetProperty("slots", out var s) ? Math.Max(1, s.GetInt32()) : 1;
                conn.Handlers = root.TryGetProperty("handlers", out var h) ? h.EnumerateArray().Select(e => e.GetString() ?? "").ToArray() : [];
            }
            conn.FreeSlots = new SemaphoreSlim(conn.Slots);
            _workers[id] = conn;
            registered = true;
            WorkerJoined?.Invoke(Snapshot(conn));
            WorkersChanged?.Invoke();
            dispatch = Task.Run(() => DispatchLoopAsync(conn, connCts.Token));
            // receive results until the worker goes away
            while (!connCts.IsCancellationRequested)
            {
                using var msg = await JsonWire.ReadMessageAsync(conn.Stream, connCts.Token).ConfigureAwait(false);
                if (msg is null) break;
                var root = msg.RootElement;
                if (root.GetProperty("type").GetString() != "result") continue;
                string jobId = root.GetProperty("id").GetString()!;
                if (!conn.InFlight.TryRemove(jobId, out var pj)) continue;
                conn.FreeSlots.Release();
                bool ok = root.GetProperty("ok").GetBoolean();
                var elapsed = TimeSpan.FromMilliseconds(root.TryGetProperty("elapsedMs", out var e) ? e.GetDouble() : 0);
                if (ok)
                {
                    Interlocked.Increment(ref conn.Completed);
                    Complete(pj, new JobResult(pj.Spec.Id, pj.Spec.Kind, true, root.GetProperty("payload").Clone(), null, conn.Name, pj.Attempts, elapsed));
                }
                else
                {
                    string err = root.TryGetProperty("error", out var er) ? er.GetString() ?? "error" : "error";
                    if (_opt.RetryFailedJobs && pj.Attempts < _opt.MaxAttempts) _queue.Writer.TryWrite(pj);
                    else Complete(pj, new JobResult(pj.Spec.Id, pj.Spec.Kind, false, default, err, conn.Name, pj.Attempts, elapsed));
                }
            }
        }
        catch (Exception)
        {
            // connection lost / protocol error → fall through to cleanup
        }
        finally
        {
            connCts.Cancel();
            try { conn.Client.Dispose(); } catch { /* ignore */ }
            if (dispatch is not null) { try { await dispatch.ConfigureAwait(false); } catch { /* ignore */ } }
            if (registered)
            {
                _workers.TryRemove(id, out _);
                int requeued = 0;
                foreach (var kv in conn.InFlight)
                {
                    if (!conn.InFlight.TryRemove(kv.Key, out var pj)) continue;
                    if (pj.Done.Task.IsCompleted) continue;
                    if (pj.Attempts < _opt.MaxAttempts && !_cts.IsCancellationRequested)
                    {
                        Interlocked.Increment(ref pj.Batch.Reassigned);
                        _queue.Writer.TryWrite(pj);
                        requeued++;
                    }
                    else Complete(pj, new JobResult(pj.Spec.Id, pj.Spec.Kind, false, default, $"Worker '{conn.Name}' lost; attempts exhausted.", "", pj.Attempts, TimeSpan.Zero));
                }
                WorkerLost?.Invoke(Snapshot(conn), requeued);
                WorkersChanged?.Invoke();
            }
        }
    }

    private async Task DispatchLoopAsync(Connection conn, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await conn.FreeSlots.WaitAsync(ct).ConfigureAwait(false);
                PendingJob pj;
                while (true)
                {
                    pj = await _queue.Reader.ReadAsync(ct).ConfigureAwait(false);
                    if (pj.Done.Task.IsCompleted) continue; // cancelled while queued
                    if (conn.Handlers.Length > 0 && !conn.Handlers.Contains(pj.Spec.Kind))
                    {
                        // this worker cannot run it: hand it back for another worker (or fail if nobody can)
                        if (!_workers.Values.Any(w => w.Handlers.Length == 0 || w.Handlers.Contains(pj.Spec.Kind)))
                        {
                            Complete(pj, new JobResult(pj.Spec.Id, pj.Spec.Kind, false, default, $"No connected worker handles '{pj.Spec.Kind}'.", "", pj.Attempts, TimeSpan.Zero));
                            continue;
                        }
                        _queue.Writer.TryWrite(pj);
                        await Task.Delay(5, ct).ConfigureAwait(false);
                        continue;
                    }
                    break;
                }
                pj.Attempts++;
                conn.InFlight[pj.Spec.Id] = pj;
                var spec = pj.Spec;
                await conn.WriteLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await JsonWire.WriteMessageAsync(conn.Stream, w =>
                    {
                        w.WriteStartObject();
                        w.WriteString("type", "job");
                        w.WriteString("id", spec.Id);
                        w.WriteString("kind", spec.Kind);
                        w.WritePropertyName("payload");
                        if (spec.Payload.ValueKind == JsonValueKind.Undefined) w.WriteNullValue(); else spec.Payload.WriteTo(w);
                        w.WriteEndObject();
                    }, ct).ConfigureAwait(false);
                }
                finally { conn.WriteLock.Release(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // write failed: the socket is broken; closing it ends the receive loop which re-queues in-flight jobs
            try { conn.Client.Dispose(); } catch { /* ignore */ }
        }
    }

    private void Complete(PendingJob pj, JobResult result)
    {
        if (!pj.Done.TrySetResult(result)) return;
        var b = pj.Batch;
        if (result.Success) Interlocked.Increment(ref b.Completed); else Interlocked.Increment(ref b.Failed);
        b.Progress?.Report(new ClusterProgress(b.Total, Volatile.Read(ref b.Completed), Volatile.Read(ref b.Failed), Volatile.Read(ref b.Reassigned),
            _workers.Count, b.Clock.Elapsed));
    }

    private static WorkerInfo Snapshot(Connection c) => new(c.Name, c.Remote, c.Slots, c.Handlers, c.InFlight.Count, Volatile.Read(ref c.Completed));

    /// <summary>Stop listening, optionally tell workers to shut down, and close all connections.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_opt.ShutdownWorkersOnDispose)
        {
            foreach (var conn in _workers.Values)
            {
                try
                {
                    await conn.WriteLock.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    try
                    {
                        using var t = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                        await JsonWire.WriteMessageAsync(conn.Stream, w => { w.WriteStartObject(); w.WriteString("type", "shutdown"); w.WriteEndObject(); }, t.Token).ConfigureAwait(false);
                    }
                    finally { conn.WriteLock.Release(); }
                }
                catch { /* worker already gone */ }
            }
        }
        _cts.Cancel();
        try { _listener.Stop(); } catch { /* ignore */ }
        if (_acceptTask is not null) { try { await _acceptTask.ConfigureAwait(false); } catch { /* ignore */ } }
        Task[] conns;
        lock (_connectionTasks) conns = _connectionTasks.ToArray();
        try { await Task.WhenAll(conns).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { /* ignore */ }
        _queue.Writer.TryComplete();
        while (_queue.Reader.TryRead(out var pj))
            pj.Done.TrySetResult(new JobResult(pj.Spec.Id, pj.Spec.Kind, false, default, "Coordinator disposed.", "", pj.Attempts, TimeSpan.Zero));
        _cts.Dispose();
    }
}
