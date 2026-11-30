using Bazaar.Server.ProgramLogs.Abstractions;
using Cdax.Annales;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ProgramLogs.Tests;

public sealed class ProgramLogsComponentTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-programlogs-component-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataRoot))
        {
            Directory.Delete(_dataRoot, recursive: true);
        }
    }

    private static ServiceProvider Build(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        new ProgramLogsComponent().AddServices(services, configuration);
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public void Manifest_is_a_feature_with_no_audit_edge()
    {
        var manifest = new ProgramLogsComponent().Manifest;

        Assert.Equal("program-logs", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.Empty(manifest.DependsOn);
        Assert.Contains("feature:program-logs", manifest.Provides);
    }

    [Fact]
    public void The_root_defaults_to_a_logs_folder_under_the_data_root()
    {
        using var sp = Build(new() { ["Bazaar:Host:DataRoot"] = _dataRoot });

        Assert.Equal(Path.Combine(_dataRoot, "logs"), sp.GetRequiredService<ProgramLogsOptions>().RootPath);
        Assert.IsType<DayFileProgramLogSink>(sp.GetRequiredService<IProgramLogFileSink>());
    }

    [Fact]
    public void An_explicit_root_wins_over_the_data_root()
    {
        var explicitRoot = Path.Combine(_dataRoot, "elsewhere");
        using var sp = Build(new()
        {
            ["Bazaar:Host:DataRoot"] = _dataRoot,
            ["Bazaar:ProgramLogs:RootPath"] = explicitRoot,
        });

        Assert.Equal(explicitRoot, sp.GetRequiredService<ProgramLogsOptions>().RootPath);
    }

    [Fact]
    public void Without_a_root_or_a_data_root_registration_fails_and_names_the_key()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Build(new()));

        Assert.Contains("Bazaar:Host:DataRoot", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_global_minimum_fails_and_names_the_setting()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Build(new()
        {
            ["Bazaar:Host:DataRoot"] = _dataRoot,
            ["Bazaar:ProgramLogs:GlobalMinimum"] = "Loud",
        }));

        Assert.Contains("GlobalMinimum", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_pipeline_writes_a_program_log_entry_under_the_root()
    {
        using var sp = Build(new() { ["Bazaar:Host:DataRoot"] = _dataRoot });
        var pipeline = sp.GetRequiredService<ProgramLogPipeline>();
        var at = new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

        var written = await pipeline.WriteAsync(
            new ProgramLogEntry(at, ProgramLogLevel.Information, "program-logs-test", "probe", "component probe line"),
            TestContext.Current.CancellationToken);

        Assert.True(written);
        var files = Directory.EnumerateFiles(Path.Combine(_dataRoot, "logs"), "*.jsonl", SearchOption.AllDirectories);
        Assert.Contains(files, f => File.ReadAllText(f).Contains("component probe line", StringComparison.Ordinal));
    }
}
