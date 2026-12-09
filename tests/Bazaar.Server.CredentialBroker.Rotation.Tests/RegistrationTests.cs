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

    [Fact]
    public void The_candidate_log_defaults_to_the_fail_closed_stand_in_and_a_registered_log_wins()
    {
        var services = new ServiceCollection().AddBazaarCredentialRotationClasses();
        using (var provider = services.BuildServiceProvider())
        {
            Assert.IsType<UnavailableRotationCandidateLog>(provider.GetRequiredService<IRotationCandidateLog>());
        }

        var real = new FakeCandidateLog();
        var withLog = new ServiceCollection();
        withLog.AddSingleton<IRotationCandidateLog>(real);
        withLog.AddBazaarCredentialRotationClasses();
        using var provider2 = withLog.BuildServiceProvider();
        Assert.Same(real, provider2.GetRequiredService<IRotationCandidateLog>());
    }

    [Fact]
    public async Task The_unavailable_log_refuses_every_call_so_nothing_is_staged_that_could_be_lost()
    {
        var log = new UnavailableRotationCandidateLog(new Bazaar.Degradation.DegradedPart("m", "p", ["x"]));

        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() => log.RecordAsync("c", "i", RotationCandidateState.Staged, null, default));
        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() => log.ListOpenAsync("c", default));
        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() => log.GetLatestActivatedAsync("c", default));
    }

    [Fact]
    public async Task The_recovery_service_recovers_each_recoverable_class_at_start_and_survives_a_failing_one()
    {
        var good = new RecoveringClass("good", 2);
        var bad = new RecoveringClass("bad", 0) { Throw = true };
        var service = new RotationRecoveryService([bad, good]);

        await service.StartAsync(default);

        Assert.Equal(1, bad.Calls);
        Assert.Equal(1, good.Calls);
    }

    [Fact]
    public void The_recovery_service_is_registered_with_the_classes()
    {
        var services = new ServiceCollection().AddBazaarCredentialRotationClasses();

        Assert.Contains(services, d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) && d.ImplementationType == typeof(RotationRecoveryService));
    }

    private sealed class RecoveringClass(string name, int handled) : IRotatableSecretClass, IRecoverableRotationClass
    {
        public string Name { get; } = name;

        public int Calls { get; private set; }

        public bool Throw { get; init; }

        public Task<int> RecoverAsync(CancellationToken ct)
        {
            Calls++;
            return Throw ? Task.FromException<int>(new InvalidOperationException("boom")) : Task.FromResult(handled);
        }

        public Task<string> RewrapAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> TestCallAsync(string candidate, CancellationToken ct) => throw new NotSupportedException();

        public Task RetireOldAsync(string candidate, CancellationToken ct) => throw new NotSupportedException();

        public Task DiscardAsync(string candidate, CancellationToken ct) => throw new NotSupportedException();
    }
}
