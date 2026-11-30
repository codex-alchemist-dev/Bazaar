using Cdax.Settings;

namespace Bazaar.Server.Mail.ScamBait;

/// <summary>Reads the protocol's install-level switch: <c>security.scam_mail.protocol_enabled</c> (doc 15, owned there).</summary>
public interface IBaitEnabledSource
{
    /// <summary>True only when the owner turned the protocol on through the risk wizard. False by default.</summary>
    Task<bool> IsEnabledAsync(CancellationToken ct);
}

/// <summary>Reads the dated acknowledgement the risk wizard records in the audit log when the protocol is enabled (doc 22).</summary>
public interface IBaitAcknowledgementSource
{
    /// <summary>When the acknowledgement was given, or null when there is none.</summary>
    Task<DateTimeOffset?> GetAcknowledgedAtAsync(CancellationToken ct);
}

/// <summary>
/// The optional scam-baiting protocol as a service (doc 22, "Scam-baiting protocol"). It wraps <see cref="BaitProtocolGate"/> with the
/// setting and the acknowledgement. Only the bait path calls it. The quarantine path never does: scam mail is held whether the
/// protocol is on or off, and the Mail project does not reference this module.
/// </summary>
public interface IBaitProtocolService
{
    /// <summary>True when the protocol is enabled and acknowledged. The bait path checks this before it does anything.</summary>
    Task<bool> IsActiveAsync(CancellationToken ct);

    /// <summary>Decides one reply with the current setting and acknowledgement. Never sends and never writes content.</summary>
    Task<BaitProtocolGate.Verdict> EvaluateReplyAsync(BaitProtocolGate.ReplyRequest request, CancellationToken ct);
}

/// <summary>The default <see cref="IBaitProtocolService"/>.</summary>
public sealed class BaitProtocolService(IBaitEnabledSource enabled, IBaitAcknowledgementSource acknowledgement) : IBaitProtocolService
{
    /// <inheritdoc />
    public async Task<bool> IsActiveAsync(CancellationToken ct)
    {
        var settings = await ReadAsync(ct).ConfigureAwait(false);
        return settings.ProtocolEnabled && settings.AcknowledgedAt is not null;
    }

    /// <inheritdoc />
    public async Task<BaitProtocolGate.Verdict> EvaluateReplyAsync(BaitProtocolGate.ReplyRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return BaitProtocolGate.Evaluate(await ReadAsync(ct).ConfigureAwait(false), request);
    }

    private async Task<BaitProtocolGate.BaitSettings> ReadAsync(CancellationToken ct)
    {
        if (!await enabled.IsEnabledAsync(ct).ConfigureAwait(false))
        {
            // Off: the acknowledgement is not even read.
            return BaitProtocolGate.BaitSettings.Default;
        }

        return new BaitProtocolGate.BaitSettings(true, await acknowledgement.GetAcknowledgedAtAsync(ct).ConfigureAwait(false));
    }
}

/// <summary>Reads the switch from the settings store. The registry row (doc 15) is authoritative; this key only names it.</summary>
public sealed class SettingStoreBaitEnabledSource(ISettingStore settings) : IBaitEnabledSource
{
    /// <summary>The registry key name, owned by doc 15.</summary>
    public const string SettingName = "security.scam_mail.protocol_enabled";

    private static readonly SettingKey<bool> _key = new(
        SettingName, false, SettingScope.Install, SettingRole.Operator | SettingRole.Owner,
        "Whether the Nigerian Prince Protocol is enabled (risk wizard). Owned by doc 15.");

    /// <inheritdoc />
    public Task<bool> IsEnabledAsync(CancellationToken ct) => settings.GetAsync(_key, string.Empty, ct);
}

/// <summary>The default acknowledgement source: none recorded, so the protocol stays blocked until an audit-backed source is composed.</summary>
public sealed class NoBaitAcknowledgementSource : IBaitAcknowledgementSource
{
    /// <inheritdoc />
    public Task<DateTimeOffset?> GetAcknowledgedAtAsync(CancellationToken ct) => Task.FromResult<DateTimeOffset?>(null);
}
