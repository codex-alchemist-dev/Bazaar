using System.Text.Json;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.CredentialBroker;

/// <summary>Writes the broker's audit entries. Payloads hold ids and reasons, never a secret value.</summary>
internal sealed class BrokerAuditor(IAuditLog log, TimeProvider time)
{
    internal const string Actor = "credential-broker";
    internal const string Issued = "credential.lease.issued";
    internal const string Refused = "credential.lease.refused";
    internal const string Revoked = "credential.lease.revoked";
    internal const string SettingClamped = "credential.broker.setting_clamped";
    internal const string RotationStarted = "credential.rotation.started";
    internal const string RotationRetired = "credential.rotation.retired";
    internal const string RotationFailed = "credential.rotation.failed";

    /// <summary>Appends one entry. Exceptions reach the caller, which decides whether the failure blocks the action.</summary>
    internal Task WriteAsync(string kind, Action<Utf8JsonWriter> fields, CancellationToken ct)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            fields(w);
            w.WriteEndObject();
        }

        return log.AppendAsync(new AuditEntry(time.GetUtcNow(), Actor, kind, System.Text.Encoding.UTF8.GetString(stream.ToArray())), ct);
    }

    /// <summary>Appends one entry and swallows a failure (for refusals and revokes, which must still take effect).</summary>
    internal async Task TryWriteAsync(string kind, Action<Utf8JsonWriter> fields, CancellationToken ct)
    {
        try
        {
            await WriteAsync(kind, fields, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // The refusal or revocation stands whether or not its record could be written.
        }
    }
}
