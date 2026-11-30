using System.Text.Json.Serialization;
using Bazaar.Server.Settings;
using Cdax.Settings;

namespace Bazaar.Server.Souls.Retirement;

/// <summary>How long a retired agent's VM child disks are kept (doc 07 <c>soul.retirement.vm_retention</c>). Wire form keeps the hyphens.</summary>
public enum SoulVmRetention
{
    /// <summary>Kept until the owner confirms deletion. The most protective choice and the default.</summary>
    [JsonStringEnumMemberName("until-owner-confirms")]
    UntilOwnerConfirms,

    /// <summary>Deleted when <c>soul.retirement.vm_retention_days</c> have passed.</summary>
    [JsonStringEnumMemberName("days")]
    Days,
}

/// <summary>The <c>soul.retirement.*</c> settings (doc 07 "Retirement", PROPOSED). Install scope, set by the operator.</summary>
public static class SoulRetirementSettings
{
    /// <summary>Whether a retired agent's VM child disks wait for the owner or for a number of days.</summary>
    public static readonly SettingKey<SoulVmRetention> VmRetention = new(
        "soul.retirement.vm_retention", SoulVmRetention.UntilOwnerConfirms, SettingScope.Install, SettingRole.Operator,
        "How long a retired agent's VM child disks are kept: until-owner-confirms (the default) or days. " +
        "Change needs approval: owner [PROPOSED].");

    /// <summary>The hold in days when <see cref="VmRetention"/> is <c>days</c>.</summary>
    public static readonly SettingKey<int> VmRetentionDays = new(
        "soul.retirement.vm_retention_days", 30, SettingScope.Install, SettingRole.Operator,
        "Days a retired agent's VM child disks are kept when soul.retirement.vm_retention is days, from 1 to 3650.",
        validate: days => days is >= 1 and <= 3650 ? null : $"must be from 1 to 3650; got {days}.");

    /// <summary>Every <c>soul.retirement.*</c> key.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [VmRetention, VmRetentionDays];
}

/// <summary>The Souls module's contribution to the settings registry. The host composes it with the built-in keys.</summary>
public sealed class SoulRetirementSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => SoulRetirementSettings.All;
}

/// <summary>Reads the retention from the settings store.</summary>
public sealed class SettingsVmRetentionPolicy(ISettingStore settings) : IVmRetentionPolicy
{
    /// <inheritdoc />
    public async Task<VmRetention> GetAsync(CancellationToken cancellationToken)
    {
        var mode = await settings.GetAsync(SoulRetirementSettings.VmRetention, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (mode == SoulVmRetention.UntilOwnerConfirms)
            return VmRetention.Default;
        var days = await settings.GetAsync(SoulRetirementSettings.VmRetentionDays, cancellationToken: cancellationToken).ConfigureAwait(false);
        return new VmRetention(false, TimeSpan.FromDays(days));
    }
}

/// <summary>The retention used when no settings store is composed: the most protective, kept until the owner confirms.</summary>
public sealed class DefaultVmRetentionPolicy : IVmRetentionPolicy
{
    /// <inheritdoc />
    public Task<VmRetention> GetAsync(CancellationToken cancellationToken) => Task.FromResult(VmRetention.Default);
}
