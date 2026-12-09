using System.Text.Json;
using Bazaar.Host.Database;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// The server's half of the Kodo slot-switch lock handoff (doc 46 section 6.3, PROPOSED option B; owner chose B on 2026-12-08). The sentinel starts the
/// candidate slot while the old slot still serves. The candidate waits up to <see cref="Wait"/> for the instance lock instead of refusing at once, and
/// the old slot is asked, through a request file, to stop gracefully. The lock is released only when the old process has stopped its work and exited, so
/// two hosts never run against one database. The sentinel gives these settings in the child's environment; a host started any other way gets none.
/// </summary>
/// <param name="Wait">How long a refused lock is retried at startup. Zero (the default) keeps the one-shot refusal.</param>
/// <param name="Directory">The folder the sentinel drops handoff requests into, or null when not supervised by a sentinel.</param>
/// <param name="Slot">The slot this process runs from, so a request meant for another slot is ignored.</param>
public sealed record InstanceLockHandoff(TimeSpan Wait, string? Directory, string? Slot)
{
    /// <summary>The environment variable that holds the wait, in seconds.</summary>
    public const string WaitVariable = "KODO_HANDOFF_WAIT_SECONDS";

    /// <summary>The environment variable that names the handoff folder.</summary>
    public const string DirectoryVariable = "KODO_HANDOFF_DIR";

    /// <summary>The environment variable that names the slot (shared with the sentinel).</summary>
    public const string SlotVariable = "KODO_SLOT";

    /// <summary>The ceiling of the wait, in seconds. A setting can shorten it, never lengthen it.</summary>
    public const int MaxWaitSeconds = 300;

    /// <summary>The request file name inside the handoff folder.</summary>
    public const string RequestFileName = "request.json";

    /// <summary>The delay between two attempts to take the lock while waiting.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>Reads the handoff settings from configuration (environment variables included).</summary>
    public static InstanceLockHandoff FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var seconds = int.TryParse(configuration[WaitVariable], out var parsed) ? Math.Clamp(parsed, 0, MaxWaitSeconds) : 0;
        var directory = configuration[DirectoryVariable];
        var slot = configuration[SlotVariable];
        return new InstanceLockHandoff(
            TimeSpan.FromSeconds(seconds),
            string.IsNullOrWhiteSpace(directory) ? null : directory,
            string.IsNullOrWhiteSpace(slot) ? null : slot);
    }

    /// <summary>Takes the lock, retrying for <paramref name="wait"/> when another instance holds it. A zero wait is one attempt.</summary>
    public static async Task<bool> AcquireAsync(IInstanceLock instanceLock, TimeSpan wait, TimeProvider time, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instanceLock);
        ArgumentNullException.ThrowIfNull(time);
        if (await instanceLock.TryAcquireAsync(ct))
        {
            return true;
        }

        var deadline = time.GetUtcNow() + wait;
        while (time.GetUtcNow() < deadline)
        {
            await Task.Delay(RetryDelay, time, ct);
            if (await instanceLock.TryAcquireAsync(ct))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when the file is a handoff request for <paramref name="slot"/> that is newer than this process. A request for another slot, a request
    /// that is not a small JSON object, or one written before this process started (a leftover) is not obeyed.
    /// </summary>
    public static bool IsRequestForThisProcess(string path, string? slot, DateTimeOffset processStartedAt)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > 1024 || info.LastWriteTimeUtc < processStartedAt.UtcDateTime)
            {
                return false;
            }

            // Share write and delete so the sentinel can rewrite the request while this poll has it open (on Windows a read that
            // allows only readers makes the writer fail with a sharing violation).
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("slot", out var s)
                && s.ValueKind == JsonValueKind.String
                && slot is not null
                && string.Equals(s.GetString(), slot, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }
}

/// <summary>
/// Watches the sentinel's handoff folder. When a request names this process's slot it stops the host gracefully with exit code 0: workers stop first,
/// and the instance lock is released when the process disposes it, so the candidate can take it only after this one has stopped doing work.
/// </summary>
public sealed partial class HandoffRequestWatcher(
    InstanceLockHandoff handoff,
    HostState state,
    HostExitCode exitCode,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<HandoffRequestWatcher> logger) : BackgroundService
{
    private static readonly TimeSpan _poll = TimeSpan.FromMilliseconds(250);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (handoff.Directory is null || handoff.Slot is null)
        {
            return;
        }

        var path = Path.Combine(handoff.Directory, InstanceLockHandoff.RequestFileName);
        var startedAt = state.StartedAt;
        using var timer = new PeriodicTimer(_poll, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (!InstanceLockHandoff.IsRequestForThisProcess(path, handoff.Slot, startedAt))
                {
                    continue;
                }

                LogRequested(logger, handoff.Slot);
                exitCode.Value = 0;
                lifetime.StopApplication();
                return;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The sentinel asked slot {Slot} to hand the instance lock to the next slot; stopping gracefully.")]
    private static partial void LogRequested(ILogger logger, string slot);
}
