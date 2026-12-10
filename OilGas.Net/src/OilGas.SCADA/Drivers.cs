using System.Collections.Concurrent;

namespace OilGas.SCADA;

/// <summary>
/// Common contract for SCADA field drivers (Modbus, MQTT, OPC UA, DNP3 adapters, simulators).
/// Addresses are driver specific strings.
/// </summary>
public interface IScadaDriver : IAsyncDisposable
{
    /// <summary>Unique driver name referenced by <see cref="Tag.DriverName"/>.</summary>
    string Name { get; }
    bool IsConnected { get; }
    ValueTask ConnectAsync(CancellationToken ct = default);
    ValueTask DisconnectAsync(CancellationToken ct = default);
    /// <summary>Read one address. The returned <see cref="TagValue.Tag"/> is the address.</summary>
    ValueTask<TagValue> ReadAsync(string address, CancellationToken ct = default);
    /// <summary>Read several addresses (drivers may optimise into block reads).</summary>
    ValueTask<IReadOnlyList<TagValue>> ReadManyAsync(IReadOnlyList<string> addresses, CancellationToken ct = default);
    ValueTask WriteAsync(string address, double value, CancellationToken ct = default);
    /// <summary>
    /// Subscribe to value updates for an address. Push-capable drivers (MQTT, OPC UA) notify on arrival;
    /// poll-based drivers notify whenever the address is read (e.g. by <see cref="ScadaScanner"/>).
    /// </summary>
    IDisposable Subscribe(string address, Action<TagValue> callback);
}

/// <summary>Base class implementing subscription bookkeeping and default ReadMany.</summary>
public abstract class ScadaDriverBase : IScadaDriver
{
    private readonly ConcurrentDictionary<string, Action<TagValue>[]> _subs = new(StringComparer.OrdinalIgnoreCase);

    protected ScadaDriverBase(string name) => Name = name;

    public string Name { get; }
    public abstract bool IsConnected { get; }
    public abstract ValueTask ConnectAsync(CancellationToken ct = default);
    public abstract ValueTask DisconnectAsync(CancellationToken ct = default);
    public abstract ValueTask<TagValue> ReadAsync(string address, CancellationToken ct = default);
    public abstract ValueTask WriteAsync(string address, double value, CancellationToken ct = default);

    public virtual async ValueTask<IReadOnlyList<TagValue>> ReadManyAsync(IReadOnlyList<string> addresses, CancellationToken ct = default)
    {
        var result = new TagValue[addresses.Count];
        for (int i = 0; i < result.Length; i++)
        {
            try { result[i] = await ReadAsync(addresses[i], ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { result[i] = new TagValue(addresses[i], double.NaN, DateTime.UtcNow, Core.Data.Quality.Bad); }
        }
        return result;
    }

    public IDisposable Subscribe(string address, Action<TagValue> callback)
    {
        _subs.AddOrUpdate(address, _ => [callback], (_, a) => [.. a, callback]);
        OnSubscribed(address);
        return new Unsubscriber(() => _subs.AddOrUpdate(address, _ => [], (_, a) => Array.FindAll(a, x => !ReferenceEquals(x, callback))));
    }

    /// <summary>Hook for push drivers (e.g. issue an MQTT SUBSCRIBE).</summary>
    protected virtual void OnSubscribed(string address) { }

    /// <summary>Notify subscribers of an address.</summary>
    protected void Notify(in TagValue value)
    {
        if (_subs.TryGetValue(value.Tag, out var list))
            foreach (var cb in list) cb(value);
    }

    protected bool HasSubscribers(string address) => _subs.TryGetValue(address, out var l) && l.Length > 0;

    public virtual async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    private sealed class Unsubscriber(Action a) : IDisposable
    {
        private Action? _a = a;
        public void Dispose() => Interlocked.Exchange(ref _a, null)?.Invoke();
    }
}

/// <summary>Disposable that runs an action once.</summary>
internal sealed class ActionDisposable(Action a) : IDisposable
{
    private Action? _a = a;
    public void Dispose() => Interlocked.Exchange(ref _a, null)?.Invoke();
}
