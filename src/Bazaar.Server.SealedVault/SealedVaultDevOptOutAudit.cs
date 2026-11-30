using Bazaar.Server.SealedStorage;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.SealedVault;

/// <summary>Audits the Development opt-out at every start: a Vault that holds Soul charters and agent memory runs unsealed (doc 61). If the entry cannot be written the start fails, because an opt-out that is not audited is not allowed.</summary>
public sealed class SealedVaultDevOptOutAudit(ISealAuditSink audit, TimeProvider clock) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) =>
        audit.RecordAsync(
            new SealAuditEvent(clock.GetUtcNow(), SealedVaultComponent.DevOptOutAuditKind, "vault", null, "The Vault is NOT sealed: the Development opt-out is set. Not for real data."),
            cancellationToken).AsTask();

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
