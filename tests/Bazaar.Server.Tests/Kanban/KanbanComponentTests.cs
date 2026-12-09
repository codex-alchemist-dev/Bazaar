using System.Text.Json;
using Bazaar.Contracts.Gateway;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Security.Policy;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Tests.Kanban;

public class KanbanComponentTests
{
    [Fact]
    public void Kanban_manifest_is_a_feature_with_no_dependencies()
    {
        var manifest = new KanbanComponent().Manifest;

        Assert.Equal("kanban", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.Empty(manifest.DependsOn);
    }

    [Fact]
    public void Kanban_services_resolve_once_the_kernel_provides_a_data_source()
    {
        // NpgsqlDataSource.Create does not connect, so no database is needed to resolve the service graph.
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddSingleton<Bazaar.Server.ColumnSeal.IColumnSealer>(Bazaar.Server.Tests.Souls.SoulDb.Shared);
        services.AddBazaarRyuseiFudaPostgres(new ConfigurationBuilder().Build());

        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new KanbanComponent()]);

        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<TaskService>());
        Assert.Same(provider.GetRequiredService<IKanbanTaskStore>(), provider.GetRequiredService<IKanbanTaskStore>());
    }

    [Fact]
    public void Kanban_registers_the_board_read_and_the_owner_move_handlers()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddSingleton<Bazaar.Server.ColumnSeal.IColumnSealer>(Bazaar.Server.Tests.Souls.SoulDb.Shared);
        services.AddBazaarRyuseiFudaPostgres(new ConfigurationBuilder().Build());

        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new KanbanComponent()]);

        using var provider = services.BuildServiceProvider();
        var types = provider.GetServices<Bazaar.Server.Wire.Connection.IWireRequestHandler>().Select(h => h.Type).ToList();
        Assert.Contains(Bazaar.Contracts.Wire.WireTypes.BoardSnapshot, types);
        Assert.Contains(Bazaar.Contracts.Wire.WireTypes.BoardMove, types);
        Assert.Contains(Bazaar.Contracts.Wire.WireTypes.BoardAssign, types);
        Assert.Contains(Bazaar.Contracts.Wire.WireTypes.BoardCreate, types);
        Assert.Contains(Bazaar.Contracts.Wire.WireTypes.BoardCardCreate, types);
        Assert.Contains(Bazaar.Contracts.Wire.WireTypes.BoardEdge, types);
        Assert.Contains(Bazaar.Contracts.Wire.WireTypes.BoardCriteriaAdd, types);
    }

    [Fact]
    public void Kanban_transition_is_registered_as_a_runnable_tool_under_its_model_name()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddSingleton<Bazaar.Server.ColumnSeal.IColumnSealer>(Bazaar.Server.Tests.Souls.SoulDb.Shared);
        services.AddBazaarRyuseiFudaPostgres(new ConfigurationBuilder().Build());
        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new KanbanComponent()]);
        using var provider = services.BuildServiceProvider();

        // The turn path builds its registry exactly this way (AgentTurnsComponent).
        var registry = new ToolRegistry(provider.GetServices<ToolRegistration>().Select(r => (r.Name, r.Tool)));

        Assert.True(registry.TryGet("kanban.transition", out var tool));
        Assert.Same(provider.GetRequiredService<KanbanTransitionTool>(), tool);
        Assert.True(registry.TryGet("kanban.add_criteria", out var addCriteria));
        Assert.Same(provider.GetRequiredService<KanbanAddCriteriaTool>(), addCriteria);
    }

    [Fact]
    public void Kanban_transition_has_a_policy_entry_so_the_fail_closed_policy_can_allow_it()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddSingleton<Bazaar.Server.ColumnSeal.IColumnSealer>(Bazaar.Server.Tests.Souls.SoulDb.Shared);
        services.AddBazaarRyuseiFudaPostgres(new ConfigurationBuilder().Build());
        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new KanbanComponent()]);
        using var provider = services.BuildServiceProvider();

        var capabilities = CapabilityRegistry.Create(provider.GetServices<ToolCapability>());

        Assert.True(capabilities.TryGet(KanbanTransitionTool.ToolName, out var capability));
        Assert.Equal(ToolTier.AutonomousWithNotice, capability.Tier);
        Assert.Equal(SessionRoles.Actor, capability.Roles);
        Assert.NotNull(capability.Rate);
        Assert.True(capabilities.TryGet(KanbanAddCriteriaTool.ToolName, out var addCriteria));
        Assert.Equal(SessionRoles.Actor, addCriteria.Roles);
        Assert.NotNull(addCriteria.Rate);
    }

    [Fact]
    public void Kanban_transition_has_a_definition_the_catalogue_accepts()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddSingleton<Bazaar.Server.ColumnSeal.IColumnSealer>(Bazaar.Server.Tests.Souls.SoulDb.Shared);
        services.AddBazaarRyuseiFudaPostgres(new ConfigurationBuilder().Build());
        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new KanbanComponent()]);
        using var provider = services.BuildServiceProvider();
        var registry = new ToolRegistry(provider.GetServices<ToolRegistration>().Select(r => (r.Name, r.Tool)));

        var definitions = ToolCatalogue.Build(provider.GetServices<ModelToolDefinition>(), registry);
        Assert.Contains(definitions, d => d.Name == "kanban.add_criteria");
        var definition = Assert.Single(definitions, d => d.Name == "kanban.transition");

        Assert.Equal("kanban.transition", definition.Name);
        using var schema = JsonDocument.Parse(definition.ParametersJsonSchema);
        var required = schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
        Assert.Equal(["taskId", "to", "expectedVersion"], required);
        var columns = schema.RootElement.GetProperty("properties").GetProperty("to").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
        Assert.Equal(["backlog", "ready", "in_progress", "review", "done"], columns);
    }
}
