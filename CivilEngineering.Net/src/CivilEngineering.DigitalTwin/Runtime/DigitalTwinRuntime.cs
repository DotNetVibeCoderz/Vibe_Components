using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Rules;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Telemetry;
using CivilEngineering.DigitalTwin.TimeSeries;

namespace CivilEngineering.DigitalTwin.Runtime;

/// <summary>Base type of runtime events streamed to UIs.</summary>
/// <param name="Timestamp">Event time.</param>
public abstract record TwinEvent(DateTimeOffset Timestamp);

/// <summary>A reading was stored and applied to its twin.</summary>
/// <param name="Reading">The reading.</param>
/// <param name="TwinId">Twin the sensor is attached to (null for unregistered sensors).</param>
public sealed record TelemetryReceived(SensorReading Reading, string? TwinId) : TwinEvent(Reading.Timestamp);

/// <summary>An alert changed state.</summary>
/// <param name="Change">The transition.</param>
public sealed record AlertStateChanged(AlertEvent Change) : TwinEvent(Change.Transition switch
{
    AlertState.Raised => Change.Alert.RaisedAt,
    AlertState.Acknowledged => Change.Alert.AcknowledgedAt ?? Change.Alert.RaisedAt,
    _ => Change.Alert.ClearedAt ?? Change.Alert.RaisedAt,
});

/// <summary>A telemetry message could not be decoded.</summary>
/// <param name="Topic">Topic of the bad message.</param>
/// <param name="Error">Error description.</param>
/// <param name="At">Time of the failure.</param>
public sealed record IngestFailed(string Topic, string Error, DateTimeOffset At) : TwinEvent(At);

/// <summary>Options of <see cref="DigitalTwinRuntime"/>.</summary>
public sealed record DigitalTwinRuntimeOptions
{
    /// <summary>Transport topic filter to ingest (default <c>cenet/#</c>, matching <see cref="Sensor.Topic"/>).</summary>
    public string TopicFilter { get; init; } = "cenet/#";
    /// <summary>Subscription QoS.</summary>
    public QualityOfService Qos { get; init; } = QualityOfService.AtLeastOnce;
    /// <summary>Period for evaluating time-driven rules (missing data). Zero disables the timer.</summary>
    public TimeSpan TimeDrivenRulePeriod { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Queue length of each event-stream subscriber (oldest events are dropped when a UI lags).</summary>
    public int EventBufferPerSubscriber { get; init; } = 10_000;
    /// <summary>Emit a <see cref="TelemetryReceived"/> event per reading (disable for very high-rate channels).</summary>
    public bool PublishTelemetryEvents { get; init; } = true;
    /// <summary>Clock used for time-driven rules.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>
/// Wires the digital-twin pipeline: transport → decode (<see cref="TelemetryCodec"/>) → time-series store →
/// twin state (latest value per sensor) → rule engine → event stream. Data-driven rules are evaluated at the
/// reading's timestamp (deterministic replays); time-driven rules (stale data) run on a timer using
/// <see cref="DigitalTwinRuntimeOptions.Clock"/>.
/// </summary>
/// <example>
/// <code>
/// await using var bus = new InMemoryTelemetryBus();
/// await using var rt = new DigitalTwinRuntime(graph, sensors, bus);
/// rt.Rules.Add("hot", "strain_01 &gt; 800 &amp;&amp; temp_01 &lt; 40", AlertSeverity.Critical);
/// await rt.StartAsync();
/// await foreach (var e in rt.EventsAsync(ct)) Console.WriteLine(e);
/// </code>
/// </example>
public sealed class DigitalTwinRuntime : IAsyncDisposable
{
    private readonly DigitalTwinRuntimeOptions _options;
    private readonly Lock _stateGate = new();
    private readonly Lock _subscriberGate = new();
    private Channel<TwinEvent>[] _subscribers = [];
    private CancellationTokenSource? _cts;
    private ITelemetrySubscription? _subscription;
    private Task? _pump, _timer;
    private long _processed, _errors;

    /// <summary>Creates a runtime.</summary>
    public DigitalTwinRuntime(TwinGraph graph, SensorRegistry sensors, ITelemetryTransport transport,
        TimeSeriesStore? store = null, RuleEngine? rules = null, DigitalTwinRuntimeOptions? options = null)
    {
        Graph = graph ?? throw new ArgumentNullException(nameof(graph));
        Sensors = sensors ?? throw new ArgumentNullException(nameof(sensors));
        Transport = transport ?? throw new ArgumentNullException(nameof(transport));
        Store = store ?? new TimeSeriesStore();
        Rules = rules ?? new RuleEngine();
        _options = options ?? new DigitalTwinRuntimeOptions();
        Rules.AlertChanged += e => Emit(new AlertStateChanged(e));
    }

    /// <summary>The twin graph whose state is updated.</summary>
    public TwinGraph Graph { get; }
    /// <summary>Sensor metadata.</summary>
    public SensorRegistry Sensors { get; }
    /// <summary>Telemetry transport.</summary>
    public ITelemetryTransport Transport { get; }
    /// <summary>Time-series store.</summary>
    public TimeSeriesStore Store { get; }
    /// <summary>Rule engine.</summary>
    public RuleEngine Rules { get; }

    /// <summary>Readings ingested.</summary>
    public long ProcessedCount => Interlocked.Read(ref _processed);
    /// <summary>Messages that failed to decode.</summary>
    public long ErrorCount => Interlocked.Read(ref _errors);

    /// <summary>Synchronous notification of every event (invoked on the ingest thread; keep handlers fast).</summary>
    public event Action<TwinEvent>? EventRaised;

    /// <summary>Subscribes to the transport and starts the ingest pump and the rule timer.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_cts is not null) throw new InvalidOperationException("Runtime already started.");
        _cts = new CancellationTokenSource();
        _subscription = await Transport.SubscribeAsync(_options.TopicFilter, _options.Qos, cancellationToken).ConfigureAwait(false);
        _pump = Task.Run(() => PumpAsync(_subscription, _cts.Token));
        if (_options.TimeDrivenRulePeriod > TimeSpan.Zero) _timer = Task.Run(() => TimerAsync(_cts.Token));
    }

    /// <summary>Stops ingestion (pending events remain readable).</summary>
    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_subscription is not null) await _subscription.DisposeAsync().ConfigureAwait(false);
        try
        {
            if (_pump is not null) await _pump.ConfigureAwait(false);
            if (_timer is not null) await _timer.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        _cts.Dispose();
        _cts = null;
        _subscription = null;
    }

