using System.Diagnostics;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Services;

/// <summary>A finished run.</summary>
public sealed record SampleRun(Sample Sample, SampleArguments Arguments, SampleResult Result, double Milliseconds);

/// <summary>
/// Runs samples on the thread pool, never on the UI thread, and keeps recent results: samples are deterministic, so going
/// back to a sample or to earlier inputs shows the answer at once.
/// </summary>
public static class SampleRunner
{
    private const int Capacity = 24;
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, (Task<SampleRun> Run, long Used)> Recent = [];
    private static long _clock;

    public static Task<SampleRun> RunAsync(Sample sample, SampleArguments arguments)
    {
        string key = sample.Id + "?" + string.Join('&', arguments.Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => v.Key + "=" + v.Value));
        lock (Gate)
        {
            _clock++;
            if (Recent.TryGetValue(key, out var hit) && !hit.Run.IsFaulted && !hit.Run.IsCanceled)
            {
                Recent[key] = (hit.Run, _clock);
                return hit.Run;
            }
            if (Recent.Count >= Capacity) Recent.Remove(Recent.MinBy(r => r.Value.Used).Key);
            var run = Task.Run(() =>
            {
                long start = Stopwatch.GetTimestamp();
                var result = sample.Run(arguments);
                return new SampleRun(sample, arguments, result, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            });
            Recent[key] = (run, _clock);
            return run;
        }
    }
}
