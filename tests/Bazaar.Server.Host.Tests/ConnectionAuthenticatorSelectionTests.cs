using Bazaar.Server.Host.Composition;
using Bazaar.Server.Remote.Wire;
using Bazaar.Server.Secrets;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Wire.Connection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Host.Tests;

/// <summary>Which connection authenticator answers (doc 32 section 5): the dev one only by explicit setting, never by default.</summary>
public sealed class ConnectionAuthenticatorSelectionTests
{
    private sealed class Audit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private static ServiceProvider Build(Dictionary<string, string?> config, bool remoteWire)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(config).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBazaarSecrets();
        services.AddBazaarDevAuth(configuration);
        services.AddBazaarHostWire(configuration);
        if (remoteWire)
        {
            services.AddSingleton<Bazaar.Server.Identity.Signing.IAccessTokenSigner, Bazaar.Server.SignIn.Tokens.UnavailableAccessTokenSigner>();
            services.AddSingleton<Bazaar.Server.Components.Remote.IRefreshCredentialStore, Bazaar.Server.Components.Remote.InMemoryRefreshCredentialStore>();
            services.AddSingleton<Bazaar.Server.Components.Remote.SignedInPersonLookup>();
            services.AddBazaarRemoteWire();
        }

        return services.BuildServiceProvider();
    }

    [Fact]
    public void With_the_remote_wire_part_composed_and_dev_auth_off_the_access_token_authenticator_answers()
    {
        using var sp = Build([], remoteWire: true);

        Assert.IsType<AccessTokenConnectionAuthenticator>(sp.GetRequiredService<IConnectionAuthenticator>());
    }

    [Fact]
    public void Without_the_remote_wire_part_every_credential_is_refused()
    {
        using var sp = Build([], remoteWire: false);

        Assert.IsType<DenyAllAuthenticator>(sp.GetRequiredService<IConnectionAuthenticator>());
    }

    [Fact]
    public void Dev_auth_is_chosen_only_when_enabled_even_if_the_production_authenticator_is_composed()
    {
        var env = "BAZAAR_SELECT_TEST_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(env, "secret");
        try
        {
            using var on = Build(new() { ["Bazaar:DevAuth:Enabled"] = "true", ["Bazaar:DevAuth:TokenSecret"] = "env:" + env }, remoteWire: true);
            Assert.IsType<DevTokenAuthenticator>(on.GetRequiredService<IConnectionAuthenticator>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(env, null);
        }
    }

    [Fact]
    public async Task Turning_dev_auth_on_is_audited()
    {
        var token = new DevTokenAuthenticator("secret", "owner");
        var audit = new Audit();
        var check = new DevAuthStartupCheck(token, NullLogger<DevAuthStartupCheck>.Instance, audit);

        await check.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(DevAuthStartupCheck.AuditKind, Assert.Single(audit.Entries).Kind);
        Assert.DoesNotContain("secret", audit.Entries[0].Payload, StringComparison.Ordinal);
    }
}
