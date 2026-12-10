using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmImageBuild.Tests;

public sealed class CommandLineAndComponentTests
{
    private static readonly string[] _build =
        ["build", "--base", "/b.qcow2", "--base-sha256", "abc", "--agent", "/a", "--agent-version", "0.1.1", "--out", "/o"];

    [Fact]
    public void A_build_command_parses_with_defaults_and_repeated_options()
    {
        var command = ImageBuildCommandLine.Parse([.. _build, "--package", "git", "--package", "curl", "--root", "/x", "--image-version", "4"]);
        Assert.False(command.IsError);
        Assert.Equal(VmGuestOs.Linux, command.Build!.Os);
        Assert.Equal(4, command.Build.Version);
        Assert.Equal(["git", "curl"], command.Build.Packages);
        Assert.Equal(["/x"], command.Build.AgentRoots);
        Assert.Equal(1, ImageBuildCommandLine.Parse(_build).Build!.Version);
    }

    [Fact]
    public void Tool_options_parse_and_a_malformed_one_is_a_usage_error()
    {
        var command = ImageBuildCommandLine.Parse([.. _build, "--tool", "ripgrep:14.1.1:abc:/tmp/rg.tar.gz", "--tool", "dotnet:11.0.100:def:/tmp/d.tgz"]);
        Assert.Equal(["ripgrep", "dotnet"], command.Build!.ToolArchives!.Select(t => t.Name));
        Assert.Equal("/tmp/rg.tar.gz", command.Build.ToolArchives![0].ArchivePath);
        Assert.Equal("abc", command.Build.ToolArchives[0].Sha256);
        Assert.True(ImageBuildCommandLine.Parse([.. _build, "--tool", "ripgrep:1"]).IsError);
        Assert.Null(ImageBuildCommandLine.Parse(_build).Build!.ToolArchives);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bogus")]
    [InlineData("build --base")]
    [InlineData("build --base /b --base /c")]
    [InlineData("verify --seal /s")]
    [InlineData("verify --seal /s --agent-version 1 --out /x")]
    [InlineData("build --base /b")]
    public void Bad_commands_are_usage_errors(string line)
    {
        Assert.True(ImageBuildCommandLine.Parse(line.Length == 0 ? [] : line.Split(' ')).IsError);
    }

    [Theory]
    [InlineData("--image-version", "0")]
    [InlineData("--image-version", "x")]
    [InlineData("--image-id", "nope")]
    public void Bad_numbers_and_ids_are_usage_errors(string name, string value) =>
        Assert.True(ImageBuildCommandLine.Parse([.. _build, name, value]).IsError);

    [Fact]
    public async Task The_runner_returns_two_for_usage_one_for_failure_and_zero_for_success()
    {
        var builder = new StubBuilder(new GuestImageBuildResult(GuestImageBuildOutcome.Built, "ok", "/i", "h", "/s"));
        using var o = new StringWriter();
        using var e = new StringWriter();
        Assert.Equal(2, await ImageBuildCommandLine.RunAsync(["x"], builder, o, e, TestContext.Current.CancellationToken));
        Assert.Equal(0, await ImageBuildCommandLine.RunAsync(_build, builder, o, e, TestContext.Current.CancellationToken));
        Assert.Contains("image: /i", o.ToString());
        builder.Result = new GuestImageBuildResult(GuestImageBuildOutcome.ToolFailed, "no");
        Assert.Equal(1, await ImageBuildCommandLine.RunAsync(_build, builder, o, e, TestContext.Current.CancellationToken));
        Assert.Equal(0, await ImageBuildCommandLine.RunAsync(["verify", "--seal", "/s", "--agent-version", "1"], new StubBuilder(new(GuestImageBuildOutcome.Verified, "v")), o, e, TestContext.Current.CancellationToken));
    }

    private sealed class StubBuilder(GuestImageBuildResult result) : IGuestImageBuilder
    {
        public GuestImageBuildResult Result { get; set; } = result;

        public VmGuestOs Os => VmGuestOs.Linux;

        public Task<GuestImageBuildResult> BuildAsync(GuestImageBuildRequest request, CancellationToken cancellationToken) => Task.FromResult(Result);

        public Task<GuestImageBuildResult> VerifyAsync(string sealRecordPath, string expectedGuestAgentVersion, CancellationToken cancellationToken) => Task.FromResult(Result);
    }

    [Fact]
    public void Options_default_to_safe_values_and_reject_bad_settings()
    {
        var defaults = VmImageBuildOptions.Bind(new ConfigurationBuilder().Build());
        Assert.Equal("qcow2", defaults.BaseImageFormat);
        Assert.False(defaults.AllowNetwork);
        foreach (var (key, value) in new[] { ("BaseImageFormat", "vmdk"), ("ToolTimeoutSeconds", "0"), ("NonceWaitSeconds", "99999"), ("VsockPort", "0"), ("QemuImgPath", "qemu img") })
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection([new($"{VmImageBuildOptions.SectionName}:{key}", value)]).Build();
            Assert.Throws<ArgumentException>(() => VmImageBuildOptions.Bind(config));
        }
    }

    [Fact]
    public void Loading_the_component_registers_both_builders_and_starts_nothing()
    {
        var services = new ServiceCollection();
        new VmImageBuildComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var builders = provider.GetServices<IGuestImageBuilder>().ToArray();
        Assert.Equal([VmGuestOs.Windows, VmGuestOs.Linux], builders.Select(b => b.Os).Order());
        Assert.Equal("vm-image-build", VmImageBuildComponent.ManifestDefinition.Id);
    }
}
