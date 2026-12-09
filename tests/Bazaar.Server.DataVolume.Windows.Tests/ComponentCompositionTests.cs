using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DataVolume.Windows.Tests;

/// <summary>
/// Proves on any OS that the DI wiring of the Windows component builds the same object graph the old <c>CreateDefault()</c> path built.
/// The platform guard is injected, and the types' constructors only store their seams, so no Windows API runs here.
/// </summary>
public sealed class ComponentCompositionTests
{
    private const BindingFlags _instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static ServiceProvider Compose(bool isWindows)
    {
        var services = new ServiceCollection();
        new WindowsDataVolumeComponent(() => isWindows).AddServices(services, new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    // Called by reflection so the Windows-only attribute on CreateDefault does not trip the platform analyser on Linux.
    private static object Default(Type type) =>
        type.GetMethod("CreateDefault", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, type == typeof(BitLockerVhdxDataVolumeOperator) ? [null] : [])!;

    private static Dictionary<string, object?> Fields(object instance) =>
        instance.GetType().GetFields(_instance).ToDictionary(f => f.Name, f => f.GetValue(instance));

    private static object SeamRunner(object seam) =>
        seam.GetType().GetFields(_instance).Single(f => f.FieldType == typeof(ICommandRunner)).GetValue(seam)!;

    [Fact]
    public void The_provider_has_the_same_seam_types_as_create_default()
    {
        using var provider = Compose(isWindows: true);

        var resolved = Assert.IsType<BitLockerVhdxDataVolumeProvider>(provider.GetRequiredService<IDataVolumeProvider>());
        var expected = Fields(Default(typeof(BitLockerVhdxDataVolumeProvider)));
        var actual = Fields(resolved);

        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var (name, value) in expected)
            Assert.Equal(value!.GetType(), actual[name]!.GetType());
        Assert.Equal("NativeMountPointReader", actual["_mounts"]!.GetType().Name);
        Assert.Equal("NamedPipeVolumeStatusChannel", actual["_channel"]!.GetType().Name);
    }

    [Fact]
    public void The_operator_has_the_same_seam_types_and_default_options_as_create_default()
    {
        using var provider = Compose(isWindows: true);

        var resolved = Assert.IsType<BitLockerVhdxDataVolumeOperator>(provider.GetRequiredService<IDataVolumeOperator>());
        var expected = Fields(Default(typeof(BitLockerVhdxDataVolumeOperator)));
        var actual = Fields(resolved);

        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var (name, value) in expected)
            Assert.Equal(value!.GetType(), actual[name]!.GetType());
        Assert.Equal((BitLockerVhdxOperatorOptions)expected["_options"]!, (BitLockerVhdxOperatorOptions)actual["_options"]!);
    }

    [Fact]
    public void The_operator_shares_one_command_runner_with_its_seams_as_create_default_does()
    {
        using var provider = Compose(isWindows: true);

        var runner = provider.GetRequiredService<ICommandRunner>();
        Assert.IsType<ProcessCommandRunner>(runner);
        var op = Fields(provider.GetRequiredService<IDataVolumeOperator>());
        Assert.Same(runner, op["_runner"]);
        Assert.Same(runner, SeamRunner(op["_disks"]!));
        Assert.Same(runner, SeamRunner(op["_volumes"]!));

        var created = Fields(Default(typeof(BitLockerVhdxDataVolumeOperator)));
        Assert.Same(created["_runner"], SeamRunner(created["_disks"]!));
        Assert.Same(created["_runner"], SeamRunner(created["_volumes"]!));
    }

    [Fact]
    public void Both_registrations_resolve_to_one_singleton_each_and_report_the_bitlocker_kind()
    {
        using var provider = Compose(isWindows: true);

        Assert.Same(provider.GetRequiredService<IDataVolumeProvider>(), provider.GetRequiredService<IDataVolumeProvider>());
        Assert.Same(provider.GetRequiredService<IDataVolumeOperator>(), provider.GetRequiredService<IDataVolumeOperator>());
        Assert.Equal("bitlocker-vhdx", provider.GetRequiredService<IDataVolumeProvider>().Kind);
        Assert.Equal("bitlocker-vhdx", provider.GetRequiredService<IDataVolumeOperator>().Kind);
    }

    [Fact]
    public void The_component_registers_nothing_when_the_guard_says_not_windows()
    {
        var services = new ServiceCollection();

        new WindowsDataVolumeComponent(() => false).AddServices(services, new ConfigurationBuilder().Build());

        // Only the module's health registration remains; no provider, operator or Windows tool is wired.
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IDataVolumeProvider) || d.ServiceType == typeof(IDataVolumeOperator)
            || d.ServiceType == typeof(ICommandRunner) || d.ServiceType == typeof(IBitLockerVolumes) || d.ServiceType == typeof(IVirtualDisks)
            || d.ServiceType == typeof(IMountPointReader) || d.ServiceType == typeof(IVolumeStatusChannel));
    }
}
