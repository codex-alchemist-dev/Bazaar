namespace Bazaar.Server.CredentialBroker;

/// <summary>The lease-kind handlers by id and by scope prefix. Building it validates the set, so a bad registration is a start-up error.</summary>
internal sealed class BrokerLeaseKindRegistry
{
    private readonly Dictionary<BrokerLeaseKind, IBrokerLeaseKindHandler> _byKind = [];
    private readonly List<IBrokerLeaseKindHandler> _all = [];

    public BrokerLeaseKindRegistry(IEnumerable<IBrokerLeaseKindHandler> handlers)
    {
        foreach (var handler in handlers)
        {
            if (string.IsNullOrWhiteSpace(handler.Kind.Id) || string.IsNullOrEmpty(handler.ScopePrefix))
            {
                throw new InvalidOperationException("A lease-kind handler needs a kind id and a scope prefix.");
            }

            if (_byKind.ContainsKey(handler.Kind))
            {
                throw new InvalidOperationException($"Two lease-kind handlers claim the kind '{handler.Kind.Id}'.");
            }

            foreach (var other in _all)
            {
                if (other.ScopePrefix.StartsWith(handler.ScopePrefix, StringComparison.Ordinal) || handler.ScopePrefix.StartsWith(other.ScopePrefix, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"The scope prefixes of lease kinds '{other.Kind.Id}' and '{handler.Kind.Id}' overlap.");
                }
            }

            _byKind.Add(handler.Kind, handler);
            _all.Add(handler);
        }
    }

    public IBrokerLeaseKindHandler? Find(BrokerLeaseKind kind) => kind.Id is null ? null : _byKind.GetValueOrDefault(kind);

    /// <summary>Decodes a lease-store scope into its handler and target, or null when no handler's prefix matches.</summary>
    public (IBrokerLeaseKindHandler Handler, string Target)? Decode(string scope)
    {
        foreach (var handler in _all)
        {
            if (scope.StartsWith(handler.ScopePrefix, StringComparison.Ordinal))
            {
                return (handler, scope[handler.ScopePrefix.Length..]);
            }
        }

        return null;
    }
}
