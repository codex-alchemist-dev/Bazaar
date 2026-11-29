using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Panes.Abstractions;

/// <summary>
/// Maps pane kinds to view-model factories. Unknown kinds and malformed models render the generic
/// tree view and report the kind once, so a newer server never breaks an older client.
/// </summary>
public sealed class PaneRegistry
{
    private readonly Dictionary<string, Func<PaneDescriptor, IPaneViewModel>> _factories = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, Func<IPaneViewModel, object>> _viewBuilders = [];
    private readonly List<string> _kinds = [];
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    private readonly Action<string>? _report;

    /// <param name="report">Called once per kind that falls back. Receives the kind and the reason.</param>
    public PaneRegistry(Action<string>? report = null)
    {
        _report = report;
    }

    /// <summary>
    /// Builds a registry from <paramref name="modules"/>, in the order given. Each module registers its own kind, so
    /// a head composes its pane set from a list instead of naming each pane. Throws when two modules share a kind.
    /// </summary>
    /// <param name="modules">The pane modules to register.</param>
    /// <param name="context">The optional dependencies the modules read. Null uses an empty context.</param>
    public static PaneRegistry Compose(IEnumerable<IPaneModule> modules, PaneModuleContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(modules);

        context ??= new PaneModuleContext();
        var registry = new PaneRegistry(context.Report);
        foreach (var module in modules)
        {
            ArgumentNullException.ThrowIfNull(module);
            module.Register(registry, context);
        }

        return registry;
    }

    /// <summary>Registers a factory. Throws <see cref="InvalidOperationException"/> when the kind is already registered.</summary>
    public void Register(string kind, Func<PaneDescriptor, IPaneViewModel> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(factory);

        if (!_factories.TryAdd(kind, factory))
        {
            throw new InvalidOperationException($"Pane kind '{kind}' is already registered.");
        }

        _kinds.Add(kind);
    }

    /// <summary>Registered kinds in registration order. The phone pager lists panes in this order (doc 29).</summary>
    public IReadOnlyList<string> Kinds => _kinds;

    /// <summary>True when a factory is registered for the kind.</summary>
    public bool Contains(string kind) => _factories.ContainsKey(kind);

    /// <summary>Builds the view model for a descriptor. Never throws for an unknown kind or a bad model.</summary>
    public IPaneViewModel Create(PaneDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (!_factories.TryGetValue(descriptor.Kind, out var factory))
        {
            return Fallback(descriptor, "unknown kind");
        }

        try
        {
            return factory(descriptor);
        }
        catch (PaneModelException ex)
        {
            return Fallback(descriptor, ex.Message);
        }
    }

    /// <summary>
    /// Registers an opaque view builder for one pane view model type. The toolkit side (Bazaar.Client.Panes.Avalonia)
    /// wraps this with a typed call; the registry never inspects the built view.
    /// </summary>
    /// <exception cref="InvalidOperationException">A view for <typeparamref name="TPane"/> is already registered.</exception>
    public void RegisterViewBuilder<TPane>(Func<TPane, object> view)
        where TPane : class, IPaneViewModel
    {
        ArgumentNullException.ThrowIfNull(view);

        if (!_viewBuilders.TryAdd(typeof(TPane), pane => view((TPane)pane)))
        {
            throw new InvalidOperationException($"A view for '{typeof(TPane).Name}' is already registered.");
        }
    }

    /// <summary>
    /// Builds the view registered for the exact type of <paramref name="pane"/>. Returns false when no module registered one.
    /// </summary>
    public bool TryBuildView(IPaneViewModel pane, out object? view)
    {
        ArgumentNullException.ThrowIfNull(pane);

        if (_viewBuilders.TryGetValue(pane.GetType(), out var build))
        {
            view = build(pane);
            return true;
        }

        view = null;
        return false;
    }

    private GenericPaneViewModel Fallback(PaneDescriptor descriptor, string reason)
    {
        if (_report is not null && _reported.Add(descriptor.Kind))
        {
            _report($"Pane '{descriptor.Kind}' rendered generically: {reason}.");
        }

        return new GenericPaneViewModel(descriptor);
    }
}
