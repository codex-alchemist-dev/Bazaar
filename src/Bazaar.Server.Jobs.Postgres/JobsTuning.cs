using Cdax.Jobs;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Jobs;

/// <summary>
/// Operator tuning of the job poller (weekly audit Y12, docs/design/03 "Background jobs"). Under <c>Bazaar:Jobs</c>:
/// <c>MaxConcurrency</c> (jobs at once, default 4), <c>HandlerTimeoutMinutes</c> (default 30; 0 for no limit), and per job kind under
/// <c>Kinds:&lt;kind&gt;</c>: <c>MaxConcurrency</c> (at most that many of the kind run at once) and <c>TimeoutSeconds</c>.
/// </summary>
/// <remarks>
/// A kind at its own cap makes the worker that claimed another job of that kind wait for a slot, so it holds one of the poller's workers while it waits;
/// the poller cannot yet claim by kind (that is a Module.Jobs change). Keep a kind cap below <c>MaxConcurrency</c>.
/// </remarks>
public sealed class JobsTuning
{
    /// <summary>The default number of jobs run at once. The library default is 1, which lets one slow job delay every other.</summary>
    public const int DefaultMaxConcurrency = 4;

    /// <summary>Jobs run at the same time.</summary>
    public int MaxConcurrency { get; init; } = DefaultMaxConcurrency;

    /// <summary>The longest a handler without its own limit may run. Null is no limit.</summary>
    public TimeSpan? HandlerTimeout { get; init; } = new JobPollerOptions().DefaultHandlerTimeout;

    /// <summary>Per-kind limits.</summary>
    public IReadOnlyDictionary<string, KindLimit> Kinds { get; init; } = new Dictionary<string, KindLimit>(StringComparer.Ordinal);

    /// <summary>The limits of one job kind. Null leaves the value as the handler declares it.</summary>
    public sealed record KindLimit(int? MaxConcurrency, TimeSpan? Timeout);

    /// <summary>Reads the section. A value that cannot work throws at startup.</summary>
    public static JobsTuning From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection("Bazaar:Jobs");
        var concurrency = section.GetValue<int?>("MaxConcurrency") ?? DefaultMaxConcurrency;
        Require(concurrency >= 1, "Bazaar:Jobs:MaxConcurrency must be at least 1.");
        var minutes = section.GetValue<double?>("HandlerTimeoutMinutes");
        TimeSpan? timeout = new JobPollerOptions().DefaultHandlerTimeout;
        if (minutes is { } m)
        {
            Require(m >= 0, "Bazaar:Jobs:HandlerTimeoutMinutes must not be negative.");
            timeout = m == 0 ? null : TimeSpan.FromMinutes(m);
        }

        var kinds = new Dictionary<string, KindLimit>(StringComparer.Ordinal);
        foreach (var kind in section.GetSection("Kinds").GetChildren())
        {
            var cap = kind.GetValue<int?>("MaxConcurrency");
            var seconds = kind.GetValue<double?>("TimeoutSeconds");
            Require(cap is null or >= 1, $"Bazaar:Jobs:Kinds:{kind.Key}:MaxConcurrency must be at least 1.");
            Require(seconds is null or > 0, $"Bazaar:Jobs:Kinds:{kind.Key}:TimeoutSeconds must be positive.");
            kinds[kind.Key] = new KindLimit(cap, seconds is { } s ? TimeSpan.FromSeconds(s) : null);
        }

        return new JobsTuning { MaxConcurrency = concurrency, HandlerTimeout = timeout, Kinds = kinds };
    }

    /// <summary>The poller options for these settings, keeping the other values of <paramref name="baseline"/>.</summary>
    public JobPollerOptions Apply(JobPollerOptions baseline) => baseline with { MaxConcurrency = MaxConcurrency, DefaultHandlerTimeout = HandlerTimeout };

    /// <summary>Wraps the handlers that have a per-kind limit; the others pass through unchanged.</summary>
    public IEnumerable<IJobHandler> Wrap(IEnumerable<IJobHandler> handlers) =>
        handlers.Select(h => Kinds.TryGetValue(h.Kind, out var limit) ? new LimitedJobHandler(h, limit) : h);

    private static void Require(bool ok, string message)
    {
        if (!ok)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class LimitedJobHandler(IJobHandler inner, KindLimit limit) : IJobHandler
    {
        private readonly SemaphoreSlim? _slots = limit.MaxConcurrency is { } n ? new SemaphoreSlim(n, n) : null;

        public string Kind => inner.Kind;

        public TimeSpan? Timeout => limit.Timeout ?? inner.Timeout;

        public async Task HandleAsync(JobRecord job, CancellationToken ct)
        {
            if (_slots is null)
            {
                await inner.HandleAsync(job, ct).ConfigureAwait(false);
                return;
            }

            await _slots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await inner.HandleAsync(job, ct).ConfigureAwait(false);
            }
            finally
            {
                _slots.Release();
            }
        }
    }
}
