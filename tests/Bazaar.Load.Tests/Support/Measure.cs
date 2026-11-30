using System.Diagnostics;

namespace Bazaar.Load.Tests.Support;

/// <summary>Latency samples with percentiles. Thread safe.</summary>
public sealed class LatencySamples
{
    private readonly Lock _gate = new();
    private readonly List<double> _ms = [];

    /// <summary>Records one sample.</summary>
    public void Add(TimeSpan elapsed)
    {
        lock (_gate)
            _ms.Add(elapsed.TotalMilliseconds);
    }

    /// <summary>Samples taken.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
                return _ms.Count;
        }
    }

    /// <summary>The <paramref name="p"/> percentile (0 to 1) in milliseconds; 0 when empty.</summary>
    public double Percentile(double p)
    {
        double[] sorted;
        lock (_gate)
            sorted = [.. _ms.Order()];
        if (sorted.Length == 0)
            return 0;
        var index = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    /// <summary>One line for the test output.</summary>
    public string Summary(string name) =>
        $"{name}: n={Count} p50={Percentile(0.5):F1}ms p99={Percentile(0.99):F1}ms max={Percentile(1):F1}ms";
}

/// <summary>Managed memory growth across a run.</summary>
public sealed class MemoryWatch
{
    private readonly long _before;

    private MemoryWatch() => _before = Settle();

    /// <summary>Takes the baseline after a full collection.</summary>
    public static MemoryWatch Start() => new();

    /// <summary>Managed bytes now (after a full collection) minus the baseline.</summary>
    public long GrowthBytes() => Settle() - _before;

    /// <summary>Growth in MiB.</summary>
    public double GrowthMib() => GrowthBytes() / 1024.0 / 1024.0;

    private static long Settle()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        return GC.GetTotalMemory(true);
    }
}

/// <summary>Small helpers shared by the load tests.</summary>
public static class Probe
{
    /// <summary>Polls <paramref name="condition"/> until true or the deadline passes; true when it held.</summary>
    public static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan within, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < within)
        {
            if (condition())
                return true;
            await Task.Delay(10, ct);
        }

        return condition();
    }
}
