using Avalonia.Controls;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;

namespace Bazaar.Client.Panes.Avalonia;

/// <summary>
/// The Avalonia view side of <see cref="PaneRegistry"/>. A module registers its view with <see cref="RegisterView{TPane}"/>;
/// the head builds it with <see cref="CreateView"/>. The registry itself holds the views opaquely, so the abstractions name no toolkit.
/// </summary>
public static class PaneRegistryViews
{
    /// <summary>Registers the view for one pane view model type. The view ships with the module, so the head needs no case for it.</summary>
    /// <param name="registry">The registry the module was handed.</param>
    /// <param name="view">Builds the pane body. The registry adds the title above it where the host does not name the pane itself.</param>
    /// <exception cref="InvalidOperationException">A view for <typeparamref name="TPane"/> is already registered.</exception>
    public static void RegisterView<TPane>(this PaneRegistry registry, Func<TPane, Control> view)
        where TPane : class, IPaneViewModel
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(view);

        registry.RegisterViewBuilder<TPane>(view);
    }

    /// <summary>
    /// Builds the view for <paramref name="pane"/>: the registered view for its type under the pane title, or the
    /// generic view when no module registered one. For hosts where nothing else names the pane (a phone page, a stacked pane host);
    /// a tab uses <see cref="CreateBody"/>.
    /// </summary>
    public static Control CreateView(this PaneRegistry registry, IPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(pane);

        return registry.TryBuildView(pane, out var view) && view is Control control
            ? AvaloniaPaneViews.WithTitle(pane.Title, control)
            : AvaloniaPaneViews.Create(pane);
    }

    /// <summary>
    /// Builds the body for <paramref name="pane"/> without the title: the registered view for its type, or the generic body when no module
    /// registered one. For a host that names the pane itself, such as a desktop tab whose strip shows the pane's icon and title (doc 100
    /// section 2), so the body does not repeat the name (doc 101 section 1.1, plain copy).
    /// </summary>
    public static Control CreateBody(this PaneRegistry registry, IPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(pane);

        return registry.TryBuildView(pane, out var view) && view is Control control
            ? control
            : AvaloniaPaneViews.CreateBody(pane);
    }
}
