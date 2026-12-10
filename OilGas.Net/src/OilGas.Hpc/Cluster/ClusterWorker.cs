using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace OilGas.Hpc.Cluster;

/// <summary>Worker options.</summary>
/// <param name="Name">Worker name reported to the coordinator (null = machine name + process id + a counter).</param>
/// <param name="Slots">Jobs executed concurrently (default 1; use the core count for many small jobs).</param>
/// <param name="ConnectRetries">Connection attempts before giving up (the coordinator may start later).</param>
/// <param name="ConnectRetryDelay">Delay between connection attempts.</param>
public sealed record ClusterWorkerOptions(string? Name = null, int Slots = 1, int ConnectRetries = 20, TimeSpan? ConnectRetryDelay = null);

/// <summary>
/// Cluster worker: connects to a <see cref="ClusterCoordinator"/>, announces its handlers and slot count, executes received jobs
/// with the matching <see cref="JobHandlerRegistry"/> handler and sends back results. Runs until the coordinator sends
/// <c>shutdown</c>, the connection closes, or the token is cancelled.
/// </summary>
public sealed class ClusterWorker : IAsyncDisposable
{
    private static int s_counter;
    private readonly JobHandlerRegistry _handlers;
    private readonly ClusterWorkerOptions _opt;
    private TcpClient? _client;
    private CancellationTokenSource? _serveCts;
    private int _completed, _failed;

    /// <summary>Create a worker.</summary>
    public ClusterWorker(JobHandlerRegistry handlers, ClusterWorkerOptions? options = null)
    {
        _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        _opt = options ?? new ClusterWorkerOptions();
        Name = _opt.Name ?? $"{Environment.MachineName}-{Environment.ProcessId}-{Interlocked.Increment(ref s_counter)}";
    }

    /// <summary>Worker name.</summary>
    public string Name { get; }
    /// <summary>Jobs completed successfully.</summary>
    public int JobsCompleted => Volatile.Read(ref _completed);
    /// <summary>Jobs whose handler failed.</summary>
    public int JobsFailed => Volatile.Read(ref _failed);
    /// <summary>True while connected.</summary>
    public bool IsConnected => _client?.Connected == true;

