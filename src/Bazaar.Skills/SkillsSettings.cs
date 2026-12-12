using Cdax.Settings;

namespace Bazaar.Skills;

/// <summary>The skills settings (doc 99 section 3.6, PROPOSED). Install scope; the settings registry audits every change. Only keys this module reads are defined.</summary>
public static class SkillsSettings
{
    /// <summary><c>skills.enabled</c>: the module's switch. When false nothing is indexed and <c>skills.load</c> refuses.</summary>
    public static readonly SettingKey<bool> Enabled = new(
        "skills.enabled", true, SettingScope.Install, SettingRole.Operator,
        "Turns the skills module on. Off: no skill index, and skills.load refuses.");

    /// <summary><c>skills.max_skill_bytes</c>: total size ceiling of one skill folder. A placeholder default until real skills are measured.</summary>
    public static readonly SettingKey<int> MaxSkillBytes = new(
        "skills.max_skill_bytes", 262_144, SettingScope.Install, SettingRole.Operator,
        "Largest total size in bytes of one skill folder (1024 to 16777216).", validate: v => Range("skills.max_skill_bytes", v, 1024, 16_777_216));

    /// <summary><c>skills.max_file_bytes</c>: size ceiling of one file in a skill.</summary>
    public static readonly SettingKey<int> MaxFileBytes = new(
        "skills.max_file_bytes", 65_536, SettingScope.Install, SettingRole.Operator,
        "Largest size in bytes of one file in a skill (256 to 4194304).", validate: v => Range("skills.max_file_bytes", v, 256, 4_194_304));

    /// <summary><c>skills.max_files</c>: file count ceiling of one skill.</summary>
    public static readonly SettingKey<int> MaxFiles = new(
        "skills.max_files", 64, SettingScope.Install, SettingRole.Operator,
        "Most files in one skill (1 to 1024).", validate: v => Range("skills.max_files", v, 1, 1024));

    /// <summary><c>skills.index_max_entries</c>: how many skills one agent's context index lists.</summary>
    public static readonly SettingKey<int> IndexMaxEntries = new(
        "skills.index_max_entries", 50, SettingScope.Install, SettingRole.Operator,
        "Most skills listed in one agent's context index (1 to 500).", validate: v => Range("skills.index_max_entries", v, 1, 500));

    /// <summary><c>skills.allow_agent_authored</c>: false keeps agent-written skills out of review and approval.</summary>
    public static readonly SettingKey<bool> AllowAgentAuthored = new(
        "skills.allow_agent_authored", false, SettingScope.Install, SettingRole.Operator,
        "Lets agent-authored skills be reviewed and approved. Off by default: they stay quarantined.");

    /// <summary>Every skills setting key.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Enabled, MaxSkillBytes, MaxFileBytes, MaxFiles, IndexMaxEntries, AllowAgentAuthored];

    private static string? Range(string key, int value, int min, int max) =>
        value >= min && value <= max ? null : $"'{key}' must be between {min} and {max}; got {value}.";
}

/// <summary>The skills module's contribution to the settings registry. The host registers it.</summary>
public sealed class SkillsSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => SkillsSettings.All;
}

/// <summary>The settings values one operation uses.</summary>
public sealed record SkillSettingsSnapshot(bool Enabled, SkillCeilings Ceilings, int IndexMaxEntries, bool AllowAgentAuthored)
{
    /// <summary>The shipped defaults.</summary>
    public static SkillSettingsSnapshot Defaults { get; } = new(true, new SkillCeilings(), 50, false);
}

/// <summary>Supplies the current settings. Reads the settings registry when the host has one, else the shipped defaults.</summary>
public interface ISkillSettings
{
    /// <summary>The settings as they stand now.</summary>
    Task<SkillSettingsSnapshot> GetAsync(CancellationToken cancellationToken);
}

/// <summary>The shipped defaults, for a host with no settings registry and for tests.</summary>
public sealed class DefaultSkillSettings(SkillSettingsSnapshot? snapshot = null) : ISkillSettings
{
    /// <inheritdoc />
    public Task<SkillSettingsSnapshot> GetAsync(CancellationToken cancellationToken) => Task.FromResult(snapshot ?? SkillSettingsSnapshot.Defaults);
}

/// <summary>Reads the values from the settings registry (<see cref="ISettingStore"/>).</summary>
public sealed class RegistrySkillSettings(ISettingStore store) : ISkillSettings
{
    /// <inheritdoc />
    public async Task<SkillSettingsSnapshot> GetAsync(CancellationToken cancellationToken) => new(
        await store.GetAsync(SkillsSettings.Enabled, cancellationToken: cancellationToken).ConfigureAwait(false),
        new SkillCeilings(
            await store.GetAsync(SkillsSettings.MaxSkillBytes, cancellationToken: cancellationToken).ConfigureAwait(false),
            await store.GetAsync(SkillsSettings.MaxFileBytes, cancellationToken: cancellationToken).ConfigureAwait(false),
            await store.GetAsync(SkillsSettings.MaxFiles, cancellationToken: cancellationToken).ConfigureAwait(false)),
        await store.GetAsync(SkillsSettings.IndexMaxEntries, cancellationToken: cancellationToken).ConfigureAwait(false),
        await store.GetAsync(SkillsSettings.AllowAgentAuthored, cancellationToken: cancellationToken).ConfigureAwait(false));
}
