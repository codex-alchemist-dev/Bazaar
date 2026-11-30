using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity;

/// <summary>
/// The default secret grant for the Identity component (doc 14): installation scope, names that start with <c>github-app.</c>, purposes
/// <c>secrets.manage</c> (write) and <c>github-app.read</c>. Every other request goes to the operator's policy unchanged, so this
/// cannot be used to read any other secret.
/// </summary>
public sealed class IdentitySecretPolicy(ISecretPolicy inner) : ISecretPolicy
{
    /// <inheritdoc />
    public Task<bool> AllowsAsync(string component, SecretScope scope, SecretName? name, SecretPurpose purpose, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(purpose);
        if (component == SecretStoreGitHubAppKeyStore.Component
            && scope.Key == SecretScope.Installation.Key
            && name is not null
            && name.Value.StartsWith(SecretStoreGitHubAppKeyStore.NamePrefix, StringComparison.Ordinal)
            && (purpose.Value == SecretStoreGitHubAppKeyStore.ReadPurposeValue || purpose.Value == SecretPurposes.Manage.Value))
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
