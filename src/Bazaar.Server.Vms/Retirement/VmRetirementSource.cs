using Bazaar.Server.Souls.Retirement;
using Bazaar.Server.Vms.Environments;

namespace Bazaar.Server.Vms.Retirement;

/// <summary>
/// The Vms module's <see cref="IRetirementVmSource"/> (doc 07 "Retirement"; doc 16 "Retire"): every VM of the agent that is not
/// retired, with its golden image parent's state and the number of live VMs of other agents on that image.
/// </summary>
public sealed class VmRetirementSource(IEnvironmentRepository repository) : IRetirementVmSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<RetirementVm>> ListAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var live = (await repository.ListVmsForAgentAsync(agentId, cancellationToken).ConfigureAwait(false))
            .Where(vm => vm.State != VmState.Retired)
            .ToList();

        var result = new List<RetirementVm>(live.Count);
        foreach (var vm in live)
        {
            var image = await repository.GetGoldenImageAsync(vm.ParentImageId, cancellationToken).ConfigureAwait(false);
            var onImage = await repository.CountLiveChildrenAsync(vm.ParentImageId, cancellationToken).ConfigureAwait(false);
            var thisAgents = live.Count(other => other.ParentImageId == vm.ParentImageId);
            result.Add(new RetirementVm(
                vm.Id,
                vm.BackendRef ?? string.Empty,
                vm.ParentImageId.ToString(),
                Math.Max(0, onImage - thisAgents),
                image?.State == GoldenImageState.Retired));
        }

        return result;
    }
}
