using Bazaar.Conduit.Ssh;
using Bazaar.Conduit.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Conduit.Tests.Ssh;

// Exercises the host's real SSH launcher, which stays with the host and is not in Module.Conduit.
public sealed class SystemSshProcessLauncherTests
{
    private const int _localPort = 7443;
    private const string _host = "jump.example.test";
    private const string _user = "tunnel";
    private const int _remotePort = 9000;

    private static Dictionary<string, object> ValidSettings() => new()
    {
        ["conduit.ssh.jump_host"] = _host,
        ["conduit.ssh.jump_user"] = _user,
        ["conduit.ssh.remote_port"] = _remotePort,
    };

    [Fact]
    public async Task Real_launcher_with_a_missing_binary_fails_binary_not_found()
    {
        var module = new SshReverseModule(new SystemSshProcessLauncher());
        var settings = ValidSettings();
        settings["conduit.ssh.binary_path"] = "/nonexistent/bazaar-ssh-missing";

        await module.StartAsync(Contexts.Create(new FakeTimeProvider(), settings, _localPort), CancellationToken.None);

        Assert.Equal(ConduitModuleState.Failed, module.Status.State);
        Assert.Equal("binary-not-found", module.Status.Reason);
    }
}
