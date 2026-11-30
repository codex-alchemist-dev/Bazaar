using Bazaar.Secrets;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Secrets.Postgres;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Bootstrap settings for the secret store (<c>Bazaar:Secrets</c>). The store has no key custody setting of its own: it wraps its
/// scope keys under the one host <see cref="IKekProvider"/> that <c>Bazaar:Identity:KekProvider</c> selects (doc 14, DECISIONS-LOG
/// round 41), so a provider switch is one re-wrap. Grants are deny by default.
/// </summary>
public sealed class SecretStoreOptions
{
    public const string SectionName = "Bazaar:Secrets";

    /// <summary>The settings that used to choose the store's own KEK. They are refused so a stale setting cannot silently change custody.</summary>
    internal static readonly string[] RemovedKeys = ["Kek", "KekId"];

    /// <summary>True (default) registers the store. False keeps it off, and anything that needs one fails at start.</summary>
    public bool Enabled { get; set; } = true;

    public List<SecretGrantOptions> Grants { get; set; } = [];
}

/// <summary>One grant: a component may use a purpose on a scope, optionally for one secret name.</summary>
public sealed class SecretGrantOptions
{
    public string Component { get; set; } = "";

    /// <summary><c>installation</c> or <c>agent:&lt;id&gt;</c>.</summary>
    public string Scope { get; set; } = "installation";

    public string? Name { get; set; }

    public string Purpose { get; set; } = "";
}

public static class SecretStoreCompositionExtensions
{
    /// <summary>
    /// Registers the secret store over PostgreSQL, with the shared audit log and the configured grants. The KEK is the host's single
    /// <see cref="IKekProvider"/> (registered by the identity-kek component from <c>Bazaar:Identity:KekProvider</c>); each OS provider
    /// registers itself behind its own platform guard and this method does no OS check. With no provider installed the store fails
    /// closed when first resolved. Needs <c>AddBazaarGateway</c> (the shared <see cref="NpgsqlDataSource"/>) and the audit component (<see cref="IAuditLog"/>).
    /// </summary>
    public static IServiceCollection AddBazaarSecretStore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SecretStoreOptions>().Bind(configuration.GetSection(SecretStoreOptions.SectionName));

        var section = configuration.GetSection(SecretStoreOptions.SectionName);
        RefuseRemovedKeys(section);
        var bootstrap = section.Get<SecretStoreOptions>() ?? new SecretStoreOptions();
        if (!bootstrap.Enabled)
        {
            return services;
        }

        services.TryAddSingleton<IAgentRegistry>(sp => new PostgresAgentRegistry(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<ITransactionalAuditLog>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ISecretRecordRepository>(sp => new PostgresSecretRecordRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ISecretAuditSink>(sp => new AuditLogSecretSink(sp.GetRequiredService<IAuditLog>()));
        // Provider keys (providers.*) get their default read and import grants, nothing else does (doc 14).
        services.TryAddSingleton<ISecretPolicy>(sp => new ProviderKeySecretPolicy(BuildPolicy(sp.GetRequiredService<IOptions<SecretStoreOptions>>().Value)));
        services.TryAddSingleton<ISecretStore>(sp => new SecretStore(
            sp.GetService<IKekProvider>() ?? throw new InvalidOperationException(
                "The secret store needs a KEK provider and none is registered. Install the identity-kek module and the provider module for this OS "
                + "(identity-kek-dpapi on Windows, identity-kek-tpm or the file provider on Linux), or set Bazaar:Secrets:Enabled to false. "
                + "The store never falls back to another custody."),
            sp.GetRequiredService<ISecretRecordRepository>(),
            sp.GetRequiredService<IAgentRegistry>(),
            sp.GetRequiredService<ISecretPolicy>(),
            sp.GetRequiredService<ISecretAuditSink>(),
            sp.GetRequiredService<TimeProvider>()));
        return services;
    }

    private static void RefuseRemovedKeys(IConfigurationSection section)
    {
        foreach (var key in SecretStoreOptions.RemovedKeys)
        {
            if (!string.IsNullOrEmpty(section[key]))
            {
                throw new InvalidOperationException(
                    $"{SecretStoreOptions.SectionName}:{key} was removed: the secret store uses the host KEK that Bazaar:Identity:KekProvider selects (doc 14). "
                    + "Set that instead, and use Bazaar:Secrets:Enabled=false to keep the store off.");
            }
        }
    }

    /// <summary>Builds the grant table. An unparseable grant fails the start rather than being skipped.</summary>
    internal static StaticSecretPolicy BuildPolicy(SecretStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var grants = new List<SecretGrant>(options.Grants.Count);
        foreach (var grant in options.Grants)
        {
            if (string.IsNullOrWhiteSpace(grant.Component) || string.IsNullOrWhiteSpace(grant.Purpose))
            {
                throw new InvalidOperationException("Every Bazaar:Secrets:Grants entry needs a Component and a Purpose.");
            }

            var scopeKey = ParseScopeKey(grant.Scope);
            grants.Add(new SecretGrant(
                grant.Component,
                scopeKey,
                string.IsNullOrEmpty(grant.Name) ? null : new SecretName(grant.Name),
                new SecretPurpose(grant.Purpose)));
        }

        return new StaticSecretPolicy(grants);
    }

    private static string ParseScopeKey(string scope)
    {
        if (scope == "installation")
        {
            return SecretScope.Installation.Key;
        }

        if (scope.StartsWith("agent:", StringComparison.Ordinal))
        {
            return SecretScope.ForAgent(new AgentId(scope["agent:".Length..])).Key;
        }

        throw new InvalidOperationException($"Bazaar:Secrets:Grants scope '{scope}' must be 'installation' or 'agent:<id>'.");
    }
}
