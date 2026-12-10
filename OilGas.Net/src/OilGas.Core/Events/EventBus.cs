using System.Collections.Concurrent;

namespace OilGas.Core.Events;

/// <summary>Marker interface for domain events (alarm raised, well shut-in, work order created, ...).</summary>
public interface IDomainEvent
{
    DateTimeOffset OccurredAt { get; }
}

/// <summary>Base record for domain events.</summary>
public abstract record DomainEvent : IDomainEvent
{
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Lightweight in-process, thread-safe publish/subscribe event bus.
/// Handlers subscribed to a base type or interface also receive derived events.
/// </summary>
public sealed class EventBus
{
    private readonly ConcurrentDictionary<Type, Handler[]> _handlers = new();

    public static EventBus Default { get; } = new();

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent =>
        Add(typeof(TEvent), new Handler(e => { handler((TEvent)e); return ValueTask.CompletedTask; }));

    public IDisposable Subscribe<TEvent>(Func<TEvent, ValueTask> handler) where TEvent : IDomainEvent =>
        Add(typeof(TEvent), new Handler(e => handler((TEvent)e)));

    public void Publish<TEvent>(TEvent evt) where TEvent : IDomainEvent
    {
        foreach (var h in Resolve(evt.GetType()))
        {
            var t = h.Invoke(evt);
            if (!t.IsCompletedSuccessfully) t.AsTask().GetAwaiter().GetResult();
        }
    }

    public async ValueTask PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default) where TEvent : IDomainEvent
    {
        foreach (var h in Resolve(evt.GetType()))
        {
            ct.ThrowIfCancellationRequested();
            await h.Invoke(evt).ConfigureAwait(false);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2070",
        Justification = "Only interfaces that handlers subscribed to (via Subscribe<T>) can match, and those are statically referenced and therefore preserved.")]
    private List<Handler> Resolve(Type eventType)
    {
        var result = new List<Handler>();
        for (var t = eventType; t is not null && t != typeof(object); t = t.BaseType)
            if (_handlers.TryGetValue(t, out var list)) result.AddRange(list);
        foreach (var i in eventType.GetInterfaces())
            if (_handlers.TryGetValue(i, out var list)) result.AddRange(list);
        return result;
    }

    private Subscription Add(Type t, Handler h)
    {
        _handlers.AddOrUpdate(t, _ => [h], (_, l) => [.. l, h]);
        return new Subscription(() => _handlers.AddOrUpdate(t, _ => [], (_, l) => [.. l.Where(x => !ReferenceEquals(x, h))]));
    }

    private sealed record Handler(Func<IDomainEvent, ValueTask> Invoke);

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
