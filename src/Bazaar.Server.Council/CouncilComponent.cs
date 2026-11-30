using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Escalation;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Council.Settings;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Council;

/// <summary>
/// Council (docs/design/10-council-and-voting.md) as a Bazaar Component. Host composition is the only caller of
/// <see cref="AddServices"/>. Its SQL is the <c>council</c> migration namespace, embedded in the <c>Bazaar.Server.Council.Postgres</c>
/// assembly under <c>Sql/components/council</c> and read by the host's component migration source.
/// </summary>
/// <remarks>
/// Registers <see cref="ICouncilService"/> and the escalation source. The SQL store (<see cref="ICouncilStore"/>) and the health
/// sources come from <c>AddBazaarCouncilPostgres</c> in <c>Bazaar.Server.Council.Postgres</c>, which the host calls next to this
/// component. The ports that need Server or GC types are supplied by the host: <see cref="ICouncilReasoningCipher"/>,
/// <see cref="ICouncilGcEvents"/> and <see cref="IGcMembership"/> (doc 40). The Vault decision writer and the dissent-share source are optional ports.
/// Hiring (<c>AddBazaarCouncilHiring</c>) is not registered here: it needs the Talent Pool's <c>IHireDecisionStore</c>, so the
/// Talent Pool component owns that call. The deadline sweeper is a host opt-in (<c>AddBazaarCouncilDeadlineSweeper</c>).
/// </remarks>
public sealed class CouncilComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "council",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["gc"],
        Provides: ["feature:council"],
        SoftDependsOn: ["vault"],
        Description: "Council voting on company decisions: members vote in private first, then a joint reveal, with at most one follow-up round.",
        Tags: ["company", "approvals"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, CouncilSettingContribution>());
        services.TryAddSingleton<Escalation.ICouncilEscalationSource>(sp => sp.GetRequiredService<ICouncilStore>() as Escalation.ICouncilEscalationSource
            ?? throw new InvalidOperationException("The registered ICouncilStore does not list escalated votes."));
        services.AddBazaarCouncilService();
        services.AddBazaarCouncilEscalation();
    }
}
