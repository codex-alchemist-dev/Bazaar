using Cdax.Settings;

namespace Bazaar.Server.ResourceLedger;

/// <summary>The thresholds the live diagnostic classifies with (doc 74 section 7.3). The shipped defaults come from <see cref="LedgerSettings"/>.</summary>
public sealed record DiagnosticTuning
{
    /// <summary>Median wall time below which an operation is too short to classify.</summary>
    public const double NegligibleWallMs = 1.0;

    /// <summary>Samples kept per operation.</summary>
    public int WindowSize { get; init; } = LedgerSettings.DiagWindowSize.Default;

    /// <summary>Fewest samples before a class is decided.</summary>
    public int MinSamples { get; init; } = LedgerSettings.DiagMinSamples.Default;

    /// <summary>CPU over wall at or above which an operation is CPU-bound.</summary>
    public double CpuBoundRatio { get; init; } = (double)LedgerSettings.DiagCpuBoundRatio.Default;

    /// <summary>Waiting share at or above which an operation is IO or network bound.</summary>
    public double WaitingRatio { get; init; } = (double)LedgerSettings.DiagWaitingRatio.Default;

    /// <summary>Median wall time at or above which waiting is network rather than local IO.</summary>
    public double NetworkLatencyMs { get; init; } = LedgerSettings.DiagNetworkLatencyMs.Default;

    /// <summary>Median memory growth at or above which an operation is memory-bound.</summary>
    public double MemoryBoundRssMb { get; init; } = LedgerSettings.DiagMemoryBoundRssMb.Default;
}

/// <summary>Holds the current tuning, refreshed from settings by the ledger's background worker. A read never blocks and never fails.</summary>
public sealed class DiagnosticTuningSource
{
    private volatile DiagnosticTuning _current = new();

    /// <summary>The tuning in force.</summary>
    public DiagnosticTuning Current => _current;

    /// <summary>Replaces the tuning.</summary>
    public void Set(DiagnosticTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        _current = tuning;
    }

    /// <summary>Reads the settings. A setting that cannot be read keeps its default.</summary>
    public async Task RefreshAsync(ISettingStore? settings, CancellationToken ct)
    {
        _current = new DiagnosticTuning
        {
            WindowSize = await ReadAsync(settings, LedgerSettings.DiagWindowSize, ct).ConfigureAwait(false),
            MinSamples = await ReadAsync(settings, LedgerSettings.DiagMinSamples, ct).ConfigureAwait(false),
            CpuBoundRatio = (double)await ReadAsync(settings, LedgerSettings.DiagCpuBoundRatio, ct).ConfigureAwait(false),
            WaitingRatio = (double)await ReadAsync(settings, LedgerSettings.DiagWaitingRatio, ct).ConfigureAwait(false),
            NetworkLatencyMs = await ReadAsync(settings, LedgerSettings.DiagNetworkLatencyMs, ct).ConfigureAwait(false),
            MemoryBoundRssMb = await ReadAsync(settings, LedgerSettings.DiagMemoryBoundRssMb, ct).ConfigureAwait(false),
        };
    }

    private static async Task<T> ReadAsync<T>(ISettingStore? settings, SettingKey<T> key, CancellationToken ct)
    {
        try
        {
            return settings is null ? key.Default : await settings.GetAsync(key, string.Empty, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidSettingValueException or InvalidOperationException)
        {
            return key.Default;
        }
    }
}

/// <summary>
/// The live diagnostic (doc 74 section 7): a ring of samples per (service, operation), classified on their median so one cold start
/// cannot reclassify an operation, compared with a declared baseline. Fewer samples than the minimum is Indeterminate, never a guess.
/// <see cref="Record"/> never throws: a hot path must not fail because its measurement did.
/// </summary>
public sealed class LiveDiagnostic(DiagnosticTuningSource? tuning = null) : IDiagnosticSink, IDiagnosticReader, IDiagnosticBaselines
{
    private readonly DiagnosticTuningSource _tuning = tuning ?? new DiagnosticTuningSource();
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Service, string Operation), Ring> _rings = [];
    private readonly Dictionary<(string Service, string Operation), WorkloadClass> _baselines = [];

