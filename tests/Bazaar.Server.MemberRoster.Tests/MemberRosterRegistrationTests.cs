using Bazaar.Server.MemberRoster.Postgres;
using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.MemberRoster.Tests;

public sealed class MemberRosterRegistrationTests
{
    [Fact]
    public async Task Postgres_provider_supplies_the_row_source_behind_the_admin_roster()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=none");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarMemberRoster();
        services.AddBazaarMemberRosterPostgres();
        await using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresMemberRowSource>(provider.GetRequiredService<IMemberRowSource>());
        Assert.IsType<AdminMemberRoster>(provider.GetRequiredService<IAdminMemberRoster>());
    }

    [Fact]
    public void Feature_registration_alone_does_not_build_a_row_source()
    {
        var services = new ServiceCollection();
        services.AddBazaarMemberRoster();
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IMemberRowSource));
    }
}
