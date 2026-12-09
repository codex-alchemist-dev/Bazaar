using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Rotation.Tests;

public class RegistrationTests
{
    private static string[] Names(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<IRotatableSecretClass>().Select(c => c.Name).Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void With_no_collaborators_no_class_is_registered()
    {
        Assert.Empty(Names(new ServiceCollection().AddBazaarCredentialRotationClasses()));
    }

    [Fact]
    public void Secret_scope_key_needs_every_collaborator()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IScopeKekRotationTarget>(new FakeKekTarget(new TestKek("a")));
        services.AddSingleton<IKekKeyedRewrapStore>(new FakeWrapStore());
        services.AddSingleton<IAuditLog>(new CapturingAuditLog());
        services.AddBazaarCredentialRotationClasses();
        Assert.Empty(Names(services)); // the sample source is missing

        var full = new ServiceCollection();
        full.AddSingleton<IScopeKekRotationTarget>(new FakeKekTarget(new TestKek("a")));
        full.AddSingleton<IKekKeyedRewrapStore>(new FakeWrapStore());
        full.AddSingleton<IAuditLog>(new CapturingAuditLog());
        full.AddSingleton<IScopeSecretSampleSource>(new FakeSamples([]));
        full.AddBazaarCredentialRotationClasses();
        Assert.Equal([SecretScopeKeyRotation.ClassName], Names(full));
    }

    [Fact]
    public void Github_app_key_is_registered_only_with_issuer_roster_store_signer_and_client()
    {
        var partial = new ServiceCollection();
        partial.AddSingleton<IGitHubAppRotationRoster>(new FakeRoster());
        partial.AddSingleton<ISecretStore>(new FakeSecretStore());
        partial.AddBazaarCredentialRotationClasses();
        Assert.Empty(Names(partial)); // no issuer, signer or client

        var full = new ServiceCollection();
        full.AddSingleton<IGitHubAppRotationRoster>(new FakeRoster());
        full.AddSingleton<IGitHubAppKeyIssuer>(new FakeIssuer());
        full.AddSingleton<ISecretStore>(new FakeSecretStore());
        full.AddSingleton(new GitHubAppJwtSigner(TimeProvider.System));
        full.AddSingleton<IGitHubInstallationTokenClient>(new FakeTokenClient());
        full.AddBazaarCredentialRotationClasses();
        Assert.Equal([GitHubAppKeyRotation.ClassName], Names(full));
    }

    [Fact]
    public void Manifest_has_a_description_and_tags()
    {
        Assert.False(string.IsNullOrWhiteSpace(CredentialBrokerRotationComponent.ManifestDefinition.Description));
        Assert.NotEmpty(CredentialBrokerRotationComponent.ManifestDefinition.TagList);
    }
}
