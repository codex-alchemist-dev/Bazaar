using Cdax.Settings;

namespace Bazaar.Server.ValueLabels;

/// <summary>The value-label setting (doc 15 "Value labels", PROPOSED). Install scope; the registry audits every change.</summary>
public static class ValueLabelSettings
{
    /// <summary><c>security.value_labels.mode</c>: <c>off</c>, <c>shadow</c> (default) or <c>enforce</c>. Setting <c>enforce</c> needs owner approval.</summary>
    public static readonly SettingKey<string> Mode = new(
        "security.value_labels.mode", "shadow", SettingScope.Install, SettingRole.Operator,
        "Per-value label check on high-impact tool arguments: off, shadow (audit and count only) or enforce. off does not loosen the session taint gate.",
        validate: Check,
        requiresApprovalFor: v => v == "enforce");

    /// <summary>Every key of this module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Mode];

    /// <summary>Parses the wire text; null when it is none of the three.</summary>
    public static ValueLabelMode? Parse(string? wire) => wire switch
    {
        "off" => ValueLabelMode.Off,
        "shadow" => ValueLabelMode.Shadow,
        "enforce" => ValueLabelMode.Enforce,
        _ => null,
    };

    private static string? Check(string value) =>
        Parse(value) is null ? $"'security.value_labels.mode' must be off, shadow or enforce; got '{value}'." : null;
}

/// <summary>The module's contribution to the settings registry.</summary>
public sealed class ValueLabelSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => ValueLabelSettings.All;
}

/// <summary>Reads the mode from the settings registry; a failed read keeps the last good value, else shadow.</summary>
public sealed class SettingStoreValueLabelModeSource(ISettingStore store) : IValueLabelModeSource
{
    private volatile int _last = (int)ValueLabelMode.Shadow;

    /// <inheritdoc />
    public async ValueTask<ValueLabelMode> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            var mode = ValueLabelSettings.Parse(await store.GetAsync(ValueLabelSettings.Mode, cancellationToken: cancellationToken).ConfigureAwait(false));
            if (mode is { } m)
            {
                _last = (int)m;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep the last good value.
        }

        return (ValueLabelMode)_last;
    }
}

/// <summary>A fixed mode, for installs with no settings store and for tests.</summary>
public sealed class StaticValueLabelModeSource(ValueLabelMode mode) : IValueLabelModeSource
{
    /// <inheritdoc />
    public ValueTask<ValueLabelMode> GetAsync(CancellationToken cancellationToken) => ValueTask.FromResult(mode);
}
