using Bazaar.Server.ProgramLogs;
using Bazaar.Server.ProgramLogs.Abstractions;
using Cdax.Annales;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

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

    private static IConfiguration Config(string? dataRoot) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(dataRoot is null
                ? new Dictionary<string, string?>()
                : new Dictionary<string, string?> { [ProgramLogsComponent.DataRootKey] = dataRoot })
            .Build();

    [Fact]
    public void Manifest_is_a_feature_with_its_own_provides_name()
    {
        var manifest = ProgramLogsComponent.ManifestDefinition;

        Assert.Equal("program-logs", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Feature, manifest.Kind);
        Assert.Equal(["feature:program-logs"], manifest.Provides);
        Assert.Empty(manifest.DependsOn);
    }

    [Fact]
    public async Task Entries_reach_the_day_file_sink_under_the_data_root()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new ProgramLogsComponent().AddServices(services, Config(_dataRoot));
        await using var provider = services.BuildServiceProvider();
        var writer = provider.GetServices<IHostedService>().OfType<ProgramLogWriterService>().Single();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("kodo");
        TestLog.DiskFull(logger, "vault");
        TestLog.SyncFailed(logger, new InvalidOperationException("boom"));

        // Stop flushes whatever is still queued, so the file is complete once StopAsync returns.
        await writer.StopAsync(TestContext.Current.CancellationToken);

        var globalFiles = Directory.GetFiles(Path.Combine(_dataRoot, "logs", "global"), "*.jsonl");
        var moduleFiles = Directory.GetFiles(Path.Combine(_dataRoot, "logs", "module", "kodo"), "*.jsonl");
        Assert.Single(globalFiles);
        Assert.Single(moduleFiles);

        var global = await File.ReadAllTextAsync(globalFiles[0], TestContext.Current.CancellationToken);
        Assert.Contains("disk almost full for vault", global);
        Assert.Contains("sync failed", global);
        Assert.Contains("System.InvalidOperationException: boom", global);
        Assert.Equal(0, writer.FailedCount);
    }

    [Fact]
    public void Logger_drops_information_when_the_buffer_is_full_and_counts_them()
    {
        var buffer = new ProgramLogBuffer(1);
        var logger = new ProgramLogLoggerProvider(buffer, ProgramLogLevel.Trace).CreateLogger("kodo");

        TestLog.Info(logger, "first");
        TestLog.Info(logger, "second");
        TestLog.Info(logger, "third");

        Assert.Equal(2, buffer.DroppedCount);
        Assert.True(buffer.Reader.TryRead(out var kept));
        Assert.Equal("first", kept.Message);
        Assert.False(buffer.Reader.TryRead(out _));
    }

    [Fact]
    public void An_exception_entry_survives_a_full_normal_lane()
    {
        var buffer = new ProgramLogBuffer(1, reservedForErrors: 1);
        var logger = new ProgramLogLoggerProvider(buffer, ProgramLogLevel.Trace).CreateLogger("kodo");

        TestLog.Info(logger, "fills the normal lane");
        TestLog.Info(logger, "dropped");
        TestLog.SyncFailed(logger, new InvalidOperationException("boom"));

        Assert.Equal(1, buffer.DroppedCount);
        Assert.True(buffer.Reader.TryRead(out _));
        Assert.True(buffer.Reader.TryRead(out var error));
        Assert.NotNull(error.Exception);
    }

    [Fact]
    public void A_full_reserved_lane_writes_the_exception_to_the_emergency_folder_redacted()
    {
        var emergency = Path.Combine(_dataRoot, "_emergency");
        var buffer = new ProgramLogBuffer(1, reservedForErrors: 1, emergency);
        var logger = new ProgramLogLoggerProvider(buffer, ProgramLogLevel.Trace).CreateLogger("kodo");
        var previous = Console.Error;
        Console.SetError(new StringWriter());
        try
        {
            TestLog.SyncFailed(logger, new InvalidOperationException("one"));
            TestLog.SyncFailed(logger, new InvalidOperationException("two"));
            TestLog.SyncFailed(logger, new InvalidOperationException("token=" + _canary));
        }
        finally
        {
            Console.SetError(previous);
        }

        Assert.Equal(1, buffer.EmergencyCount);
        Assert.Equal(0, buffer.DroppedCount);
        var text = File.ReadAllText(Assert.Single(Directory.GetFiles(emergency, "*.jsonl")));
        Assert.Contains("sync failed", text);
        Assert.DoesNotContain(_canary, text);
    }

    private const string _canary = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";

    [Fact]
    public void Logger_never_queues_debug_entries_without_an_exception_below_the_floor()
    {
        var buffer = new ProgramLogBuffer(8);
        var logger = new ProgramLogLoggerProvider(buffer, ProgramLogLevel.Information).CreateLogger("kodo");

        TestLog.Debug(logger, "too quiet");

        Assert.Equal(0, buffer.DroppedCount);
        Assert.False(buffer.Reader.TryRead(out _));
    }

    [Fact]
    public void A_debug_entry_with_an_exception_bypasses_the_floor()
    {
        var buffer = new ProgramLogBuffer(8);
        var logger = new ProgramLogLoggerProvider(buffer, ProgramLogLevel.Information).CreateLogger("kodo");

        var failure = new InvalidOperationException("boom");
        if (logger.IsEnabled(LogLevel.Critical))
        {
            logger.Log(LogLevel.Debug, new EventId(1), "state", failure, (s, _) => s);
        }

        Assert.True(buffer.Reader.TryRead(out var entry));
        Assert.NotNull(entry.Exception);
    }

    [Fact]
    public async Task Secrets_never_reach_the_day_file_and_a_long_traceback_is_written_whole()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new ProgramLogsComponent().AddServices(services, Config(_dataRoot));
        await using var provider = services.BuildServiceProvider();
        var writer = provider.GetServices<IHostedService>().OfType<ProgramLogWriterService>().Single();
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("kodo");

        TestLog.Warn(logger, "calling with Authorization: Bearer " + _canary);
        TestLog.DiskFull(logger, "https://user:" + _canary + "@host/share");
        var tail = new string('x', 100 * 1024) + "END-OF-TRACE";
        TestLog.SyncFailed(logger, new InvalidOperationException("password=" + _canary + " " + tail));
        await writer.StopAsync(TestContext.Current.CancellationToken);

        var text = await File.ReadAllTextAsync(Directory.GetFiles(Path.Combine(_dataRoot, "logs", "global"), "*.jsonl").Single(), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(_canary, text);
        Assert.Contains("END-OF-TRACE", text);
    }

    [Fact]
    public void A_rule_that_throws_replaces_only_that_field()
    {
        var throwing = new System.Text.RegularExpressions.Regex("x", System.Text.RegularExpressions.RegexOptions.None);
        var rule = new SecretRedactionRule([new Cdax.Telemetry.Redaction.RedactionRule("secret.test", throwing, _ => throw new InvalidOperationException("rule failed"))]);

        Assert.Equal(SecretRedactionRule.FailedMarker, rule.Apply("an x here"));
        Assert.Equal("clean", rule.Apply("clean"));
    }

    [Fact]
    public void Missing_data_root_degrades_without_throwing_and_says_so_once()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var previous = Console.Error;
        var stderr = new StringWriter();
        Console.SetError(stderr);
        try
        {
            new ProgramLogsComponent().AddServices(services, Config(null));
        }
        finally
        {
            Console.SetError(previous);
        }

        using var provider = services.BuildServiceProvider();
        Assert.DoesNotContain(provider.GetServices<ILoggerProvider>(), p => p is ProgramLogLoggerProvider);
        Assert.DoesNotContain(provider.GetServices<IHostedService>(), s => s is ProgramLogWriterService);
        Assert.Single(stderr.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("program-logs", stderr.ToString());
    }

    [Fact]
    public void Unusable_data_root_degrades_without_throwing()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var previous = Console.Error;
        Console.SetError(new StringWriter());
        try
        {
            new ProgramLogsComponent().AddServices(services, Config("bad\0root"));
        }
        finally
        {
            Console.SetError(previous);
        }

        using var provider = services.BuildServiceProvider();
        Assert.DoesNotContain(provider.GetServices<ILoggerProvider>(), p => p is ProgramLogLoggerProvider);
    }
}