    /// <inheritdoc />
    public void Record(DiagnosticSample sample)
    {
        try
        {
            if (sample is null || string.IsNullOrWhiteSpace(sample.Service) || string.IsNullOrWhiteSpace(sample.Operation)
                || !double.IsFinite(sample.WallMs) || !double.IsFinite(sample.CpuMs) || !double.IsFinite(sample.RssDeltaMb))
            {
                return;
            }

            var window = Math.Max(1, _tuning.Current.WindowSize);
            lock (_gate)
            {
                var key = (sample.Service, sample.Operation);
                if (!_rings.TryGetValue(key, out var ring))
                {
                    ring = new Ring();
                    _rings[key] = ring;
                }

                ring.Add(sample, window);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Recording is best effort by contract.
        }
    }

    /// <inheritdoc />
    public void Register(string service, string operation, WorkloadClass expected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        lock (_gate)
        {
            _baselines[(service, operation)] = expected;
        }
    }

    /// <inheritdoc />
    public DiagnosticFinding Finding(string service, string operation)
    {
        var key = (service, operation);
        double[][] columns;
        WorkloadClass? baseline;
        lock (_gate)
        {
            baseline = _baselines.TryGetValue(key, out var b) ? b : null;
            columns = _rings.TryGetValue(key, out var ring) ? ring.Snapshot() : [[], [], []];
        }

        return Build(service, operation, baseline, columns, _tuning.Current);
    }

    /// <inheritdoc />
    public IReadOnlyList<DiagnosticFinding> Findings()
    {
        List<(string Service, string Operation)> keys;
        lock (_gate)
        {
            keys = [.. _rings.Keys.Union(_baselines.Keys).OrderBy(k => k.Service, StringComparer.Ordinal).ThenBy(k => k.Operation, StringComparer.Ordinal)];
        }

        return [.. keys.Select(k => Finding(k.Service, k.Operation))];
    }

    /// <summary>Classifies the three medians. Pure, so the tests can drive it directly.</summary>
    public static WorkloadClass Classify(double wallMs, double cpuMs, double rssMb, int count, DiagnosticTuning t)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (count < t.MinSamples)
        {
            return WorkloadClass.Indeterminate;
        }

        if (wallMs < DiagnosticTuning.NegligibleWallMs && rssMb < t.MemoryBoundRssMb)
        {
            return WorkloadClass.Negligible;
        }

        if (rssMb >= t.MemoryBoundRssMb)
        {
            return WorkloadClass.MemoryBound;
        }

        var cpuShare = wallMs <= 0 ? 0 : Math.Min(1.0, cpuMs / wallMs);
        if (cpuShare >= t.CpuBoundRatio)
        {
            return WorkloadClass.CpuBound;
        }

        if (1.0 - cpuShare >= t.WaitingRatio)
        {
            return wallMs >= t.NetworkLatencyMs ? WorkloadClass.NetworkBound : WorkloadClass.IoBound;
        }

        return WorkloadClass.Indeterminate;
    }

    private static DiagnosticFinding Build(string service, string operation, WorkloadClass? baseline, double[][] columns, DiagnosticTuning t)
    {
        var count = columns[0].Length;
        var observed = count == 0
            ? WorkloadClass.Indeterminate
            : Classify(Median(columns[0]), Median(columns[1]), Median(columns[2]), count, t);
        var expected = baseline ?? WorkloadClass.Indeterminate;
        var degraded = baseline is not null && observed != WorkloadClass.Indeterminate && observed != baseline;
        var detail = baseline is null
            ? "No baseline declared."
            : observed == WorkloadClass.Indeterminate
                ? $"Fewer than {t.MinSamples} samples or no clear class."
                : degraded ? $"Expected {baseline}, observed {observed}." : "As declared.";
        return new DiagnosticFinding(service, operation, expected, observed, count, degraded, detail);
    }

    private static double Median(double[] values)
    {
        if (values.Length == 0)
        {
            return 0;
        }

        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    private sealed class Ring
    {
        private readonly List<DiagnosticSample> _items = [];

        public void Add(DiagnosticSample sample, int window)
        {
            _items.Add(sample);
            if (_items.Count > window)
            {
                _items.RemoveRange(0, _items.Count - window);
            }
        }

        public double[][] Snapshot() =>
        [
            [.. _items.Select(i => i.WallMs)],
            [.. _items.Select(i => i.CpuMs)],
            [.. _items.Select(i => i.RssDeltaMb)],
        ];
    }
}
