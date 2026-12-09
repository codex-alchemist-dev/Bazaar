using Bazaar.Contracts.Gc;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.TimeMachine;

namespace Bazaar.Server.WhatIf.Host;

/// <summary>
/// <see cref="IWhatIfForkSource"/> over the Time Machine fork service (docs/design/26 section 3 "Sandbox" and section 4 "Fork"). A What If run
/// is the owner's, so the fork is requested as the owner. It copies no messages and never writes a link itself: the Time Machine owns
/// <c>fork_link</c>. Each call uses a fresh request id, so every run gets its own sandbox GC.
/// </summary>
public sealed class TimeMachineForkSource(IForkService forks, IFirstRunOwner owner) : IWhatIfForkSource
{
    private const string _ownerDisplayName = "Owner";

    public async Task<WhatIfFork> ForkAsync(Guid sourceGcId, long sourceSeq, CancellationToken ct = default)
    {
        var ownerId = await owner.GetOwnerPrincipalIdAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("A What If run needs an owner to fork as, and none exists yet.");

        var result = await forks.ForkAsync(
            new ForkRequest(Guid.CreateVersion7(), sourceGcId, sourceSeq, new GcPrincipal(ownerId, PrincipalKind.Owner, _ownerDisplayName)),
            ct).ConfigureAwait(false);

        var link = result.Link;
        // Fork boundary: the sandbox must be a different GC from the live one, or a branch could write to the live company.
        if (link.NewGcId == sourceGcId || link.NewGcId == Guid.Empty)
            throw new InvalidOperationException("The fork did not produce a separate sandbox GC.");
        return new WhatIfFork(link.NewGcId, link.SourceGcId, link.SourceSeq, link.VaultCommit);
    }
}
