using Bazaar.Roles.Abstractions;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditView.Tests;

public sealed class AuditViewComponentTests
{
    private static readonly string[] _dependsOn = ["audit", "roles"];

    [Fact]
    public void Manifest_needs_the_audit_log_and_roles_and_provides_the_viewer()
    {
        var manifest = new AuditViewComponent().Manifest;

        Assert.Equal("audit-view", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Feature, manifest.Kind);
        Assert.Equal(_dependsOn, manifest.DependsOn);
        Assert.Contains("feature:audit-view", manifest.Provides);
    }

    [Fact]
    public void The_viewer_resolves_once_the_log_permissions_and_source_are_registered()
    {
        using var sp = Build(withSource: true);

        Assert.NotNull(sp.GetRequiredService<IAuditViewService>());
    }

    [Fact]
    public void Without_a_source_the_viewer_does_not_resolve()
    {
        using var sp = Build(withSource: false);

        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IAuditViewService>());
    }

    private static ServiceProvider Build(bool withSource)
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IAuditLog>(new NullAuditLog());
        services.AddSingleton<IPermissionChecker>(new NoPermissions());
        if (withSource)
        {
            services.AddSingleton<IAuditViewSource>(new EmptySource());
        }

        new AuditViewComponent().AddServices(services, configuration);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private sealed class NullAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoPermissions : IPermissionChecker
    {
        public Task<bool> IsAllowedAsync(Guid principalId, PrincipalKind kind, Capability capability, Scope scope, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class EmptySource : IAuditViewSource
    {
        public Task<IReadOnlyList<AuditSourceRow>> ReadAsync(AuditSourceQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AuditSourceRow>>([]);
    }
}