    /// <summary>Encodes a reading and publishes it on the transport under its sensor's topic.</summary>
    public ValueTask PublishAsync(SensorReading reading, CancellationToken cancellationToken = default)
    {
        string topic = Sensors.TryGet(reading.SensorId, out var s) ? s.Topic : $"cenet/unassigned/{reading.SensorId}";
        return Transport.PublishAsync(new TelemetryMessage(topic, TelemetryCodec.Encode(reading), _options.Qos), cancellationToken);
    }

    /// <summary>
    /// Ingests a reading directly (bypassing the transport): store, twin state, data-driven rules, events.
    /// Returns the alert transitions it caused.
    /// </summary>
    public IReadOnlyList<AlertEvent> Ingest(SensorReading reading)
    {
        bool accepted = Store.Append(reading);
        Interlocked.Increment(ref _processed);
        if (!accepted) return [];
        string? twinId = null;
        if (Sensors.TryGet(reading.SensorId, out var sensor) && Graph.TryGet(sensor.Attachment.TwinId, out var twin))
        {
            twinId = twin.Id;
            lock (_stateGate) twin.LatestTelemetry[reading.SensorId] = new TelemetryValue(reading.Timestamp, reading.Value);
        }
        if (_options.PublishTelemetryEvents) Emit(new TelemetryReceived(reading, twinId));
        return Rules.EvaluateFor(reading.SensorId, new StoreRuleContext(Store, reading.Timestamp));
    }

    /// <summary>Ingests a batch of readings in order.</summary>
    public int IngestMany(IEnumerable<SensorReading> readings)
    {
        int n = 0;
        foreach (var r in readings) { Ingest(r); n++; }
        return n;
    }

    /// <summary>Evaluates time-driven rules now (also done periodically by the timer).</summary>
    public IReadOnlyList<AlertEvent> EvaluateTimeDrivenRules() =>
        Rules.EvaluateAll(new StoreRuleContext(Store, _options.Clock.GetUtcNow()), timeDrivenOnly: true);

    /// <summary>Latest value of a sensor as cached on its twin (or from the store when unregistered).</summary>
    public TelemetryValue? Latest(string sensorId)
    {
        if (Sensors.TryGet(sensorId, out var s) && Graph.TryGet(s.Attachment.TwinId, out var twin))
            lock (_stateGate)
                if (twin.LatestTelemetry.TryGetValue(sensorId, out var v)) return v;
        return Store.Latest(sensorId) is { } r ? new TelemetryValue(r.Timestamp, r.Value) : null;
    }

    /// <summary>
    /// Streams runtime events. Each call creates an independent subscriber; when it lags behind by more than
    /// <see cref="DigitalTwinRuntimeOptions.EventBufferPerSubscriber"/> events, the oldest are dropped.
    /// </summary>
    public async IAsyncEnumerable<TwinEvent> EventsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateBounded<TwinEvent>(new BoundedChannelOptions(_options.EventBufferPerSubscriber)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        lock (_subscriberGate) _subscribers = [.. _subscribers, channel];
        try
        {
            await foreach (var e in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return e;
        }
        finally
        {
            lock (_subscriberGate)
            {
                var list = new List<Channel<TwinEvent>>(_subscribers);
                list.Remove(channel);
                _subscribers = [.. list];
            }
        }
    }

    private void Emit(TwinEvent e)
    {
        var subs = Volatile.Read(ref _subscribers);
        foreach (var c in subs) c.Writer.TryWrite(e);
        EventRaised?.Invoke(e);
    }

    private async Task PumpAsync(ITelemetrySubscription subscription, CancellationToken token)
    {
        var batch = new List<SensorReading>(16);
        try
        {
            await foreach (var msg in subscription.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                batch.Clear();
                try { TelemetryCodec.Decode(msg.Payload.Span, msg.Topic, batch); }
                catch (FormatException ex)
                {
                    Interlocked.Increment(ref _errors);
                    Emit(new IngestFailed(msg.Topic, ex.Message, _options.Clock.GetUtcNow()));
                    continue;
                }
                foreach (var r in batch) Ingest(r);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ChannelClosedException) { }
    }

    private async Task TimerAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(_options.TimeDrivenRulePeriod, _options.Clock);
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false)) EvaluateTimeDrivenRules();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Stops the runtime and completes all event streams. Does not dispose the transport.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        Channel<TwinEvent>[] subs;
        lock (_subscriberGate) { subs = _subscribers; _subscribers = []; }
        foreach (var c in subs) c.Writer.TryComplete();
    }
}
