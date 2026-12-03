using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Web.Services;

/// <summary>A finished run.</summary>
/// <param name="Result">Blocks to show.</param>
/// <param name="Milliseconds">Time the sample took.</param>
public sealed record SampleRun(SampleResult Result, double Milliseconds);

/// <summary>
/// Runs samples off the UI thread, a few at a time, and remembers recent results. Samples are deterministic, so a result is
/// identified by the sample and its arguments; file downloads of an evicted result simply run the sample again.
/// </summary>
public sealed class SampleRunner(ILogger<SampleRunner> logger)
{
    private const int Capacity = 48;
    private readonly SemaphoreSlim _slots = new(Math.Max(2, System.Environment.ProcessorCount / 2));
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (Task<SampleRun> Run, long Used)> _recent = [];
    private long _clock;

    /// <summary>Result of the sample for the given arguments, from memory if it ran recently.</summary>
    public Task<SampleRun> RunAsync(Sample sample, SampleArguments arguments)
    {
        string key = sample.Id + Query(arguments);
        lock (_gate)
        {
            _clock++;
            if (_recent.TryGetValue(key, out var hit) && !hit.Run.IsFaulted)
            {
                _recent[key] = (hit.Run, _clock);
                return hit.Run;
            }
            if (_recent.Count >= Capacity) _recent.Remove(_recent.MinBy(r => r.Value.Used).Key);
            var run = ExecuteAsync(sample, arguments);
            _recent[key] = (run, _clock);
            return run;
        }
    }

    /// <summary>Arguments as a query string, for result URLs.</summary>
    public static string Query(SampleArguments arguments) =>
        arguments.Values.Count == 0 ? "" : "?" + string.Join('&', arguments.Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={Uri.EscapeDataString(v.Value)}"));

    private async Task<SampleRun> ExecuteAsync(Sample sample, SampleArguments arguments)
    {
        await _slots.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                var result = sample.Run(arguments);
                return new SampleRun(result, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Sample {Sample} failed with {Arguments}", sample.Id, Query(arguments));
            throw;
        }
        finally
        {
            _slots.Release();
        }
    }
}
