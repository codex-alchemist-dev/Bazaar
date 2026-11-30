using System.Globalization;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Gateway.FreeLlmApi;

/// <summary>
/// The FreeLLMAPI guided-setup acknowledgements as a registry setting (doc 05, guided setup step 2: "each acknowledged and stored
/// with a timestamp"). Each entry is <c>warning-id=ISO-8601 timestamp</c>. The settings store audits every change, so the record is
/// durable and attributable. It holds no secret.
/// </summary>
public static class FreeLlmApiSettings
{
    /// <summary>The key. Install scope, changed by the operator.</summary>
    public static readonly SettingKey<IReadOnlyList<string>> WarningAcknowledgements = new(
        "gateway.freellmapi.warning_acknowledgements", [], SettingScope.Install, SettingRole.Operator,
        "FreeLLMAPI guided-setup warnings the operator acknowledged, each as warning-id=timestamp.",
        validate: CheckEntries);

    /// <summary>Every key this module registers.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [WarningAcknowledgements];

    private static string? CheckEntries(IReadOnlyList<string> entries) =>
        entries.All(entry => FreeLlmApiAcknowledgementEntry.TryParse(entry, out _, out _))
            ? null
            : "each entry must be warning-id=ISO-8601 timestamp.";
}

/// <summary>Registers <see cref="FreeLlmApiSettings"/> with the settings registry.</summary>
public sealed class FreeLlmApiSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => FreeLlmApiSettings.All;
}

internal static class FreeLlmApiAcknowledgementEntry
{
    public static string Format(string warningId, DateTimeOffset at) =>
        warningId + "=" + at.ToString("O", CultureInfo.InvariantCulture);

    public static bool TryParse(string entry, out string warningId, out DateTimeOffset at)
    {
        warningId = string.Empty;
        at = default;
        var split = entry.IndexOf('=', StringComparison.Ordinal);
        if (split <= 0)
        {
            return false;
        }

        warningId = entry[..split];
        return DateTimeOffset.TryParse(entry[(split + 1)..], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out at);
    }
}

/// <summary>
/// The durable <see cref="IWarningAcknowledgementStore"/>: acknowledgements live in the setting
/// <see cref="FreeLlmApiSettings.WarningAcknowledgements"/>, so they survive a restart. The first timestamp for an id is kept.
/// </summary>
public sealed class SettingsWarningAcknowledgementStore(ISettingStore settings) : IWarningAcknowledgementStore, IDisposable
{
    /// <summary>The settings actor that records guided-setup acknowledgements.</summary>
    public const string ActorId = "freellmapi-guided-setup";

    private static readonly SettingActor _actor = new(Principal.Service(ActorId), SettingRole.Operator);

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <inheritdoc />
    public async ValueTask<DateTimeOffset?> GetAsync(string warningId, CancellationToken cancellationToken)
    {
        var entries = await settings.GetAsync(FreeLlmApiSettings.WarningAcknowledgements, cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var entry in entries)
        {
            if (FreeLlmApiAcknowledgementEntry.TryParse(entry, out var id, out var at) && string.Equals(id, warningId, StringComparison.Ordinal))
            {
                return at;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async ValueTask RecordAsync(string warningId, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await settings.GetAsync(FreeLlmApiSettings.WarningAcknowledgements, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (entries.Any(entry => FreeLlmApiAcknowledgementEntry.TryParse(entry, out var id, out _) && string.Equals(id, warningId, StringComparison.Ordinal)))
            {
                return;
            }

            IReadOnlyList<string> next = [.. entries, FreeLlmApiAcknowledgementEntry.Format(warningId, acknowledgedAt)];
            var result = await settings.SetAsync(FreeLlmApiSettings.WarningAcknowledgements, next, _actor, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (result.Outcome != SettingWriteOutcome.Accepted)
            {
                throw new InvalidOperationException("The acknowledgement was not stored: " + result.Reason);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}
