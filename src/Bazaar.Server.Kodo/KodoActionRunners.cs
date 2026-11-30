using System.Text.Json;

namespace Bazaar.Server.Kodo;

/// <summary>One command for the sentinel, written as a small file in the sentinel's command folder.</summary>
public interface ISentinelCommandChannel
{
    /// <summary>Queues <paramref name="control"/> (<c>restart</c> or <c>rollback</c>) for the sentinel. Returns false when it cannot be written.</summary>
    bool TrySend(string control, string idempotencyKey);
}

/// <summary>
/// The command folder shared with the sentinel process (doc 46 sections 5.2 and 7.8). The server writes one file per command with a
/// temp-then-rename, so the sentinel never reads half a file; the file name is a random id and no part of the control or the request is a
/// path. The sentinel validates every file again and deletes it once handled.
/// </summary>
public sealed class FileSentinelCommandChannel(string dataDirectory, TimeProvider time) : ISentinelCommandChannel
{
    /// <summary>The folder inside the data directory.</summary>
    public const string FolderName = "kodo.sentinel.commands";

    /// <inheritdoc />
    public bool TrySend(string control, string idempotencyKey)
    {
        try
        {
            string folder = Path.Combine(Path.GetFullPath(dataDirectory), FolderName);
            Directory.CreateDirectory(folder);
            string name = Guid.NewGuid().ToString("N");
            string temp = Path.Combine(folder, name + ".tmp");
            string json = JsonSerializer.Serialize(new { control, idempotencyKey, at = time.GetUtcNow() });
            File.WriteAllText(temp, json);
            File.Move(temp, Path.Combine(folder, name + ".json"));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Restarts Kodo through the sentinel (doc 46 section 16.5, "restart host through the sentinel"). The sentinel stops the child and its run loop starts it again with the backoff schedule.</summary>
public sealed class SentinelRestartRunner(ISentinelCommandChannel channel) : IKodoActionRunner
{
    /// <inheritdoc />
    public string Control => "restart";

    /// <inheritdoc />
    public ValueTask<KodoActionResult> RunAsync(KodoActionRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(channel.TrySend("restart", request.IdempotencyKey)
            ? KodoActionResult.Handed("The sentinel was asked to restart Kodo.")
            : KodoActionResult.Failed("sentinel_unreachable", "The sentinel's command folder could not be written."));
}

/// <summary>Switches Kodo back to the previous verified slot through the sentinel (doc 46 sections 6.3 and 14.5). The sentinel refuses when there is no verified previous slot, and says so in its journal.</summary>
public sealed class SentinelRollbackRunner(ISentinelCommandChannel channel) : IKodoActionRunner
{
    /// <inheritdoc />
    public string Control => "rollback";

    /// <inheritdoc />
    public ValueTask<KodoActionResult> RunAsync(KodoActionRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(channel.TrySend("rollback", request.IdempotencyKey)
            ? KodoActionResult.Handed("The sentinel was asked to switch to the previous slot.")
            : KodoActionResult.Failed("sentinel_unreachable", "The sentinel's command folder could not be written."));
}

/// <summary>
/// A thing that can be cut off from the rest on the owner's say (doc 46 section 14.5, "isolate"). A module registers one for what it can
/// isolate, for example a Conduit path through its own disable method (section 21); Kodo never opens a connection or picks a route.
/// </summary>
public interface IKodoIsolationTarget
{
    /// <summary>A short stable name, shown in the audit.</summary>
    string Name { get; }

    /// <summary>Isolates it. Returns false when it could not.</summary>
    ValueTask<bool> IsolateAsync(CancellationToken cancellationToken);
}

/// <summary>Isolates every registered <see cref="IKodoIsolationTarget"/>. With none registered there is nothing to cut, and it says so instead of claiming success.</summary>
public sealed class IsolateRunner(IEnumerable<IKodoIsolationTarget> targets) : IKodoActionRunner
{
    /// <inheritdoc />
    public string Control => "isolate";

    /// <inheritdoc />
    public async ValueTask<KodoActionResult> RunAsync(KodoActionRequest request, CancellationToken cancellationToken)
    {
        IKodoIsolationTarget[] all = [.. targets];
        if (all.Length == 0)
        {
            return KodoActionResult.Failed("nothing_to_isolate", "No module has registered anything Kodo can isolate.");
        }

        List<string> failed = [];
        foreach (IKodoIsolationTarget target in all)
        {
            bool ok;
            try
            {
                ok = await target.IsolateAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or TimeoutException)
            {
                ok = false;
            }

            if (!ok)
            {
                failed.Add(target.Name);
            }
        }

        return failed.Count == 0
            ? KodoActionResult.Handed($"Isolated {all.Length} target(s).")
            : KodoActionResult.Failed("isolate_failed", "Could not isolate: " + string.Join(", ", failed));
    }
}

/// <summary>
/// Closes the active incident (doc 46 section 16.3: exit is never automatic and needs the exit control with step-up). The incident controller
/// owns the approval, through the Kodo approval gate, so the Responder does not ask a second time. With no controller or no active incident
/// there is nothing to close and it says so.
/// </summary>
public sealed class IncidentExitRunner(Cdax.Kodo.Incidents.IncidentController? controller) : IKodoActionRunner
{
    /// <inheritdoc />
    public string Control => "incidentExit";

    /// <inheritdoc />
    public bool OwnsApproval => true;

    /// <inheritdoc />
    public async ValueTask<KodoActionResult> RunAsync(KodoActionRequest request, CancellationToken cancellationToken)
    {
        if (controller is null)
        {
            return KodoActionResult.Failed("no_incident_support", "Incident handling is not set up on this server.");
        }

        Cdax.Kodo.Incidents.IncidentRecord? active = await controller.ActiveAsync(cancellationToken).ConfigureAwait(false);
        if (active is null)
        {
            return KodoActionResult.Failed("no_active_incident", "There is no open incident to close.");
        }

        Cdax.Kodo.Incidents.IncidentResult result = await controller.AdvanceAsync(
            new Cdax.Kodo.Incidents.IncidentAdvanceRequest(
                active.Id,
                Cdax.Kodo.Incidents.IncidentPhase.Closed,
                Cdax.Core.Principal.User("owner-" + request.Caller.Id.ToString("N")),
                "owner_exit",
                new HashSet<string>(StringComparer.Ordinal) { Cdax.Kodo.Responder.KodoControls.IncidentExit },
                null),
            cancellationToken).ConfigureAwait(false);

        return result switch
        {
            { Ok: true } => KodoActionResult.Handed("The incident was closed and the freeze lifted."),
            { Code: "approval_pending" } => KodoActionResult.AwaitingApproval("Waiting for the owner to approve closing the incident. Send the same request again after approving."),
            _ => KodoActionResult.Failed(result.Code, "The incident was not closed."),
        };
    }
}
