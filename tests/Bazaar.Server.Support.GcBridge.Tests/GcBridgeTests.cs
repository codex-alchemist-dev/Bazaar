using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Support.Abstractions;
using Bazaar.Server.Support.GcBridge;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Support.GcBridge.Tests;

public sealed class GcBridgeTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;
    private static readonly Guid _gc = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTimeOffset _at = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeWriter : IGcLogWriter
    {
        public List<AppendRequest> Requests { get; } = [];

        public Exception? Throw { get; set; }

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Requests.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Requests.Count, Guid.NewGuid(), false, _at));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FixedTarget(Guid? gc) : IGcBridgeTarget
    {
        public Task<Guid?> ResolveAsync(CancellationToken ct) => Task.FromResult(gc);
    }

    private sealed class FakeSettings(string value) : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromResult((T)(object)value);

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static SupportEvent Event(SupportEventKind kind, string subject = "Printer on fire", TicketStatus status = TicketStatus.Open) =>
        new(kind, new TicketId("TKT-ABCDEFGHJKMN"), subject, status, Principal.User("someone"), _at);

    [Fact]
    public void Manifest_is_an_optional_adapter_that_depends_on_support_and_gc()
    {
        var m = GcBridgeComponent.ManifestDefinition;

        Assert.Equal("support-gc-bridge", m.Id);
        Assert.Equal(ComponentKind.Adapter, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["support", "gc"], m.DependsOn);
    }

    [Fact]
    public void Registration_adds_an_event_sink_and_the_gc_id_setting()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGcLogWriter>(new FakeWriter());
        new GcBridgeComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        Assert.Single(sp.GetServices<ISupportEventSink>().OfType<GcBridgeEventSink>());
        Assert.Contains(sp.GetServices<ISettingContribution>().SelectMany(c => c.Settings), s => s.Name == "support.gc_bridge.gc_id");
    }

    [Fact]
    public async Task An_opened_ticket_becomes_one_system_event_with_the_id_and_subject_only()
    {
        var writer = new FakeWriter();
        var sink = new GcBridgeEventSink(new FixedTarget(_gc), writer);

        await sink.OnEventAsync(Event(SupportEventKind.Opened), _ct);

        var r = Assert.Single(writer.Requests);
        Assert.Equal(_gc, r.GcId);
        Assert.Equal(GcEventKinds.System, r.Kind);
        Assert.Equal(AuthorKind.System, r.AuthorKind);
        Assert.Equal(SourceTrust.System, r.SourceTrust);
        Assert.True(r.TaintedAtWrite);
        Assert.Null(r.Message);
        using var json = JsonDocument.Parse(r.PayloadJson!);
        var root = json.RootElement;
        Assert.Equal("support_ticket", root.GetProperty("type").GetString());
        Assert.Equal("opened", root.GetProperty("event").GetString());
        Assert.Equal("TKT-ABCDEFGHJKMN", root.GetProperty("ticket").GetString());
        Assert.Equal("Printer on fire", root.GetProperty("subject").GetString());
        Assert.Equal(5, root.EnumerateObject().Count());
        Assert.Equal(1, sink.Written);
    }

    [Fact]
    public async Task With_no_gc_chosen_nothing_is_written()
    {
        var writer = new FakeWriter();
        var sink = new GcBridgeEventSink(new FixedTarget(null), writer);

        await sink.OnEventAsync(Event(SupportEventKind.Opened), _ct);

        Assert.Empty(writer.Requests);
        Assert.Equal(1, sink.Skipped);
    }

    [Theory]
    [InlineData(SupportEventKind.Message)]
    [InlineData(SupportEventKind.LinkAdded)]
    public async Task Message_and_link_events_are_not_mirrored(SupportEventKind kind)
    {
        var writer = new FakeWriter();
        var sink = new GcBridgeEventSink(new FixedTarget(_gc), writer);

        await sink.OnEventAsync(Event(kind), _ct);

        Assert.Empty(writer.Requests);
    }

    [Theory]
    [InlineData(SupportEventKind.Assigned)]
    [InlineData(SupportEventKind.Reassigned)]
    [InlineData(SupportEventKind.StatusChanged)]
    [InlineData(SupportEventKind.AutoClosed)]
    public async Task Lifecycle_events_are_mirrored(SupportEventKind kind)
    {
        var writer = new FakeWriter();
        var sink = new GcBridgeEventSink(new FixedTarget(_gc), writer);

        await sink.OnEventAsync(Event(kind, status: TicketStatus.Resolved), _ct);

        Assert.Single(writer.Requests);
    }

    [Fact]
    public async Task The_client_message_id_is_stable_so_a_replay_is_idempotent()
    {
        var writer = new FakeWriter();
        var sink = new GcBridgeEventSink(new FixedTarget(_gc), writer);

        await sink.OnEventAsync(Event(SupportEventKind.Opened), _ct);
        await sink.OnEventAsync(Event(SupportEventKind.Opened), _ct);

        Assert.Equal(writer.Requests[0].ClientMsgId, writer.Requests[1].ClientMsgId);
        Assert.True(writer.Requests[0].ClientMsgId.Length <= AppendRequest.MaxClientMsgIdLength);
    }

    [Theory]
    [InlineData(typeof(GcNotFoundException))]
    [InlineData(typeof(GcArchivedException))]
    public async Task A_missing_or_archived_gc_never_breaks_the_ticket_change(Type type)
    {
        var writer = new FakeWriter { Throw = (Exception)Activator.CreateInstance(type, _gc)! };
        var sink = new GcBridgeEventSink(new FixedTarget(_gc), writer);

        await sink.OnEventAsync(Event(SupportEventKind.Opened), _ct);

        Assert.Equal(1, sink.Failed);
        Assert.Equal(0, sink.Written);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        var writer = new FakeWriter { Throw = new OperationCanceledException() };
        var sink = new GcBridgeEventSink(new FixedTarget(_gc), writer);

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await sink.OnEventAsync(Event(SupportEventKind.Opened), _ct));
    }

    [Theory]
    [InlineData("11111111-2222-3333-4444-555555555555", true)]
    [InlineData("", false)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)]
    public async Task The_settings_target_reads_a_guid_and_treats_anything_else_as_unset(string value, bool resolved)
    {
        var target = new SettingsGcBridgeTarget(new FakeSettings(value));

        Assert.Equal(resolved, (await target.ResolveAsync(_ct)).HasValue);
    }

    [Fact]
    public async Task With_no_settings_store_the_target_is_unset()
    {
        Assert.Null(await new SettingsGcBridgeTarget().ResolveAsync(_ct));
    }

    [Fact]
    public void The_setting_rejects_a_value_that_is_not_a_guid()
    {
        Assert.NotNull(GcBridgeSettings.GcId.CheckValue(JsonElement.Parse("\"not-a-guid\"")));
        Assert.Null(GcBridgeSettings.GcId.CheckValue(JsonElement.Parse("\"\"")));
    }
}
