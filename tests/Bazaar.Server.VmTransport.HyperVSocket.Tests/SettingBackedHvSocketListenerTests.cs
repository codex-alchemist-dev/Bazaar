using System.Text.Json;
using Cdax.Settings;
using Bazaar.Server.VmTransport.HyperVSocket;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.VmTransport.HyperVSocket.Tests;

/// <summary>The Hyper-V listener's service GUID read from the setting on first wait, with the store behind an <see cref="IHyperVServiceGuidSource"/>.</summary>
public sealed class SettingBackedHvSocketListenerTests
{
    [Fact]
    public void An_invalid_transport_guid_falls_back_to_the_default_with_a_problem()
    {
        using var bad = JsonDocument.Parse("\"not-a-guid\"");
        var options = HvSocketListenerOptions.FromSettings(bad.RootElement, out var problem);

        Assert.Equal(HvSocketListenerOptions.Default.ServiceId, options.ServiceId);
        Assert.NotNull(problem);
    }

    [Fact]
    public async Task The_settings_backed_listener_reads_the_stored_guid_once_on_first_wait()
    {
        var custom = Guid.NewGuid();
        var created = new List<HvSocketListenerOptions>();
        await using var listener = new SettingBackedHvSocketListener(
            new FixedSource(custom.ToString("D")), NullLogger<SettingBackedHvSocketListener>.Instance,
            o => { created.Add(o); return new StubListener(); });

        await listener.AcceptAsync("vm", TestContext.Current.CancellationToken);
        await listener.AcceptAsync("vm", TestContext.Current.CancellationToken);

        Assert.Equal(custom, Assert.Single(created).ServiceId);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task The_settings_backed_listener_falls_back_for_an_invalid_stored_guid(string stored)
    {
        var created = new List<HvSocketListenerOptions>();
        await using var listener = new SettingBackedHvSocketListener(
            new FixedSource(stored), NullLogger<SettingBackedHvSocketListener>.Instance,
            o => { created.Add(o); return new StubListener(); });

        await listener.AcceptAsync("vm", TestContext.Current.CancellationToken);

        Assert.Equal(HvSocketListenerOptions.Default.ServiceId, Assert.Single(created).ServiceId);
    }

    [Fact]
    public async Task The_settings_backed_listener_surfaces_a_store_outage_without_caching_a_default()
    {
        var store = new FixedSource("x") { Fail = true };
        var created = 0;
        await using var listener = new SettingBackedHvSocketListener(
            store, NullLogger<SettingBackedHvSocketListener>.Instance, _ => { created++; return new StubListener(); });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await listener.AcceptAsync("vm", TestContext.Current.CancellationToken));
        Assert.Equal(0, created);
        store.Fail = false;
        store.Value = Guid.NewGuid().ToString("D");
        await listener.AcceptAsync("vm", TestContext.Current.CancellationToken);
        Assert.Equal(1, created);
    }

    [Fact]
    public async Task The_settings_backed_listener_uses_the_default_when_the_stored_setting_is_invalid_for_the_store()
    {
        var created = new List<HvSocketListenerOptions>();
        await using var listener = new SettingBackedHvSocketListener(
            new RejectingSource(), NullLogger<SettingBackedHvSocketListener>.Instance,
            o => { created.Add(o); return new StubListener(); });

        await listener.AcceptAsync("vm", TestContext.Current.CancellationToken);

        Assert.Equal(HvSocketListenerOptions.Default.ServiceId, Assert.Single(created).ServiceId);
    }

    private sealed class StubListener : IGuestConnectionListener
    {
        public GuestTransportKind Kind => GuestTransportKind.Loopback;

        public ValueTask<GuestConnection> AcceptAsync(string vmId, CancellationToken ct) =>
            ValueTask.FromResult(new GuestConnection(vmId, GuestTransportKind.Loopback, new MemoryStream()));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FixedSource(string value) : IHyperVServiceGuidSource
    {
        public string Value { get; set; } = value;

        public bool Fail { get; set; }

        public ValueTask<JsonElement?> ReadAsync(CancellationToken ct)
        {
            if (Fail)
            {
                throw new InvalidOperationException("store down");
            }

            using var json = JsonDocument.Parse(JsonSerializer.Serialize(Value));
            return ValueTask.FromResult<JsonElement?>(json.RootElement.Clone());
        }
    }

    /// <summary>A source whose stored value the settings store refuses, which the listener treats as the default.</summary>
    private sealed class RejectingSource : IHyperVServiceGuidSource
    {
        public ValueTask<JsonElement?> ReadAsync(CancellationToken ct) =>
            throw new InvalidSettingValueException("vm.transport.service_guid", "rejected by the store");
    }
}
