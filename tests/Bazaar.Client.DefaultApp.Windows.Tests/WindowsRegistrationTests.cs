using Bazaar.Client.DefaultApp.Windows;

namespace Bazaar.Client.DefaultApp.Windows.Tests;

/// <summary>An in-memory registry, so the plan and registrar run on any OS.</summary>
internal sealed class FakeRegistry : IRegistryStore
{
    public Dictionary<(string Key, string Name), string> Values { get; } = [];
    public List<string> Writes { get; } = [];
    public List<string> DeletedKeys { get; } = [];
    public List<(string Key, string Name)> DeletedValues { get; } = [];

    public void SetValue(string keyPath, string name, string data)
    {
        Values[(keyPath, name)] = data;
        Writes.Add(keyPath + @"\" + name);
    }

    public string? GetValue(string keyPath, string name) => Values.TryGetValue((keyPath, name), out var v) ? v : null;

    public void DeleteKeyTree(string keyPath)
    {
        DeletedKeys.Add(keyPath);
        foreach (var k in Values.Keys.Where(k => k.Key == keyPath || k.Key.StartsWith(keyPath + @"\", StringComparison.Ordinal)).ToList())
        {
            Values.Remove(k);
        }
    }

    public void DeleteValue(string keyPath, string name)
    {
        DeletedValues.Add((keyPath, name));
        Values.Remove((keyPath, name));
    }
}

internal sealed class FakeLauncher : IShellLauncher
{
    public List<string> Opened { get; } = [];

    public void OpenSettingsUri(string uri)
    {
        if (!WindowsSettingsPages.IsAllowed(uri))
        {
            throw new ArgumentException("refused", nameof(uri));
        }

        Opened.Add(uri);
    }
}

public sealed class WindowsRegistrationTests
{
    private static WindowsDefaultAppSettings Settings() => new() { ExecPath = @"V:\TOOL\Bazaar\Bazaar.Client.Windows.exe" };

    [Fact]
    public void Install_plan_writes_the_handler_command_and_capabilities_under_hkcu()
    {
        var plan = WindowsRegistryPlan.Install(Settings());

        var command = plan.Writes.Single(w => w.KeyPath == @"Software\Classes\Bazaar.Url\shell\open\command");
        Assert.Equal(@"""V:\TOOL\Bazaar\Bazaar.Client.Windows.exe"" ""%1""", command.Data);
        Assert.Contains(plan.Writes, w => w.KeyPath == @"Software\Classes\Bazaar.Url" && w.Name == "URL Protocol");
        Assert.Contains(plan.Writes, w => w.KeyPath == @"Software\Bazaar\Capabilities\UrlAssociations" && w.Name == "bazaar" && w.Data == "Bazaar.Url");
        Assert.Contains(plan.Writes, w => w.KeyPath == @"Software\RegisteredApplications" && w.Name == "Bazaar" && w.Data == @"Software\Bazaar\Capabilities");
        Assert.All(plan.Writes, w => Assert.StartsWith("Software\\", w.KeyPath, StringComparison.Ordinal));
    }

    [Fact]
    public void Install_plan_never_writes_user_choice()
    {
        var plan = WindowsRegistryPlan.Install(Settings());

        Assert.DoesNotContain(plan.Writes, w => w.KeyPath.Contains("UserChoice", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(plan.Writes, w => w.KeyPath.Contains("UrlAssociations\\bazaar", StringComparison.Ordinal) && w.Name == "ProgId");
    }

    [Fact]
    public void Uninstall_plan_removes_only_what_install_writes()
    {
        var plan = WindowsRegistryPlan.Uninstall(Settings());

        Assert.Empty(plan.Writes);
        Assert.Equal([@"Software\Classes\Bazaar.Url", @"Software\Bazaar\Capabilities"], plan.KeysToDelete);
        Assert.Equal([(@"Software\RegisteredApplications", "Bazaar")], plan.ValuesToDelete);
    }

    [Theory]
    [InlineData("relative\\Bazaar.exe")]
    [InlineData("C:\\bad\"path\\Bazaar.exe")]
    [InlineData("C:\\with\nnewline.exe")]
    public void Settings_refuse_unsafe_exec_paths(string exec)
    {
        Assert.Throws<ArgumentException>(() => new WindowsDefaultAppSettings { ExecPath = exec }.Validate());
    }

    [Theory]
    [InlineData("https")]
    [InlineData("ms-settings")]
    [InlineData("Bazaar")]
    [InlineData("")]
    public void Settings_refuse_reserved_or_malformed_schemes(string scheme)
    {
        Assert.Throws<ArgumentException>(() => new WindowsDefaultAppSettings { ExecPath = @"C:\b.exe", UrlScheme = scheme }.Validate());
    }

    [Theory]
    [InlineData(@"Software\Classes\Bazaar")]
    [InlineData(@"Software\Microsoft\Windows\UserChoice")]
    [InlineData(@"HKLM\Software\Bazaar")]
    public void Settings_refuse_capability_keys_outside_the_allowed_area(string key)
    {
        Assert.Throws<ArgumentException>(() => new WindowsDefaultAppSettings { ExecPath = @"C:\b.exe", CapabilitiesKey = key }.Validate());
    }

    [Fact]
    public async Task Register_leaves_the_state_not_default_until_the_user_chooses()
    {
        var store = new FakeRegistry();
        var registrar = new WindowsDefaultAppRegistrar(Settings(), store, new FakeLauncher());

        var status = await registrar.RegisterAsync(CancellationToken.None);

        Assert.Equal(DefaultAppState.NotDefault, status.State);
        Assert.NotNull(status.Guidance);
        Assert.DoesNotContain(store.Writes, w => w.Contains("UserChoice", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Query_reports_registered_only_when_windows_records_the_user_choice()
    {
        var store = new FakeRegistry();
        var registrar = new WindowsDefaultAppRegistrar(Settings(), store, new FakeLauncher());
        await registrar.RegisterAsync(CancellationToken.None);

        store.Values[(WindowsRegistryPlan.UserChoiceKey("bazaar"), "ProgId")] = "Bazaar.Url";
        var status = await registrar.QueryAsync(CancellationToken.None);

        Assert.Equal(DefaultAppState.Registered, status.State);
        Assert.Null(status.Guidance);
    }

    [Fact]
    public async Task Query_before_register_says_not_registered()
    {
        var registrar = new WindowsDefaultAppRegistrar(Settings(), new FakeRegistry(), new FakeLauncher());

        var status = await registrar.QueryAsync(CancellationToken.None);

        Assert.Equal(DefaultAppState.NotDefault, status.State);
        Assert.Contains("not registered", status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_default_apps_opens_only_the_allowlisted_page()
    {
        var launcher = new FakeLauncher();
        var registrar = new WindowsDefaultAppRegistrar(Settings(), new FakeRegistry(), launcher);

        await registrar.OpenDefaultAppsAsync(CancellationToken.None);

        Assert.Equal([WindowsSettingsPages.DefaultApps], launcher.Opened);
        Assert.False(WindowsSettingsPages.IsAllowed("ms-settings:network"));
    }

    [Fact]
    public async Task Unregister_deletes_only_the_planned_keys()
    {
        var store = new FakeRegistry();
        var registrar = new WindowsDefaultAppRegistrar(Settings(), store, new FakeLauncher());
        await registrar.RegisterAsync(CancellationToken.None);
        store.Values[(WindowsRegistryPlan.UserChoiceKey("bazaar"), "ProgId")] = "Bazaar.Url";

        var status = await registrar.UnregisterAsync(CancellationToken.None);

        Assert.Equal(DefaultAppState.NotDefault, status.State);
        Assert.Equal([@"Software\Classes\Bazaar.Url", @"Software\Bazaar\Capabilities"], store.DeletedKeys);
        Assert.DoesNotContain(store.DeletedKeys, k => k.Contains("UserChoice", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(WindowsRegistryPlan.UserChoiceKey("bazaar"), store.Values.Keys.Single().Key);
    }

    [Fact]
    public async Task Command_line_status_succeeds_only_when_registered_and_ignores_bazaar_links()
    {
        var store = new FakeRegistry();
        var registrar = new WindowsDefaultAppRegistrar(Settings(), store, new FakeLauncher());
        using var output = new StringWriter();

        Assert.Null(await WindowsDefaultAppCommandLine.TryRunAsync(["bazaar://signin?x=1"], registrar, output, CancellationToken.None));
        Assert.Equal(1, await WindowsDefaultAppCommandLine.TryRunAsync(["--default-app-status"], registrar, output, CancellationToken.None));
        Assert.Equal(0, await WindowsDefaultAppCommandLine.TryRunAsync(["--register-default-app"], registrar, output, CancellationToken.None));
    }
}
