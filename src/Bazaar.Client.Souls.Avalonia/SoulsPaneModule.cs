using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Souls;

/// <summary>
/// Registers the Souls pane (<see cref="PaneKinds.Souls"/>) and the <c>nav.souls</c> palette command. The head hands an
/// <see cref="HttpSoulProfileClient"/> through <see cref="PaneModuleContext.With{T}"/>; without one the pane says it is not connected.
/// </summary>
public sealed class SoulsPaneModule : IPaneModule, IClientModule
{
    /// <summary>Command id that opens the Souls pane.</summary>
    public const string OpenCommandId = "nav.souls";

    /// <summary>The palette commands this module contributes.</summary>
    public static IReadOnlyList<ClientCommandContribution> Commands { get; } =
    [
        new(OpenCommandId, "Soul profiles", "souls"),
    ];

    /// <inheritdoc />
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(SoulsPaneModule),
        PaneKinds.Souls,
        [PaneKinds.Souls],
        ["ui:pane"],
        Commands.Select(c => c.Id).ToArray());

    /// <inheritdoc />
    public string Id => PaneKinds.Souls;

    /// <inheritdoc />
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var kind in builder.Manifest.PaneKinds)
        {
            builder.AddPaneKind(kind);
        }

        foreach (var command in Commands)
        {
            builder.AddCommand(command);
        }
    }

    /// <inheritdoc />
    public void Register(PaneRegistry registry, PaneModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        PaneCommandBindings.Open(context, OpenCommandId, PaneKinds.Souls);
        var client = context.Get<HttpSoulProfileClient>();
        registry.Register(PaneKinds.Souls, descriptor => new SoulsPaneViewModel(descriptor, client));
        registry.RegisterView<SoulsPaneViewModel>(SoulsPaneView.Create);
    }
}

/// <summary>Hands the Souls pane its profile client over the head's server endpoint (doc 07, read-only profile route).</summary>
public static class SoulsPaneComposition
{
    /// <summary>Adds the profile client. The bearer is the endpoint's credential, read on each request.</summary>
    public static PaneModuleContext WithSoulProfiles(this PaneModuleContext context, ServerEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(endpoint);
        return context.With(new HttpSoulProfileClient(endpoint.CreateHttpClient(), () => Task.FromResult(endpoint.Credential)));
    }
}
