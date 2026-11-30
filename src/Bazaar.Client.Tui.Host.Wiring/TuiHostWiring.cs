using Bazaar.Client.Tui.Dashboard;

namespace Bazaar.Client.Tui.Host;

/// <summary>What Ops mode runs on: the ports, the sign-in, the crash journal, and whether an owner exists. Disposing it closes the database.</summary>
public sealed class OpsWiring(OpsPorts ports, OpsSignIn signIn, IOpsCrashJournal crashes, Func<CancellationToken, Task<bool>> ownerExists, IAsyncDisposable? owner = null, OpsWritePorts? writes = null)
    : IAsyncDisposable
{
    public OpsPorts Ports => ports;

    /// <summary>The write ports that have an owning operation; the rest stay null and their actions report unavailable.</summary>
    public OpsWritePorts Writes => writes ?? new OpsWritePorts();

    public OpsSignIn SignIn => signIn;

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
