using Bazaar.Degradation;
using Bazaar.OfflineSync;
using Bazaar.Server.OfflineSync;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OfflineSync.Tests;

/// <summary>A host with no database refuses offline batches fail-closed and reports the gap; it never keeps sync state in memory (owner, 2026-12-06).</summary>
public sealed class OfflineSyncNoDatabaseTests
{
    private static readonly Guid _device = Guid.Parse("6f1d0a52-8f7e-4c3b-9a71-2d5e4b8c9f01");

    private sealed class Parts : IDegradedParts
    {
        public List<string> Names { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Names.Add(moduleId + ":" + part);

        public IReadOnlyList<DegradedPart> Snapshot() => [];
    }

    private sealed class Auth : IOfflineSyncRequestAuthenticator
    {
        public ValueTask<OfflineSyncAuthResult> AuthenticateAsync(HttpContext http, CancellationToken cancellationToken) =>
            ValueTask.FromResult(OfflineSyncAuthResult.Success(new OfflineSyncCaller(Guid.NewGuid(), _device)));
    }

    [Fact]
    public async Task Default_registration_uses_unavailable_parts_and_the_processor_refuses_before_merging()
    {
        var parts = new Parts();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(parts);
        services.AddBazaarOfflineSync();
        using var sp = services.BuildServiceProvider();

        Assert.IsType<UnavailableOfflineSyncStore>(sp.GetRequiredService<IOfflineSyncStore>());
        Assert.IsType<UnavailableOfflineMergeAudit>(sp.GetRequiredService<IOfflineMergeAudit>());
        Assert.IsType<UnavailableOfflineWriteScopeFactory>(sp.GetRequiredService<IOfflineWriteScopeFactory>());
        var rule = new FakeRule(OfflineDataClass.Preference);
        var batch = Make.Batch(_device, [Make.Write(_device, 1)]);

        await Assert.ThrowsAsync<PartUnavailableException>(() =>
            Make.Processor(sp.GetRequiredService<IOfflineSyncStore>(), [rule]).ProcessAsync(batch, TestContext.Current.CancellationToken).AsTask());
        Assert.Empty(rule.Applied);
        Assert.Contains("offline-sync:store", parts.Names);
        Assert.Contains("offline-sync:merge-audit", parts.Names);
        Assert.Contains("offline-sync:write-scope", parts.Names);
    }

    [Fact]
    public async Task The_batch_endpoint_answers_503_unavailable_when_the_store_is_unavailable()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOfflineSyncRequestAuthenticator>(new Auth());
        using var sp = services.BuildServiceProvider();
        var part = new DegradedPart("offline-sync", "store", ["x"]);
        var processor = Make.Processor(new UnavailableOfflineSyncStore(part), [new FakeRule(OfflineDataClass.Preference)]);
        var handler = new OfflineSyncBatchHandler(sp, processor);
        var json = System.Text.Json.JsonSerializer.Serialize(
            OfflineSyncWire.ToDto(Make.Batch(_device, [Make.Write(_device, 1)])), OfflineSyncWireContext.Default.OfflineBatchRequestDto);
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        http.Request.Body = new MemoryStream(bytes);
        http.Request.ContentLength = bytes.Length;
        http.Response.Body = new MemoryStream();

        var result = await handler.HandleAsync(http);
        await result.ExecuteAsync(http);

        Assert.Equal(503, http.Response.StatusCode);
    }
}
