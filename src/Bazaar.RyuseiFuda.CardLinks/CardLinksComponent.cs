using Bazaar.Server.CodingRunner;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.RyuseiFuda.CardLinks;

/// <summary>
/// Links an agent's commits to the board card their branch belongs to (docs/design/12, "Commit links" [PROPOSED]; docs/design/17,
/// "Commit observers" [PROPOSED]). A card needs at least <c>kanban.review_min_links</c> PR or commit links before it can move to
/// Review, and nothing else puts a link on a card. It holds no tables, settings or routes.
/// </summary>
public sealed class CardLinksComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-card-links",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["kanban"],
        Provides: ["feature:ryusei-card-links"],
        SoftDependsOn: ["coding-runner"],
        Description: "Adds a commit link, and a pull request link, to the board card when an agent commits or opens a draft pull request on the card's branch.",
        Tags: ["company", "git"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<ICardCommitLinker>(sp => new TaskServiceCardCommitLinker(() => sp.GetRequiredService<Kanban.TaskService>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommitObserver, CardCommitObserver>());
        services.TryAddSingleton<ICardPrLinker>(sp => new TaskServiceCardPrLinker(() => sp.GetRequiredService<Kanban.TaskService>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDraftPrObserver, CardDraftPrObserver>());
    }
}
