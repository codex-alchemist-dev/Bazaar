using Bazaar.Server.Host.Startup;
using Bazaar.Server.Hosting;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Tests;

public sealed class HostConfigFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-kekcfg-" + Guid.NewGuid().ToString("N"));
    private const string _key = "Bazaar:Identity:KekProvider";

    public HostConfigFilesTests() => Directory.CreateDirectory(Path.Combine(_root, "config"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private void WriteKekFile(string kind) =>
        File.WriteAllText(HostConfigFiles.KekFilePath(_root), $"{{\"Bazaar\":{{\"Identity\":{{\"KekProvider\":\"{kind}\"}}}}}}");

    private static IConfigurationBuilder Base(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)));

    [Fact]
    public void The_file_supplies_the_provider_when_nothing_else_sets_it()
    {
        WriteKekFile("tpm");
        var config = Base(($"{BazaarHostOptions.SectionName}:DataRoot", _root)).AddKekHostConfig().Build();

        Assert.Equal("tpm", config[_key]);
    }

    [Fact]
    public void The_custody_file_supplies_the_key_reference()
    {
        File.WriteAllText(HostConfigFiles.CustodyFilePath(_root), "{\"Bazaar\":{\"Host\":{\"KekReference\":\"systemd-creds:bazaar-kek\"}}}");
        var config = Base(($"{BazaarHostOptions.SectionName}:DataRoot", _root)).AddKekHostConfig().Build();

        Assert.Equal("systemd-creds:bazaar-kek", config["Bazaar:Host:KekReference"]);
    }

    [Fact]
    public void The_wag_file_supplies_the_wag_section_when_the_wag_setup_step_wrote_it()
    {
        File.WriteAllText(HostConfigFiles.WagFilePath(_root), "{\"Bazaar\":{\"Wag\":{\"Enabled\":true,\"AssertionSeconds\":45}}}");
        var config = Base(($"{BazaarHostOptions.SectionName}:DataRoot", _root)).AddKekHostConfig().Build();

        Assert.Equal("True", config["Bazaar:Wag:Enabled"]);
        Assert.Equal("45", config["Bazaar:Wag:AssertionSeconds"]);
    }

    [Fact]
    public void The_coding_file_supplies_the_harness_section_when_the_coding_setup_step_wrote_it()
    {
        File.WriteAllText(HostConfigFiles.CodingFilePath(_root), "{\"Coding\":{\"Harness\":{\"Enabled\":true,\"Repo\":\"r1\"}}}");
        var config = Base(($"{BazaarHostOptions.SectionName}:DataRoot", _root)).AddKekHostConfig().Build();

        Assert.Equal("True", config["Coding:Harness:Enabled"]);
        Assert.Equal("r1", config["Coding:Harness:Repo"]);
    }

    [Fact]
    public void An_environment_variable_still_wins_over_the_file()
    {
        WriteKekFile("tpm");
        Environment.SetEnvironmentVariable("BAZAARTEST__Bazaar__Identity__KekProvider", "file");
        try
        {
            var config = Base(($"{BazaarHostOptions.SectionName}:DataRoot", _root))
                .AddEnvironmentVariables("BAZAARTEST__")
                .AddKekHostConfig()
                .Build();

            Assert.Equal("file", config[_key]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BAZAARTEST__Bazaar__Identity__KekProvider", null);
        }
    }

    [Fact]
    public void A_missing_file_changes_nothing()
    {
        var config = Base(($"{BazaarHostOptions.SectionName}:DataRoot", _root)).AddKekHostConfig().Build();

        Assert.Null(config[_key]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/path")]
    public void A_blank_or_relative_data_root_adds_no_source(string? dataRoot)
    {
        var builder = Base(($"{BazaarHostOptions.SectionName}:DataRoot", dataRoot));
        var before = builder.Sources.Count;

        builder.AddKekHostConfig();

        Assert.Equal(before, builder.Sources.Count);
    }

    [Fact]
    public void Calling_twice_adds_each_file_once()
    {
        var builder = Base(($"{BazaarHostOptions.SectionName}:DataRoot", _root));

        var before = builder.Sources.Count;

        builder.AddKekHostConfig().AddKekHostConfig();

        // kek, wag, coding, intake, vault and custody: one source each, however many times it is called.
        Assert.Equal(before + 6, builder.Sources.Count);
    }
}
