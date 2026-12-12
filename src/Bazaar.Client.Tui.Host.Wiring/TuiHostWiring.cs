using Bazaar.Roles.Abstractions;
using Bazaar.Server.WebAdmin;
using Bazaar.Client.Tui.Dashboard;

namespace Bazaar.Client.Tui.Host;

/// <summary>What Ops mode runs on: the ports, the sign-in, the crash journal, and whether an owner exists. Disposing it closes the database.</summary>
public sealed class OpsWiring(OpsPorts ports, OpsSignIn signIn, IOpsCrashJournal crashes, Func<CancellationToken, Task<bool>> ownerExists, IAsyncDisposable? owner = null, OpsWritePorts? writes = null, IPermissionChecker? permissions = null, IAdminAudit? audit = null)
    : IAsyncDisposable
{
    public OpsPorts Ports => ports;

    /// <summary>The write ports that have an owning operation; the rest stay null and their actions report unavailable.</summary>
    public OpsWritePorts Writes => writes ?? new OpsWritePorts();

    public OpsSignIn SignIn => signIn;

    /// <summary>The roles check the write actions run before every action (doc 58 section 3). Null means no check is wired and every action is refused.</summary>
    public IPermissionChecker? Permissions => permissions;

    /// <summary>The audit writer the write actions append to before they call a port (fail closed). Null disables the write actions.</summary>
    public IAdminAudit? Audit => audit;

    /// <summary>The write actions over these pieces and a prompt widget set, or null when no audit writer is wired (an action must never run unaudited).</summary>
    public OpsActions? ActionsFor(IPromptWidgets widgets) =>
        audit is null ? null : new OpsActions(ports, Writes, permissions, audit, signIn, widgets);

    public IOpsCrashJournal Crashes => crashes;

    public Task<bool> OwnerExistsAsync(CancellationToken ct) => ownerExists(ct);

    public ValueTask DisposeAsync() => owner?.DisposeAsync() ?? ValueTask.CompletedTask;
}

/// <summary>
/// The seam between the program and the server's pieces, so the command line is tested without a database. The real implementation is
/// <see cref="ServerTuiWiring"/>. The installer's pieces (the apply gate) live in the installer program, not here.
/// </summary>
public interface ITuiHostWiring
{
    /// <summary>The Ops pieces, or null when the server database cannot be reached (no connection reference, or it does not answer).</summary>
    Task<OpsWiring?> OpenOpsAsync(IReadOnlyDictionary<string, string?> variables, CancellationToken ct);
}
