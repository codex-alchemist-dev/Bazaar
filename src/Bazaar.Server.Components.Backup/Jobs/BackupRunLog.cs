using Bazaar.Degradation;
using Cdax.Backup;

namespace Bazaar.Server.Components.Backup.Jobs;

/// <summary>Records runs for the status card and alerts. The durable one is the Postgres log (doc 33 "Durable run log").</summary>
public interface IBackupRunLog
{
    void Record(BackupRun run);

    IReadOnlyList<BackupRun> Recent(int count);
}

/// <summary>A test fake: no composition registers it. A process-local run log; it forgets on restart.</summary>
public sealed class InMemoryBackupRunLog : IBackupRunLog
{
    private readonly object _gate = new();
    private readonly List<BackupRun> _runs = [];

    public void Record(BackupRun run)
    {
        lock (_gate)
        {
            _runs.RemoveAll(r => r.RunId == run.RunId);
            _runs.Add(run);
        }
    }

    public IReadOnlyList<BackupRun> Recent(int count)
    {
        lock (_gate)
        {
            return _runs.OrderByDescending(r => r.StartedAt).Take(count).ToList();
        }
    }
}

/// <summary>
/// The default run log with no database (doc 33 "Durable run log"): it refuses to record, so no run history is ever kept only in process
/// memory, and it reads nothing. Health names the missing database until the Postgres provider replaces it.
/// </summary>
public sealed class UnavailableBackupRunLog(DegradedPart part) : IBackupRunLog
{
    public void Record(BackupRun run) => throw new PartUnavailableException(part);

    public IReadOnlyList<BackupRun> Recent(int count) => [];
}
