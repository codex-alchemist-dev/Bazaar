using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditAnomaly.Postgres.Tests;

public sealed class ComponentTests
{
    private static IConfiguration Config(params (string, string)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2))).Build();

    [Fact]
    public void The_module_is_off_by_default_and_its_providers_follow_it()
    {
        Assert.False(AuditAnomalyComponent.ManifestDefinition.EnabledByDefault);
        Assert.False(AuditAnomalyPostgresComponent.ManifestDefinition.EnabledByDefault);
        Assert.Equal(["audit-anomaly"], AuditAnomalyPostgresComponent.ManifestDefinition.DependsOn);
    }

    [Fact]
    public void Unbound_ports_fail_with_a_clear_message_and_biometric_fails_closed()
    {
        var services = new ServiceCollection();
        AuditAnomalyComponent.AddBazaarAuditAnomaly(services, Config());
        using var sp = services.BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IContainmentStore>());
        Assert.Contains("IContainmentStore", ex.Message);
        Assert.IsType<FailClosedBiometricCheck>(sp.GetRequiredService<IBiometricCheck>());
        Assert.False(sp.GetRequiredService<AnomalySettings>().AutoContainmentEnabled);
    }

    [Fact]
    public void Settings_come_from_configuration_and_the_undo_window_floor_holds()
    {
        var services = new ServiceCollection();
        AuditAnomalyComponent.AddBazaarAuditAnomaly(services, Config((AuditAnomalyComponent.AutoContainmentKey, "true"), (AuditAnomalyComponent.UndoWindowKey, "00:00:01")));
        using var sp = services.BuildServiceProvider();

        var settings = sp.GetRequiredService<AnomalySettings>();
        Assert.True(settings.AutoContainmentEnabled);
        Assert.Equal(AnomalySettings.UndoWindowFloor, settings.EffectiveUndoWindow);
    }
}
