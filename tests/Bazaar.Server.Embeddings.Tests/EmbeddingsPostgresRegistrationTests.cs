using Bazaar.Server.Embeddings.Indexing;
using Bazaar.Server.Embeddings.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Embeddings.Tests;

/// <summary>The Postgres stores are registered by the provider project, not by the neutral component (registration only, no database).</summary>
public sealed class EmbeddingsPostgresRegistrationTests
{
    [Fact]
    public void The_component_registers_no_postgres_store()
    {
        var services = new ServiceCollection();

        new EmbeddingsComponent().AddServices(services, new ConfigurationBuilder().Build());

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IEmbeddingProfileStore));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IEmbeddingIndexStore));
    }

    [Fact]
    public void The_postgres_provider_registers_both_stores()
    {
        var services = new ServiceCollection();

        services.AddBazaarEmbeddingsPostgres();

        Assert.Equal(typeof(PostgresEmbeddingProfileStore), Assert.Single(services, d => d.ServiceType == typeof(IEmbeddingProfileStore)).ImplementationType);
        Assert.Equal(typeof(PostgresEmbeddingIndexStore), Assert.Single(services, d => d.ServiceType == typeof(IEmbeddingIndexStore)).ImplementationType);
    }

    [Fact]
    public void The_postgres_provider_does_not_replace_an_existing_registration()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingProfileStore, FakeProfileStore>();

        services.AddBazaarEmbeddingsPostgres();

        Assert.Equal(typeof(FakeProfileStore), Assert.Single(services, d => d.ServiceType == typeof(IEmbeddingProfileStore)).ImplementationType);
    }
}