    /// <summary>Connect to <c>host:port</c> and serve jobs.</summary>
    public async Task RunAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        var client = await ConnectAsync(c => c.ConnectAsync(host, port, cancellationToken), cancellationToken).ConfigureAwait(false);
        await ServeAsync(client, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Connect to an endpoint and serve jobs.</summary>
    public async Task RunAsync(IPEndPoint coordinator, CancellationToken cancellationToken = default)
    {
        var client = await ConnectAsync(c => c.ConnectAsync(coordinator, cancellationToken), cancellationToken).ConfigureAwait(false);
        await ServeAsync(client, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Parse <c>host:port</c> (IPv6 as <c>[::1]:port</c>).</summary>
    public static (string Host, int Port) ParseAddress(string address)
    {
        int colon = address.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(address.AsSpan(colon + 1), out int port)) throw new FormatException($"Expected host:port, got '{address}'.");
        return (address[..colon].Trim('[', ']'), port);
    }

    /// <summary>Simulate a crash: drop the connection immediately without completing in-flight jobs.</summary>
    public void Abort()
    {
        var c = _client;
        if (c is null) return;
        try { c.Client.LingerState = new LingerOption(true, 0); } catch { /* ignore */ }
        try { c.Dispose(); } catch { /* ignore */ }
        try { _serveCts?.Cancel(); } catch { /* ignore */ }
    }

    private async Task<TcpClient> ConnectAsync(Func<TcpClient, ValueTask> connect, CancellationToken ct)
    {
        var delay = _opt.ConnectRetryDelay ?? TimeSpan.FromMilliseconds(500);
        for (int attempt = 1; ; attempt++)
        {
            var client = new TcpClient { NoDelay = true };
            try
            {
                await connect(client).ConfigureAwait(false);
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                _client = client;
                return client;
            }
            catch (SocketException) when (attempt < Math.Max(1, _opt.ConnectRetries))
            {
                client.Dispose();
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _serveCts = cts;
        var stream = client.GetStream();
        var writeLock = new SemaphoreSlim(1, 1);
        var running = new List<Task>();
        using var slots = new SemaphoreSlim(Math.Max(1, _opt.Slots));
        using var reg = cts.Token.Register(() => { try { client.Dispose(); } catch { /* ignore */ } });
        try
        {
            await JsonWire.WriteMessageAsync(stream, w =>
            {
                w.WriteStartObject();
                w.WriteString("type", "hello");
                w.WriteString("name", Name);
                w.WriteNumber("slots", Math.Max(1, _opt.Slots));
                w.WriteStartArray("handlers");
                foreach (var k in _handlers.Kinds) w.WriteStringValue(k);
                w.WriteEndArray();
                w.WriteEndObject();
            }, cts.Token).ConfigureAwait(false);

            while (!cts.IsCancellationRequested)
            {
                JsonDocument? msg;
                try { msg = await JsonWire.ReadMessageAsync(stream, cts.Token).ConfigureAwait(false); }
                catch (Exception) when (cts.IsCancellationRequested || !client.Connected) { break; }
                catch (IOException) { break; }
                catch (ObjectDisposedException) { break; }
                if (msg is null) break;
                using (msg)
                {
                    var root = msg.RootElement;
                    string type = root.GetProperty("type").GetString() ?? "";
                    if (type == "shutdown") break;
                    if (type != "job") continue;
                    string id = root.GetProperty("id").GetString()!;
                    string kind = root.GetProperty("kind").GetString()!;
                    var payload = root.GetProperty("payload").Clone();
                    await slots.WaitAsync(cts.Token).ConfigureAwait(false);
                    var t = Task.Run(async () =>
                    {
                        try { await ExecuteAsync(stream, writeLock, id, kind, payload, cts.Token).ConfigureAwait(false); }
                        finally { slots.Release(); }
                    });
                    lock (running) { running.RemoveAll(x => x.IsCompleted); running.Add(t); }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            cts.Cancel();
            Task[] pending;
            lock (running) pending = running.ToArray();
            try { await Task.WhenAll(pending).ConfigureAwait(false); } catch { /* ignore */ }
            try { client.Dispose(); } catch { /* ignore */ }
            _client = null;
            _serveCts = null;
        }
    }

    private async Task ExecuteAsync(Stream stream, SemaphoreSlim writeLock, string id, string kind, JsonElement payload, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        JsonElement result = default;
        string? error = null;
        if (!_handlers.TryGet(kind, out var handler)) error = $"Unknown job kind '{kind}'.";
        else
        {
            try { result = await handler(payload, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { error = $"{ex.GetType().Name}: {ex.Message}"; }
        }
        double ms = sw.Elapsed.TotalMilliseconds;
        if (error is null) Interlocked.Increment(ref _completed); else Interlocked.Increment(ref _failed);
        try
        {
            await writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await JsonWire.WriteMessageAsync(stream, w =>
                {
                    w.WriteStartObject();
                    w.WriteString("type", "result");
                    w.WriteString("id", id);
                    w.WriteBoolean("ok", error is null);
                    w.WriteNumber("elapsedMs", ms);
                    w.WritePropertyName("payload");
                    if (error is null && result.ValueKind != JsonValueKind.Undefined) result.WriteTo(w); else w.WriteNullValue();
                    if (error is not null) w.WriteString("error", error);
                    w.WriteEndObject();
                }, ct).ConfigureAwait(false);
            }
            finally { writeLock.Release(); }
        }
        catch (Exception) { /* connection gone: the coordinator re-queues the job */ }
    }

    /// <summary>Drop the connection.</summary>
    public ValueTask DisposeAsync()
    {
        try { _client?.Dispose(); } catch { /* ignore */ }
        return ValueTask.CompletedTask;
    }
}
