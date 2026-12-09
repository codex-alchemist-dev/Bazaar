using Bazaar.Secrets;

namespace Bazaar.Server.VmEgress.CredentialInjection;

/// <summary>
/// Grants exactly one secret read on top of the inner policy: the egress injection component reading an agent-scoped
/// <c>credential.&lt;id&gt;</c> secret for the purpose <c>egress.inject</c>. Every other request goes to the inner policy unchanged.
/// </summary>
public sealed class InjectionSecretPolicy(ISecretPolicy inner) : ISecretPolicy
{
    private const string _namePrefix = "credential.";

    /// <inheritdoc />
    public Task<bool> AllowsAsync(string component, SecretScope scope, SecretName? name, SecretPurpose purpose, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return IsInjectionRead(component, scope, name, purpose) ? Task.FromResult(true) : inner.AllowsAsync(component, scope, name, purpose, ct);
    }

    private static bool IsInjectionRead(string component, SecretScope scope, SecretName? name, SecretPurpose purpose)
    {
        if (component != LeaseInjectionCredentialSource.Component || purpose.Value != LeaseInjectionCredentialSource.PurposeValue
            || scope.Agent is null || name is null || !name.Value.StartsWith(_namePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var hex = name.Value.AsSpan(_namePrefix.Length);
        return hex.Length == 32 && hex.ToString().All(char.IsAsciiHexDigitLower);
    }
}
