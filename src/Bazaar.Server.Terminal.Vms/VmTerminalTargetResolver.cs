using Bazaar.Server.Terminal.Abstractions;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Terminal.Vms;

/// <summary>
/// Resolves a <c>TerminalOpen</c> frame's agent id to the VM that hosts the shell (doc 55, section 4), over the guest channel directory.
/// The agent's open Linux guest is preferred, then its Windows guest. Fails closed: no directory, no agent id (a human-owned VM
/// shell is not resolved here), an id that is not a GUID, an agent with no open guest, or an agent with more than one live VM of the
/// OS all resolve to null. Authorization stays the broker's access policy.
/// </summary>
public sealed class VmTerminalTargetResolver : ITerminalTargetResolver
{
    private readonly IGuestChannelDirectory? _directory;

    /// <summary>Creates the resolver. A <see langword="null"/> directory resolves nothing.</summary>
    public VmTerminalTargetResolver(IGuestChannelDirectory? directory)
    {
        _directory = directory;
    }

    /// <inheritdoc />
    public async ValueTask<TerminalTarget?> ResolveAsync(TerminalCaller caller, string? agentId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (_directory is null || string.IsNullOrWhiteSpace(agentId) || !Guid.TryParse(agentId, out var agent) || agent == Guid.Empty)
        {
            return null;
        }

        var id = agent.ToString("D");
        var guest = await _directory.TryGetAsync(id, GuestOs.Linux, ct).ConfigureAwait(false)
            ?? await _directory.TryGetAsync(id, GuestOs.Windows, ct).ConfigureAwait(false);
        return guest is null ? null : new TerminalTarget(id, guest.VmId.ToString("D"));
    }
}
