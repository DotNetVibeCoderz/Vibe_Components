using OilGas.AssetManagement;
using OilGas.Gallery.Shared;
using OilGas.Visualization;

namespace OilGas.FieldApp.Services;

/// <summary>
/// The app's connection to the field. Today it drives the in-process <see cref="LiveField"/>
/// (OilGas.DigitalTwin <c>DemoOilfield</c>: SCADA simulator → alarms → historian → twin → work orders); a production
/// deployment would replace it with a client of the plant historian / twin API behind the same members.
/// </summary>
public sealed class FieldService : IAsyncDisposable
{
    private readonly LiveField _live = new(wellCount: 4, seed: 7);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private Task? _warm;

    /// <summary>Raised (on a background thread) after every simulation step with a fresh frame.</summary>
    public event Action<LiveFrame>? Updated;

    public LiveFrame? Latest { get; private set; }
    public int WellCount => _live.WellCount;
    public LiveField Live => _live;

    /// <summary>Warm up (10 simulated minutes) once and start stepping 60 s of field time every <paramref name="period"/>.</summary>
    public Task StartAsync(TimeSpan period)
    {
        _warm ??= Task.Run(async () =>
        {
            await _live.WarmUpAsync(TimeSpan.FromMinutes(10));
            Publish();
        });
        _loop ??= Task.Run(async () =>
        {
            await _warm;
            using var timer = new PeriodicTimer(period);
            try
            {
                while (await timer.WaitForNextTickAsync(_cts.Token))
                    if (await _live.StepAsync(TimeSpan.FromSeconds(60))) Publish();
            }
            catch (OperationCanceledException) { }
        });
        return _warm;
    }

    private void Publish()
    {
        Latest = _live.Frame(TimeSpan.FromMinutes(30));
        Updated?.Invoke(Latest);
    }

    public void Refresh() => Publish();

    public bool Acknowledge(string alarmId)
    {
        bool ok = _live.Field.Alarms.Acknowledge(alarmId, "field-operator");
        Publish();
        return ok;
    }

    public void AcknowledgeAll()
    {
        _live.AcknowledgeAll();
        Publish();
    }

    public double Value(string tag) => _live.Field.Twin.State.Value(tag);

    public DateTime Now => _live.Field.SimulationTime;

    /// <summary>Historian trends for one well (last <paramref name="window"/>), as OilGas.Visualization charts.</summary>
    public IReadOnlyList<Chart> WellTrends(string well, TimeSpan window)
    {
        var to = _live.Field.SimulationTime;
        var from = to - window;
        Chart Trend(string title, string unit, params (string Tag, string Label)[] tags)
        {
            var c = new Chart { Title = title, XAxis = new Axis("Minutes ago"), YAxis = new Axis(unit), Height = 220 };
            foreach (var (tag, label) in tags)
            {
                OilGas.Core.Data.Sample[] s;
                try { s = _live.Field.Historian.ReadPlot(tag, from, to, 200); }
                catch (KeyNotFoundException) { continue; }
                if (s.Length > 0)
                    c.Add(new Series(label, s.Select(x => -(to - x.Time).TotalMinutes).ToArray(), s.Select(x => x.Value).ToArray()) { StrokeWidth = 2 });
            }
            return c;
        }
        return
        [
            Trend("Wellhead pressure", "psi", ($"{well}.WHP", "WHP")),
            Trend("Oil rate", "bbl/d", ($"{well}.QO", "Oil"), ($"{well}.QW", "Water")),
            Trend("ESP motor current", "A", ($"{well}.ESP.AMPS", "Amps")),
            Trend("ESP vibration", "mm/s", ($"{well}.ESP.VIB", "Vibration")),
        ];
    }

    /// <summary>Raise a corrective work order through OilGas.AssetManagement for an abnormal round reading.</summary>
    public WorkOrder CreateWorkOrder(string assetId, string title, string description, bool critical)
    {
        var wo = _live.Field.WorkOrders.Create(assetId, title, WorkOrderType.Corrective,
            critical ? WorkOrderPriority.High : WorkOrderPriority.Medium, createdAt: _live.Field.SimulationTime,
            dueDate: _live.Field.SimulationTime.AddDays(critical ? 1 : 7), description: description, source: "operator-round",
            estimatedHours: critical ? 4 : 2);
        Publish();
        return wo;
    }

    public IReadOnlyList<WorkOrder> RoundWorkOrders() =>
        _live.Field.WorkOrders.All.Where(w => w.Source == "operator-round").OrderByDescending(w => w.CreatedAt).ToList();

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) { try { await _loop; } catch { /* shutting down */ } }
        await _live.DisposeAsync();
    }
}
