using System.Text.Json;

namespace Bazaar.Server.VmTransport.HyperVSocket;

/// <summary>
/// Reads the stored Hyper-V service GUID setting (<c>vm.transport.service_guid</c>) for the listener. The host implements it over its settings store,
/// because the settings store lives in the Bazaar.Server.Settings implementation and this provider depends only on the settings abstractions.
/// A read that finds the setting invalid throws <see cref="Bazaar.Server.Settings.InvalidSettingValueException"/>; any other failure is a store outage.
/// </summary>
public interface IHyperVServiceGuidSource
{
    /// <summary>The stored value as JSON, or null when nothing is stored.</summary>
    ValueTask<JsonElement?> ReadAsync(CancellationToken ct);
}
