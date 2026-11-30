using Bazaar.Server.Host.Composition;
using Bazaar.Server.ProgramLogs;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Host.Tests;

public sealed class ProgramLogsCompositionTests
{
    private static IConfiguration Config(string dataRoot) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ProgramLogsComponent.DataRootKey] = dataRoot })
            .Build();

    [Fact]
    public void Program_logs_is_a_feature_in_the_host_list_with_a_valid_order()
    {
        var component = HostComponents.All.Single(c => c.Manifest.Id == "program-logs");

        Assert.IsType<ProgramLogsComponent>(component);
        Assert.Equal(ComponentKind.Feature, component.Manifest.Kind);
        Assert.Contains("program-logs", ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id));
    }

    [Fact]
    public void Host_graph_resolves_the_log_buffer_and_its_logger_provider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var root = Path.Combine(Path.GetTempPath(), "bazaar-host-programlogs-" + Guid.NewGuid().ToString("N"));
        HostComponents.All.Single(c => c.Manifest.Id == "program-logs").AddServices(services, Config(root));

        using var provider = services.BuildServiceProvider();

        var buffer = provider.GetRequiredService<ProgramLogBuffer>();
        Assert.Equal(0, buffer.DroppedCount);
        Assert.Contains(provider.GetServices<ILoggerProvider>(), p => p is ProgramLogLoggerProvider);
        Assert.False(Directory.Exists(root), "building the graph must not create the log root");
    }
}
