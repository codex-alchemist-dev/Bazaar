namespace Bazaar.Server.Settings;

/// <summary>
/// Read-only view of the stored install-scope setting values, by key name. A key with no stored row is absent (the default
/// applies). Nothing here writes; writes go through <c>ISettingStore</c>, which audits them.
/// </summary>
public interface IInstallSettingValues
{
    /// <summary>Every stored install-scope value as JSON text, keyed by setting name.</summary>
    Task<IReadOnlyDictionary<string, string>> ReadAllAsync(CancellationToken cancellationToken = default);
}
