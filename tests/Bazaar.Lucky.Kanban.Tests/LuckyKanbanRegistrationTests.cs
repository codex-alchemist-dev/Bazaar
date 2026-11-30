using Bazaar.Lucky.Kanban;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Lucky.Kanban.Tests;

public sealed class LuckyKanbanRegistrationTests
{
    [Fact]
    public void Without_a_task_service_the_card_writer_resolves_to_null()
    {
        var services = new ServiceCollection();
        services.AddBazaarLuckyKanban();

        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<ILuckyCardWriter>());
    }

    [Fact]
    public void Registration_keeps_an_existing_card_writer()
    {
        var services = new ServiceCollection();
        var existing = new FakeWriter();
        services.AddSingleton<ILuckyCardWriter>(existing);
        services.AddBazaarLuckyKanban();

        using var provider = services.BuildServiceProvider();
        Assert.Same(existing, provider.GetRequiredService<ILuckyCardWriter>());
    }

    [Fact]
    public void Manifest_depends_on_lucky_and_softly_on_kanban()
    {
        Assert.Equal("lucky-kanban", LuckyKanbanComponent.ManifestDefinition.Id);
        Assert.Equal(["lucky"], LuckyKanbanComponent.ManifestDefinition.DependsOn);
        Assert.Equal(["kanban"], LuckyKanbanComponent.ManifestDefinition.SoftDependsOn);
    }

    private sealed class FakeWriter : ILuckyCardWriter
    {
        public Task<Guid> CreateCardAsync(Guid projectId, Guid gcId, Guid messageId, string title, CancellationToken ct) =>
            Task.FromResult(Guid.Empty);
    }
}
