using Bazaar.Server.Hive.Abstractions;

namespace Bazaar.Server.Hive;

/// <summary>
/// Source of the nightly Hive batch (docs/design/25-company-systems-knowledge.md, Hive Mind: "nightly batch of new eligible
/// lessons"). Each request is a lesson with its target project and source text, ready for <see cref="HiveCopyService.SubmitAsync"/>,
/// which still applies every rule (kind, tier, taint, grant, sanitizer, review window).
/// </summary>
/// <remarks>
/// The enumerator of new eligible lessons is not built yet. The shipped default is <see cref="NoHiveCandidateSource"/>, so the nightly
/// job runs its release sweep and submits nothing until a later change registers a real source.
/// </remarks>
public interface IHiveCandidateSource
{
    /// <summary>The lessons to submit on this run. Returning a lesson again is safe: the runner and the ledger both skip duplicates.</summary>
    Task<IReadOnlyList<HiveCopyRequest>> ListNewEligibleAsync(CancellationToken ct);
}

/// <summary>
/// The shipped <see cref="IHiveCandidateSource"/>: no lessons. This is the seam for the lesson enumerator; it is not a feature.
/// </summary>
public sealed class NoHiveCandidateSource : IHiveCandidateSource
{
    /// <inheritdoc />
    public Task<IReadOnlyList<HiveCopyRequest>> ListNewEligibleAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<HiveCopyRequest>>([]);
}

/// <summary>Schedule of the Hive batch job. The default is a 24-hour cadence (nightly); the doc does not fix the hour.</summary>
/// <param name="Interval">Time between runs. Never below <see cref="MinInterval"/> or above <see cref="MaxInterval"/>.</param>
public sealed record HiveBatchOptions(TimeSpan Interval)
{
    /// <summary>The shortest allowed interval, so a typo cannot turn the batch into a busy loop.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(1);

    /// <summary>The longest allowed interval.</summary>
    public static readonly TimeSpan MaxInterval = TimeSpan.FromDays(7);

    /// <summary>Nightly: every 24 hours.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromHours(24);

    /// <summary>The default schedule: every 24 hours.</summary>
    public static HiveBatchOptions Default { get; } = new(DefaultInterval);
}

/// <summary>What one batch run did.</summary>
/// <param name="Skipped">True when another run was still in progress, so this run did nothing.</param>
/// <param name="Submitted">How many <see cref="HiveCopyService.SubmitAsync"/> calls the run made.</param>
/// <param name="Held">How many submissions were held for the review window or an owner approval.</param>
/// <param name="Released">Outcomes of the release sweep (<see cref="HiveCopyService.ReleaseDueAsync"/>).</param>
public sealed record HiveBatchRun(bool Skipped, int Submitted, int Held, IReadOnlyList<HiveCopyOutcome> Released)
{
    /// <summary>The result of a run that found another one in progress.</summary>
    public static HiveBatchRun Overlapped { get; } = new(true, 0, 0, []);
}

/// <summary>
/// One nightly batch: submits each new eligible lesson from <see cref="IHiveCandidateSource"/> through
/// <see cref="HiveCopyService.SubmitAsync"/>, then runs the release sweep. It never writes a copy itself.
/// </summary>
/// <remarks>
/// Single-flight: a run that starts while another is in progress returns <see cref="HiveBatchRun.Overlapped"/> at once. The
/// in-memory set remembers the lessons this process already held or copied, so the same lesson is submitted once per process.
/// A lesson that was refused (for example, no grant yet) is submitted again on the next run, because a grant may appear later. After a
/// restart the set is empty, and the copy service's duplicate check against the ledger refuses anything already held or copied.
/// </remarks>
public sealed class HiveBatchRunner(HiveCopyService copies, IHiveCandidateSource candidates)
{
    private readonly HiveCopyService _copies = copies ?? throw new ArgumentNullException(nameof(copies));
    private readonly IHiveCandidateSource _candidates = candidates ?? throw new ArgumentNullException(nameof(candidates));
    private readonly HashSet<(string Origin, string Note, HiveKind Kind, string Target)> _handled = [];
    private int _running;

    /// <summary>Runs the batch once, unless another run is in progress.</summary>
    public async Task<HiveBatchRun> RunOnceAsync(CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return HiveBatchRun.Overlapped;
        }

        try
        {
            var submitted = 0;
            var held = 0;
            foreach (var request in await _candidates.ListNewEligibleAsync(ct).ConfigureAwait(false))
            {
                var lesson = request.Lesson;
                var key = (lesson.OriginProject, lesson.OriginNote, lesson.Kind, request.TargetProject);
                if (_handled.Contains(key))
                {
                    continue;
                }

                var outcome = await _copies.SubmitAsync(request, ct).ConfigureAwait(false);
                submitted++;
                if (outcome.Status == HiveCopyStatus.Held)
                {
                    held++;
                    _handled.Add(key);
                }
                else if (outcome.Status == HiveCopyStatus.Copied)
                {
                    _handled.Add(key);
                }
            }

            var released = await _copies.ReleaseDueAsync(ct).ConfigureAwait(false);
            return new HiveBatchRun(false, submitted, held, released);
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }
}
