using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.IssueFiler.Postgres;

/// <summary>
/// The Postgres provider for the Issue Filer module (doc 70 section 5): the append-only ledger and the state stores. Switched off, the
/// Issue Filer stays loaded, refuses intake with <c>not_configured</c> and reports the ledger as not wired (health); nothing leaves.
/// Off by default, like the module it serves.
/// </summary>
public sealed class IssueFilerPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "issue-filer-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["issue-filer"],
        Provides: ["issue-filer:store:postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for the Issue Filer: the append-only issue ledger and the group, ref, hold, consent and rate stores.",
        Tags: ["issues", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<NpgsqlDataSource>("data-source"),
            ModuleProbe.Resolves<IIssueLedgerWriter>("ledger"));
        services.AddBazaarIssueFilerPostgres();
    }
}
