using System.Text.Json;
using Cdax.Settings;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmTransport.HyperVSocket;

/// <summary>
/// The Hyper-V socket listener with its service GUID read from <c>vm.transport.service_guid</c> on first wait, because listeners are built
/// synchronously and the setting store is asynchronous. A stored value that is not a valid non-empty GUID falls back to the default and is
/// logged. A store outage is not cached as the default: the wait throws and the next wait reads again.
/// </summary>
internal sealed partial class SettingBackedHvSocketListener(
    IHyperVServiceGuidSource source,
    ILogger<SettingBackedHvSocketListener> logger,
    Func<HvSocketListenerOptions, IGuestConnectionListener> create) : IGuestConnectionListener
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IGuestConnectionListener? _inner;

    public GuestTransportKind Kind => GuestTransportKind.HvSocket;

    public async ValueTask<GuestConnection> AcceptAsync(string vmId, CancellationToken ct)
    {
        var inner = await EnsureAsync(ct).ConfigureAwait(false);
        return await inner.AcceptAsync(vmId, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_inner is not null)
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
    }

    private async Task<IGuestConnectionListener> EnsureAsync(CancellationToken ct)
    {
        if (_inner is { } ready)
        {
            return ready;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return _inner ??= create(await ReadOptionsAsync(ct).ConfigureAwait(false));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<HvSocketListenerOptions> ReadOptionsAsync(CancellationToken ct)
    {
        JsonElement? stored;
        try
        {
            stored = await source.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (InvalidSettingValueException ex)
        {
            LogInvalid(logger, ex.Message);
            return HvSocketListenerOptions.Default;
        }

        var options = HvSocketListenerOptions.FromSettings(stored, out var problem);
        if (problem is not null)
        {
            LogInvalid(logger, problem);
        }

        return options;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "vm.transport.service_guid is not usable: {Problem}")]
    private static partial void LogInvalid(ILogger logger, string problem);
}
