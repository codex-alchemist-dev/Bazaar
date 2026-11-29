using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.Ports;

/// <summary>
/// The production <see cref="IAgentVmDirectory"/>: reads <c>environment_vm</c> through <see cref="IEnvironmentVmReader"/> and
/// maps the rows. It calls no backend: the optional backend is asked only for its save capability, a fact about the backend, not a
/// call to it. The capability is answered per VM: the row's backend key routes the question through
/// <see cref="IVmBackend.SupportsSaveStateFor"/>. A row with an unset key, or a key the backend does not know, answers false (fail
/// closed, no guess). Memory comes from the row; without a backend the save capability is reported as unknown (null). A read failure
/// propagates; callers decide how to fail.
/// </summary>
public sealed class EnvironmentAgentVmDirectory(IEnvironmentVmReader reader, IVmBackend? backend = null) : IAgentVmDirectory
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentVmInfo>> ListForAgentAsync(Guid agentId, CancellationToken ct)
    {
        var rows = await reader.ListVmsForAgentAsync(agentId, ct).ConfigureAwait(false);
        return Map(rows, CanSaveState);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentVmInfo>> ListRunningAsync(CancellationToken ct)
    {
        var rows = await reader.ListRunningVmsAsync(ct).ConfigureAwait(false);
        // Only rows that map to Running: a Running row with no backend reference is reported by ListForAgentAsync as Other and is not listed here.
        return Map(rows, CanSaveState).Where(v => v.State == VmRunState.Running).ToList();
    }

    /// <summary>
    /// The save capability of one VM, or null when no backend is configured. The router throws for a key it does not know; that is
    /// reported here as false, the same as an unset key, so the VM is treated as "cannot save".
    /// </summary>
    private bool? CanSaveState(EnvironmentVmRecord row)
    {
        if (backend is null)
            return null;
        if (string.IsNullOrWhiteSpace(row.Backend))
            return false;

        try
        {
            return backend.SupportsSaveStateFor(new VmHandle(row.Id, row.BackendRef ?? string.Empty, row.Backend));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static List<AgentVmInfo> Map(IReadOnlyList<EnvironmentVmRecord> rows, Func<EnvironmentVmRecord, bool?> canSaveState)
    {
        var result = new List<AgentVmInfo>(rows.Count);
        foreach (var row in rows)
        {
            if (AgentVmMapping.ToInfo(row, canSaveState(row)) is { } info)
                result.Add(info);
        }

        return result;
    }
}
