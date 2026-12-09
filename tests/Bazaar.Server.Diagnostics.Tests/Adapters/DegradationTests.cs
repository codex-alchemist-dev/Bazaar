using Bazaar.Contracts.Telemetry;
using Bazaar.Contracts.Wire;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Diagnostics.Adapters;
using Bazaar.Server.Wire.Connection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Diagnostics.Tests.Adapters;

/// <summary>Without the crash stores (the diagnostics-postgres provider), the adapters register, build and answer "unavailable" (docs/design/BAZAAR-COMPONENTS.md section 4.3).</summary>
public sealed class DegradationTests
{
    private static ServiceProvider BuildWithoutStores()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBazaarDiagnosticsModule(new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Wire_handlers_that_need_the_stores_answer_unsupported_and_the_rest_resolve()
    {
        using var sp = BuildWithoutStores();

        var handlers = sp.GetServices<IWireRequestHandler>().ToArray();

        var submit = Assert.Single(handlers, h => h.Type == CrashWireTypes.Submit);
        Assert.IsType<UnavailableCrashWireHandler>(submit);
        Assert.IsType<UnavailableCrashWireHandler>(Assert.Single(handlers, h => h.Type == CrashWireTypes.AttachmentEnd));
    }

    [Fact]
    public async Task Erasure_reports_failure_when_the_stores_are_missing_so_it_is_never_called_complete()
    {
        using var sp = BuildWithoutStores();

        var participant = Assert.Single(sp.GetServices<IErasureParticipant>(), p => p.Name == "crash-reports");
        var result = await participant.EraseAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal(ErasureParticipantStatus.Failed, result.Status);
    }
}
