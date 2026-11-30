using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmTransport;

/// <summary>
/// The default <see cref="IGuestPeerIdResolver"/>: asks the <see cref="IBackendGuestPeerIds"/> registered for the VM's backend, and falls back to the
/// backend ref when that backend has none (right only for the loopback listener, where the two are the same string). Two resolvers for one backend
/// key are a configuration error. The transport names no backend: each backend module registers its own resolver.
/// </summary>
public sealed class BackendKeyedPeerIdResolver : IGuestPeerIdResolver
{
    private readonly Dictionary<string, IBackendGuestPeerIds> _byBackend;

    /// <summary>Creates the resolver over the registered per-backend resolvers.</summary>
    public BackendKeyedPeerIdResolver(IEnumerable<IBackendGuestPeerIds> resolvers)
    {
        ArgumentNullException.ThrowIfNull(resolvers);
        _byBackend = new Dictionary<string, IBackendGuestPeerIds>(StringComparer.Ordinal);
        foreach (var resolver in resolvers)
        {
            if (!_byBackend.TryAdd(resolver.BackendKey, resolver))
            {
                throw new InvalidOperationException($"Two guest peer id resolvers are registered for backend '{resolver.BackendKey}'.");
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<string?> ResolveAsync(GuestOpenTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Backend is { } backend && _byBackend.TryGetValue(backend, out var resolver)
            ? resolver.ResolveAsync(target, ct)
            : new ValueTask<string?>(target.BackendRef);
    }
}
