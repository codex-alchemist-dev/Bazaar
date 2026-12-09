using Cdax.Settings;

namespace Bazaar.Server.Portability.Personal;

/// <summary>
/// <c>portability.export.allow_plaintext_personal</c> (doc 44 section 4.6, doc 76 section 5.5). Install scope, owner-changed, off by default.
/// Turning it on loosens a privacy default, so the change needs the owner's approval. The name is a literal here, as the settings doc
/// coverage check reads names from source.
/// </summary>
public static class PersonalExportSettings
{
    /// <summary>Whether an owner session may ask for decrypted personal fields in an export.</summary>
    public static readonly SettingKey<bool> AllowPlaintextPersonal = new(
        "portability.export.allow_plaintext_personal", false, SettingScope.Install, SettingRole.Owner,
        "Lets the owner's interactive session ask for decrypted personal fields in an export. Off by default: exports carry ciphertext only. Turning it on needs the owner's approval; erasure cannot recall a plaintext copy.",
        ApprovalTier.Tier2,
        requiresApprovalFor: value => value);

    /// <summary>Every setting of the module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [AllowPlaintextPersonal];
}

/// <summary>The module's contribution to the settings registry (doc 03).</summary>
public sealed class PersonalExportSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => PersonalExportSettings.All;
}

/// <summary>
/// <see cref="IPersonalExportSettings"/> over the settings store. A store that throws (for example an invalid stored value) fails the
/// export closed: the exception is not caught here, so plaintext is never allowed by accident.
/// </summary>
public sealed class SettingStorePersonalExportSettings(ISettingStore store) : IPersonalExportSettings
{
    /// <inheritdoc />
    public Task<bool> AllowPlaintextPersonalAsync(CancellationToken ct) =>
        store.GetAsync(PersonalExportSettings.AllowPlaintextPersonal, cancellationToken: ct);
}
