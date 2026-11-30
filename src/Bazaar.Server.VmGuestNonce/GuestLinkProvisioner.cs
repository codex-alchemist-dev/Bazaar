using Bazaar.Server.Vms.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmGuestNonce;

/// <summary>
/// Issues the guest nonce of a freshly started VM and hands it to the backend's <see cref="IGuestNonceDelivery"/> (doc 16 "Guest nonce"). A VM whose
/// backend has no delivery gets no nonce at all, so its guest link stays closed (fail closed).
/// </summary>
/// <remarks>
/// The lifecycle service ignores a failure here, so this class reports its own: a failed delivery revokes the nonce it issued and logs the VM id and the
/// exception type name only. The nonce and the exception message never reach a log.
/// </remarks>
public sealed partial class GuestLinkProvisioner : IVmStartedObserver
{
    private readonly IGuestNonceLedger _ledger;
    private readonly Dictionary<string, IGuestNonceDelivery> _deliveries = new(StringComparer.Ordinal);
    private readonly ILogger<GuestLinkProvisioner> _logger;

    /// <summary>Creates the provisioner. Each backend key may be served by one delivery only.</summary>
    /// <exception cref="InvalidOperationException">Two deliveries name the same backend key.</exception>
    public GuestLinkProvisioner(IGuestNonceLedger ledger, IEnumerable<IGuestNonceDelivery> deliveries, ILogger<GuestLinkProvisioner> logger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(deliveries);
        ArgumentNullException.ThrowIfNull(logger);
        _ledger = ledger;
        _logger = logger;

        foreach (var delivery in deliveries)
        {
            if (!_deliveries.TryAdd(delivery.BackendKey, delivery))
            {
                throw new InvalidOperationException($"More than one guest nonce delivery serves the backend \"{delivery.BackendKey}\".");
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask OnStartedAsync(VmStartContext vm, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vm);
        if (vm.Backend is null || !_deliveries.TryGetValue(vm.Backend, out var delivery))
        {
            LogNoGuestLink(_logger, vm.VmId);
            return;
        }

        var issued = await _ledger.IssueAsync(vm.VmId, ct).ConfigureAwait(false);
        try
        {
            await delivery.DeliverAsync(vm, issued.Value, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await _ledger.RevokeAsync(vm.VmId, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await _ledger.RevokeAsync(vm.VmId, CancellationToken.None).ConfigureAwait(false);
            LogDeliveryFailed(_logger, vm.VmId, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No guest link for the backend of VM {VmId}: no guest nonce was issued.")]
    private static partial void LogNoGuestLink(ILogger logger, Guid vmId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivering the guest nonce to VM {VmId} failed ({ErrorType}); its guest link stays closed.")]
    private static partial void LogDeliveryFailed(ILogger logger, Guid vmId, string errorType);
}
