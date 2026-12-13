using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.GitLab;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity;

/// <summary>
/// The default secret grant for the Identity component (doc 14): installation scope, names that start with <c>github-app.</c>
/// (read purpose <c>github-app.read</c>), <c>gitlab-token.</c> (read purpose <c>gitlab-token.read</c>) or <c>signing-key.</c> (read purpose <c>signing-key.read</c>), and <c>secrets.manage</c> for writes. Every other request goes to the operator's policy unchanged, so this
/// cannot be used to read any other secret.
/// </summary>
public sealed class IdentitySecretPolicy(ISecretPolicy inner) : ISecretPolicy
{
    /// <summary>Name prefix of the access-token signing key secrets (<c>SecretStoreSigningKeyStore</c>).</summary>
    public const string SigningKeyNamePrefix = "signing-key.";

    /// <summary>Read purpose of the signing key secrets.</summary>
    public const string SigningKeyReadPurpose = "signing-key.read";

    /// <inheritdoc />
    public Task<bool> AllowsAsync(string component, SecretScope scope, SecretName? name, SecretPurpose purpose, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(purpose);
        if (component == SecretStoreGitHubAppKeyStore.Component
            && scope.Key == SecretScope.Installation.Key
            && name is not null
            && ((name.Value.StartsWith(SecretStoreGitHubAppKeyStore.NamePrefix, StringComparison.Ordinal) && purpose.Value == SecretStoreGitHubAppKeyStore.ReadPurposeValue)
                || (name.Value.StartsWith(SigningKeyNamePrefix, StringComparison.Ordinal) && purpose.Value == SigningKeyReadPurpose)
                || (name.Value.StartsWith(SecretStoreGitLabKeyStore.NamePrefix, StringComparison.Ordinal) && purpose.Value == SecretStoreGitLabKeyStore.ReadPurposeValue)
                || ((name.Value.StartsWith(SecretStoreGitHubAppKeyStore.NamePrefix, StringComparison.Ordinal) || name.Value.StartsWith(SigningKeyNamePrefix, StringComparison.Ordinal) || name.Value.StartsWith(SecretStoreGitLabKeyStore.NamePrefix, StringComparison.Ordinal)) && purpose.Value == SecretPurposes.Manage.Value)))
        {
            return Task.FromResult(true);
        }

        return inner.AllowsAsync(component, scope, name, purpose, ct);
    }
}

/// <summary>Registration of <see cref="IdentitySecretPolicy"/>.</summary>
public static class IdentitySecretPolicyServiceCollectionExtensions
{
    /// <summary>
    /// Wraps the registered <see cref="ISecretPolicy"/> in <see cref="IdentitySecretPolicy"/>. The host registers its policy before
    /// components run; with none registered the wrapper sits over a deny-all policy.
    /// </summary>
    public static IServiceCollection AddIdentitySecretGrant(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(ISecretPolicy));
        if (existing is not null)
        {
            services.Remove(existing);
        }

        services.AddSingleton<ISecretPolicy>(sp =>
        {
            ISecretPolicy inner = existing switch
            {
                null => new DenyAll(),
                { ImplementationInstance: ISecretPolicy instance } => instance,
                { ImplementationFactory: { } factory } => (ISecretPolicy)factory(sp),
                { ImplementationType: { } type } => (ISecretPolicy)ActivatorUtilities.CreateInstance(sp, type),
                _ => new DenyAll(),
            };
            return new IdentitySecretPolicy(inner);
        });
        return services;
    }

    private sealed class DenyAll : ISecretPolicy
    {
        public Task<bool> AllowsAsync(string component, SecretScope scope, SecretName? name, SecretPurpose purpose, CancellationToken ct) => Task.FromResult(false);
    }
}
