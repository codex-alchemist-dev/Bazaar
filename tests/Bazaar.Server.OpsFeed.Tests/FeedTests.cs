using Bazaar.Client.Tui.Dashboard;
using Bazaar.Server.Kodo;
using Bazaar.Server.OpsFeed.Abstractions;
using Bazaar.Server.OpsPorts;
using Cdax.Kodo.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.OpsFeed.Tests;

public sealed class FeedTests : IDisposable
{
    private const string _canary = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-opsfeed-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private IConfiguration Config(bool enabled = true, string? level = null, string? poll = null)
    {
        var values = new Dictionary<string, string?> { ["Bazaar:Ops:DataDirectory"] = _dir, [OpsFeedOptions.EnabledKey] = enabled.ToString() };
        if (level is not null)
        {
            values[OpsFeedOptions.LogMinimumLevelKey] = level;
        }

        if (poll is not null)
        {
            values[OpsFeedOptions.KodoPollSecondsKey] = poll;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private ServiceProvider Build(IKodoStatusSource? kodo = null, bool enabled = true, string? level = null, string? poll = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_time);
        if (kodo is not null)
        {
            services.AddSingleton(kodo);
        }

        new OpsFeedComponent().AddServices(services, Config(enabled, level, poll));
        return services.BuildServiceProvider();
    }

    private static void Say(ILogger logger, LogLevel level, string message, Exception? exception = null) =>
        logger.Log(level, new EventId(1), message, exception, (m, _) => m);

    private OpsPortsOptions Ports() => OpsPortsOptions.FromConfiguration(Config());

    [Fact]
    public void Off_by_default_registers_no_provider_and_no_hosted_service()
    {
        var services = new ServiceCollection();
        new OpsFeedComponent().AddServices(services, new ConfigurationBuilder().Build());
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(ILoggerProvider));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));

        var explicitOff = new ServiceCollection();
        new OpsFeedComponent().AddServices(explicitOff, Config(enabled: false));
        Assert.DoesNotContain(explicitOff, d => d.ServiceType == typeof(ILoggerProvider));
        Assert.DoesNotContain(explicitOff, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void Manifest_names_the_module()
    {
        var manifest = OpsFeedComponent.ManifestDefinition;
        Assert.Equal("ops-feed", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Feature, manifest.Kind);
        Assert.Contains("feature:ops-feed", manifest.Provides);
    }

    [Fact]
    public void The_assembly_never_references_bazaar_server_or_client_core()
    {
        var names = typeof(OpsFeedComponent).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
        Assert.DoesNotContain("Bazaar.Server", names);
        Assert.DoesNotContain("Bazaar.Client.Core", names);
        Assert.DoesNotContain("Bazaar.Server.Kodo", names);
    }

    [Fact]
    public void Options_clamp_and_default()
    {
        Assert.False(OpsFeedOptionsReader.FromConfiguration(new ConfigurationBuilder().Build()).Enabled);
        var d = OpsFeedOptionsReader.FromConfiguration(new ConfigurationBuilder().Build());
        Assert.Equal(OpsLogLevel.Information, d.LogMinimumLevel);
        Assert.Equal(15, d.KodoPollSeconds);
        Assert.Equal(5, OpsFeedOptionsReader.FromConfiguration(Config(poll: "1")).KodoPollSeconds);
        Assert.Equal(300, OpsFeedOptionsReader.FromConfiguration(Config(poll: "99999")).KodoPollSeconds);
        Assert.Equal(15, OpsFeedOptionsReader.FromConfiguration(Config(poll: "soon")).KodoPollSeconds);
        Assert.Equal(OpsLogLevel.Warning, OpsFeedOptionsReader.FromConfiguration(Config(level: "warning")).LogMinimumLevel);
        Assert.Equal(OpsLogLevel.Information, OpsFeedOptionsReader.FromConfiguration(Config(level: "bogus")).LogMinimumLevel);
    }

    [Theory]
    [InlineData("Bazaar.Server.Kodo.KodoMonitor", "Kodo")]
    [InlineData("Bazaar.Server.Kodo", "Kodo")]
    [InlineData("Bazaar.Gateway.Router", "Gateway")]
    [InlineData("Microsoft.Hosting.Lifetime", "Lifetime")]
    [InlineData("Plain", "Plain")]
    [InlineData("", "app")]
    public void Module_is_the_shortened_category(string category, string expected) =>
        Assert.Equal(expected, OpsFeedLoggerProvider.ShortModule(category));

    private async Task<(ServiceProvider Provider, OpsFeedLogWriterService Writer)> StartLogging(string? level = null)
    {
        var provider = Build(level: level);
        var writer = provider.GetRequiredService<OpsFeedLogWriterService>();
        await writer.StartAsync(TestContext.Current.CancellationToken);
        return (provider, writer);
    }

    [Fact]
    public async Task Log_lines_round_trip_through_the_reader_with_level_filter_and_module()
    {
        var (provider, writer) = await StartLogging();
        await using var _ = provider;
        var logger = provider.GetServices<ILoggerProvider>().Single().CreateLogger("Bazaar.Server.Kodo.KodoMonitor");
        Say(logger, LogLevel.Debug, "below the floor");
        Say(logger, LogLevel.Information, "hello world");
        Say(logger, LogLevel.Error, "it failed", new InvalidOperationException("boom"));
        await writer.StopAsync(TestContext.Current.CancellationToken);

        var lines = await new FileOpsLogSource(Ports().LogFile).TailAsync(new OpsLogFilter(OpsLogLevel.Trace));
        Assert.Equal(2, lines.Count);
        Assert.Equal("hello world", lines[0].Message);
        Assert.Equal(OpsLogLevel.Information, lines[0].Level);
        Assert.Equal("Kodo", lines[0].Module);
        Assert.Equal(_time.GetUtcNow(), lines[0].At);
        Assert.Equal(OpsLogLevel.Error, lines[1].Level);
        Assert.Contains("InvalidOperationException: boom", lines[1].Message);
    }

    [Fact]
    public async Task Minimum_level_is_configurable()
    {
        var (provider, writer) = await StartLogging(level: "Warning");
        await using var _ = provider;
        var logger = provider.GetServices<ILoggerProvider>().Single().CreateLogger("X.Y");
        Say(logger, LogLevel.Information, "quiet");
        Say(logger, LogLevel.Warning, "loud");
        await writer.StopAsync(TestContext.Current.CancellationToken);

        var lines = await new FileOpsLogSource(Ports().LogFile).TailAsync(new OpsLogFilter(OpsLogLevel.Trace));
        Assert.Equal(["loud"], lines.Select(l => l.Message));
    }

    [Fact]
    public async Task A_secret_canary_never_reaches_the_file()
    {
        var (provider, writer) = await StartLogging();
        await using var _ = provider;
        var logger = provider.GetServices<ILoggerProvider>().Single().CreateLogger("Bazaar.Server.Sync.Worker");
        Say(logger, LogLevel.Warning, "calling with Authorization: Bearer " + _canary);
        Say(logger, LogLevel.Error, "failed", new InvalidOperationException("token=" + _canary));
        Say(logger, LogLevel.Warning, "url https://user:" + _canary + "@host/share");
        await writer.StopAsync(TestContext.Current.CancellationToken);

        var text = await File.ReadAllTextAsync(Ports().LogFile, TestContext.Current.CancellationToken);
        Assert.NotEmpty(text);
        Assert.DoesNotContain(_canary, text);
    }

    [Fact]
    public void Overflow_drops_the_oldest_and_never_blocks()
    {
        var queue = new OpsFeedLogBuffer(capacity: 3);
        var logger = new OpsFeedLoggerProvider(queue, OpsLogLevel.Information, _time).CreateLogger("Cat");
        for (var i = 0; i < 10; i++)
        {
            Say(logger, LogLevel.Information, "line " + i);
        }

        Assert.Equal(7, queue.DroppedCount);
        var kept = new List<string>();
        while (queue.Reader.TryRead(out var line))
        {
            kept.Add(line.Message);
        }

        Assert.Equal(["line 7", "line 8", "line 9"], kept);
    }

    [Fact]
    public async Task A_log_call_does_not_throw_when_the_formatter_does()
    {
        await using var provider = Build();
        var logger = provider.GetServices<ILoggerProvider>().Single().CreateLogger("Cat");
        logger.Log(LogLevel.Error, new EventId(1), "state", null, (_, _) => throw new InvalidOperationException("formatter"));
    }

    [Fact]
    public async Task A_locked_or_unwritable_log_file_is_swallowed_with_one_stderr_line()
    {
        // The log file path is a directory, so every append fails.
        var logPath = Path.Combine(_dir, "server-log.jsonl");
        Directory.CreateDirectory(logPath);
        var original = Console.Error;
        var err = new StringWriter();
        Console.SetError(err);
        try
        {
            var (provider, writer) = await StartLogging();
            await using var _ = provider;
            var logger = provider.GetServices<ILoggerProvider>().Single().CreateLogger("Cat");
            Say(logger, LogLevel.Error, "one");
            Say(logger, LogLevel.Error, "two");
            Say(logger, LogLevel.Error, "three");
            await writer.StopAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            Console.SetError(original);
        }

        var lines = err.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);
        Assert.Contains("ops-feed", lines[0]);
    }

    [Fact]
    public async Task A_torn_last_line_does_not_stop_the_reader_from_seeing_the_good_lines()
    {
        var (provider, writer) = await StartLogging();
        await using var _ = provider;
        Say(provider.GetServices<ILoggerProvider>().Single().CreateLogger("Cat"), LogLevel.Warning, "whole");
        await writer.StopAsync(TestContext.Current.CancellationToken);
        await File.AppendAllTextAsync(Ports().LogFile, "{\"at\":\"2026-12-12T08:", TestContext.Current.CancellationToken);

        var lines = await new FileOpsLogSource(Ports().LogFile).TailAsync(new OpsLogFilter(OpsLogLevel.Trace));
        Assert.Equal(["whole"], lines.Select(l => l.Message));
    }

    [Fact]
    public async Task Start_writes_a_started_event_with_a_unique_id_and_a_clean_stop_removes_the_marker()
    {
        await using var provider = Build();
        var health = provider.GetRequiredService<OpsFeedHealthService>();
        var marker = Path.Combine(_dir, OpsFeedHealthService.MarkerFileName);

        await health.StartAsync(TestContext.Current.CancellationToken);
        Assert.True(File.Exists(marker));
        await health.StopAsync(TestContext.Current.CancellationToken);
        Assert.False(File.Exists(marker));

        var events = await new FileOpsEventSource(Ports().EventFile).ReadRecentAsync(10);
        var started = Assert.Single(events);
        Assert.Equal(OpsEventKind.Info, started.Kind);
        Assert.Contains("started", started.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(started.Id));
        Assert.False(started.Major);
    }

    [Fact]
    public async Task A_marker_left_by_a_crashed_run_gives_a_restart_worked_event()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, OpsFeedHealthService.MarkerFileName), "x", TestContext.Current.CancellationToken);
        await using var provider = Build();
        var health = provider.GetRequiredService<OpsFeedHealthService>();

        await health.StartAsync(TestContext.Current.CancellationToken);
        await health.StopAsync(TestContext.Current.CancellationToken);

        var events = await new FileOpsEventSource(Ports().EventFile).ReadRecentAsync(10);
        Assert.Equal(2, events.Count);
        Assert.Contains(events, e => e.Kind == OpsEventKind.RestartWorked);
        Assert.Contains(events, e => e.Kind == OpsEventKind.Info);
        Assert.Equal(2, events.Select(e => e.Id).Distinct().Count());
        Assert.All(events, e => Assert.False(string.IsNullOrWhiteSpace(e.Id)));
    }

    [Fact]
    public async Task A_second_start_after_a_clean_stop_is_not_a_restart()
    {
        for (var run = 0; run < 2; run++)
        {
            await using var provider = Build();
            var health = provider.GetRequiredService<OpsFeedHealthService>();
            await health.StartAsync(TestContext.Current.CancellationToken);
            await health.StopAsync(TestContext.Current.CancellationToken);
        }

        var events = await new FileOpsEventSource(Ports().EventFile).ReadRecentAsync(10);
        Assert.DoesNotContain(events, e => e.Kind == OpsEventKind.RestartWorked);
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public async Task An_unwritable_event_file_does_not_stop_start()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "health-events.jsonl"));
        var original = Console.Error;
        var err = new StringWriter();
        Console.SetError(err);
        try
        {
            await using var provider = Build();
            var health = provider.GetRequiredService<OpsFeedHealthService>();
            await health.StartAsync(TestContext.Current.CancellationToken);
            await health.StopAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.Single(err.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task Kodo_leaving_and_returning_to_healthy_writes_one_fault_and_one_recovery()
    {
        var kodo = new FakeKodo("healthy");
        await using var provider = Build(kodo);
        var health = provider.GetRequiredService<OpsFeedHealthService>();

        health.Poll();
        health.Poll();
        kodo.State = "degraded"; _time.Advance(TimeSpan.FromSeconds(1));
        health.Poll();
        health.Poll();
        kodo.State = "failing"; _time.Advance(TimeSpan.FromSeconds(1));
        health.Poll();
        kodo.State = "recovering"; _time.Advance(TimeSpan.FromSeconds(1));
        health.Poll();
        kodo.State = "healthy"; _time.Advance(TimeSpan.FromSeconds(1));
        health.Poll();
        health.Poll();

        var events = (await new FileOpsEventSource(Ports().EventFile).ReadRecentAsync(10)).OrderBy(e => e.At).ToList();
        Assert.Equal([OpsEventKind.Fault, OpsEventKind.Recovery], events.Select(e => e.Kind));
        Assert.All(events, e => Assert.False(e.Major));
        Assert.NotEqual(events[0].Id, events[1].Id);
    }

    [Fact]
    public async Task A_second_fault_after_recovery_is_a_new_fault()
    {
        var kodo = new FakeKodo("healthy");
        await using var provider = Build(kodo);
        var health = provider.GetRequiredService<OpsFeedHealthService>();
        health.Poll();
        foreach (var state in new[] { "failing", "healthy", "frozen" })
        {
            kodo.State = state;
            _time.Advance(TimeSpan.FromSeconds(1));
            health.Poll();
        }

        var events = await new FileOpsEventSource(Ports().EventFile).ReadRecentAsync(10);
        Assert.Equal(2, events.Count(e => e.Kind == OpsEventKind.Fault));
        Assert.Equal(1, events.Count(e => e.Kind == OpsEventKind.Recovery));
    }

    [Fact]
    public async Task Starting_unhealthy_is_one_fault_and_no_snapshot_or_disabled_kodo_is_nothing()
    {
        var kodo = new FakeKodo("failing");
        await using var provider = Build(kodo);
        var health = provider.GetRequiredService<OpsFeedHealthService>();
        health.Poll();
        health.Poll();
        kodo.State = null;
        health.Poll();
        kodo.State = "healthy"; _time.Advance(TimeSpan.FromSeconds(1));
        kodo.Enabled = false;
        health.Poll();

        var events = await new FileOpsEventSource(Ports().EventFile).ReadRecentAsync(10);
        Assert.Equal([OpsEventKind.Fault], events.Select(e => e.Kind));
    }

    [Fact]
    public async Task No_kodo_module_means_no_events_and_no_error()
    {
        await using var provider = Build();
        provider.GetRequiredService<OpsFeedHealthService>().Poll();
        Assert.False(File.Exists(Ports().EventFile));
    }

    [Fact]
    public async Task The_poll_loop_follows_the_time_provider()
    {
        var kodo = new FakeKodo("healthy");
        await using var provider = Build(kodo, poll: "10");
        var health = provider.GetRequiredService<OpsFeedHealthService>();
        await health.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        kodo.State = "failing"; _time.Advance(TimeSpan.FromSeconds(1));
        _time.Advance(TimeSpan.FromSeconds(10));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        IReadOnlyList<OpsEvent> events = [];
        while (DateTime.UtcNow < deadline && !events.Any(e => e.Kind == OpsEventKind.Fault))
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            events = await new FileOpsEventSource(Ports().EventFile).ReadRecentAsync(10);
        }

        await health.StopAsync(TestContext.Current.CancellationToken);
        Assert.Contains(events, e => e.Kind == OpsEventKind.Fault);
    }

    private sealed class FakeKodo(string? state) : IKodoStatusSource
    {
        public string? State { get; set; } = state;

        public bool Enabled { get; set; } = true;

        public KodoStatusSnapshotDto? Latest => State is null
            ? null
            : new KodoStatusSnapshotDto(KodoStatusSnapshotDto.CurrentSchemaVersion, 1, new KodoStatusDto(State, null, 90, DateTimeOffset.UnixEpoch, []), null, []);

        public IReadOnlyList<KodoJournalEntryView> RecentJournal(int limit) => [];

        public KodoJournalProofView? JournalProof(long sequence) => null;
    }
}
