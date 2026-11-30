using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.HardwareProbe;

/// <summary>The audit kinds this module writes (doc 74 section 11). The actor text is the canonical <see cref="Principal"/> form.</summary>
public static class HardwareAuditKinds
{
    /// <summary>A profile was recorded.</summary>
    public const string ProfileRecorded = "hardware.profile.recorded";

    /// <summary>A client profile upload was refused because it did not match the connection's device.</summary>
    public const string UploadDenied = "hardware.upload.denied";

    /// <summary>Drift was detected.</summary>
    public const string DriftDetected = "hardware.drift.detected";

    /// <summary>An owner or operator asked for a re-detect.</summary>
    public const string RedetectRequested = "hardware.redetect.requested";

    /// <summary>An axis tier override was set or cleared.</summary>
    public const string TierOverrideSet = "hardware.tier.override_set";

    /// <summary>Report import consent changed.</summary>
    public const string ReportImportConsent = "hardware.report_import.consent";
}

/// <summary>Writes audit entries with a JSON payload of plain fields. No content, no paths, no serials.</summary>
internal sealed class HardwareAudit(IAuditLog? log, TimeProvider clock)
{
    public async Task WriteAsync(Principal actor, string kind, Action<Utf8JsonWriter> fields, CancellationToken ct)
    {
        if (log is null)
        {
            return;
        }

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            fields(w);
            w.WriteEndObject();
        }

        await log.AppendAsync(new AuditEntry(clock.GetUtcNow(), actor.ToString(), kind, Encoding.UTF8.GetString(stream.ToArray())), ct).ConfigureAwait(false);
    }
}
