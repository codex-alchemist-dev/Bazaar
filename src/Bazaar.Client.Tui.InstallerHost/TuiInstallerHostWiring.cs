using Bazaar.Admin.Composition;
using Bazaar.Client.Tui.Host;
using Cdax.Setup;

namespace Bazaar.Client.Tui.InstallerHost;

/// <summary>What the installer applies through: the gate (open only when the durable audit store is reachable). Disposing it closes the database.</summary>
public sealed class InstallWiring(ICliApplyGate gate, IAsyncDisposable? owner = null) : IAsyncDisposable
{
    public ICliApplyGate Gate => gate;

    public ValueTask DisposeAsync() => owner?.DisposeAsync() ?? ValueTask.CompletedTask;
}

/// <summary>
/// The seam between the installer program and the server's pieces, so its command line is tested without a database. The real
/// implementation is <see cref="ServerInstallerWiring"/>.
/// </summary>
public interface ITuiInstallerHostWiring
{
    /// <summary>
    /// The owner check, opened the same way the resident program opens its pieces (<see cref="OpsWiring.OwnerExistsAsync"/>). Null when
    /// the database cannot be reached.
    /// </summary>
    Task<OpsWiring?> OpenOwnerCheckAsync(IReadOnlyDictionary<string, string?> variables, CancellationToken ct);

    Task<InstallWiring> OpenInstallAsync(IReadOnlyDictionary<string, string?> variables, CancellationToken ct);
}

/// <summary>The real installer wiring: the same composition root as the resident program for the owner check, and the apply gate for the install.</summary>
public sealed class ServerInstallerWiring : ITuiInstallerHostWiring
{
    private readonly ServerTuiWiring _server = new();

    public Task<OpsWiring?> OpenOwnerCheckAsync(IReadOnlyDictionary<string, string?> variables, CancellationToken ct) =>
        _server.OpenOpsAsync(variables, ct);

    public async Task<InstallWiring> OpenInstallAsync(IReadOnlyDictionary<string, string?> variables, CancellationToken ct)
    {
        var gate = await PostgresApplyGate.FromEnvironmentAsync(variables, ct).ConfigureAwait(false);
        return new InstallWiring(gate, gate);
    }
}
