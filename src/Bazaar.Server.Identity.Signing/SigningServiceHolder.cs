using System.Text.Json;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Audit;
using Cdax.Identity.Signing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Signing;

/// <summary>
/// The key service the snapshot signers use. A host that registers its own <see cref="ISigningKeyService"/> wins. Otherwise the service is
/// built from the host KEK, a durable key store and the audit log, and only when all three are registered; with any missing it is null and
/// every signer refuses. An approval gate is optional: with none, rotation fails closed.
/// </summary>
internal sealed class SigningServiceHolder(ISigningKeyService? service)
{
    public ISigningKeyService? Service { get; } = service;

    private static OwnerSigningApprovalGate? OwnerGate(IServiceProvider sp) =>
        sp.GetService<IOwnerApprovalEnqueuer>() is { } enqueuer && sp.GetService<IApprovalStore>() is { } store
            ? new OwnerSigningApprovalGate(enqueuer, store, sp.GetService<TimeProvider>() ?? TimeProvider.System)
            : null;

    public static ISigningKeyService? TryBuild(IServiceProvider sp)
    {
        IKekProvider? kek;
        ISigningKeyStore? store;
        try
        {
            kek = sp.GetService<IKekProvider>();
            store = sp.GetService<ISigningKeyStore>();
        }
        catch (InvalidOperationException)
        {
            // A provider module is registered but cannot be built here (its database or key provider is not composed). That is the
            // same as it being absent: every signer refuses, and the host still starts (docs/design/BAZAAR-COMPONENTS.md section 4.3).
            return null;
        }

        var audit = sp.GetService<IAuditLog>();
        if (kek is null || store is null || audit is null)
        {
            return null;
        }

        return new SigningKeyService(
            [new EcdsaP256Engine()],
            new KekKeySealer(kek),
            store,
            new AuditLogSigningSink(audit),
            sp.GetService<ISigningApprovalGate>() ?? OwnerGate(sp),
            new SigningKeyOptions(),
            sp.GetService<TimeProvider>());
    }
}

/// <summary>Writes signing audit records to the install audit log (doc 15). Payload carries ids, fingerprints and the message digest, never key or message bytes.</summary>
public sealed class AuditLogSigningSink(IAuditLog log) : ISigningAuditSink
{
    /// <inheritdoc />
    public Task WriteAsync(SigningAuditRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            // Keys in ordinal order, so the stored canonical form never depends on writer order.
            w.WriteStartObject();
            w.WriteString("algorithm", record.Algorithm?.ToString());
            w.WriteString("digest", record.MessageDigest);
            w.WriteString("fingerprint", record.Fingerprint);
            w.WriteString("outcome", record.Outcome);
            w.WriteString("purpose", record.Purpose);
            w.WriteNumber("version", record.Version);
            w.WriteEndObject();
        }

        var payload = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        return log.AppendAsync(new AuditEntry(record.At, record.Actor, "identity.signing." + record.Operation.ToString().ToLowerInvariant(), payload), ct);
    }
}
