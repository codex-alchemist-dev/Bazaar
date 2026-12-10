using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Bazaar.Soak;

/// <summary>One probe: a thing the soak asked the server to do, and what happened.</summary>
public sealed record ProbeResult(string Kind, int Lane, string Id, DateTimeOffset Started, double? AckSeconds, double? DoneSeconds, int SendRetries, string Outcome, string Detail);

/// <summary>Collects probe results, writes them as JSON lines as they finish, and renders the summary.</summary>
public sealed class Ledger(string path)
{
    private readonly ConcurrentQueue<ProbeResult> _results = new();
    private readonly object _gate = new();

    public IReadOnlyCollection<ProbeResult> Results => _results.ToArray();

    public void Add(ProbeResult result)
    {
        _results.Enqueue(result);
        lock (_gate)
        {
            File.AppendAllText(path, JsonSerializer.Serialize(result) + "\n");
        }
    }

    public string Summarize()
    {
        var sb = new StringBuilder();
        foreach (var kind in _results.Select(r => r.Kind).Distinct().Order(StringComparer.Ordinal))
        {
            var all = _results.Where(r => r.Kind == kind).ToArray();
            var ok = all.Where(r => r.Outcome == "ok").ToArray();
            var latencies = ok.Select(r => r.DoneSeconds ?? 0).Order().ToArray();
            sb.AppendLine(CultureInfo.InvariantCulture, $"{kind}: {all.Length} probes, {ok.Length} ok, {all.Count(r => r.Outcome == "timeout")} timed out, {all.Count(r => r.Outcome == "send_failed")} never sent, {all.Count(r => r.Outcome == "unfinished")} unfinished, {all.Sum(r => r.SendRetries)} send retries");
            if (latencies.Length > 0)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  latency s: p50={Pct(latencies, 0.5):F1} p95={Pct(latencies, 0.95):F1} p99={Pct(latencies, 0.99):F1} max={latencies[^1]:F1}");
            }

            foreach (var bad in all.Where(r => r.Outcome != "ok").Take(15))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {bad.Outcome} lane {bad.Lane} {bad.Id} started {bad.Started:HH:mm:ss}: {bad.Detail}");
            }
        }

        return sb.ToString();
    }

    private static double Pct(double[] sorted, double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
}
