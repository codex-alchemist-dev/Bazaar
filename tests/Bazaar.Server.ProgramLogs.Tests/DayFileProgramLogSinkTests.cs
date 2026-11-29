using Bazaar.Server.ProgramLogs;
using Bazaar.Server.ProgramLogs.Abstractions;
using Cdax.Annales;

namespace Bazaar.Server.ProgramLogs.Tests;

public sealed class DayFileProgramLogSinkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-programlogs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Pipeline_writes_global_and_module_day_files()
    {
        var options = new ProgramLogsOptions(_root);
        using var sink = new DayFileProgramLogSink(options);
        var pipeline = new ProgramLogPipeline(
            new LogVerbosityPolicy(options.GlobalMinimum),
            new RedactionPipeline(),
            sink);

        var at = new DateTimeOffset(2026, 11, 19, 8, 0, 0, TimeSpan.Zero);
        await pipeline.WriteAsync(new ProgramLogEntry(at, ProgramLogLevel.Warning, "kodo", "t", "disk low"), TestContext.Current.CancellationToken);
        await pipeline.WriteAsync(new ProgramLogEntry(at, ProgramLogLevel.Warning, "kodo", "t", "disk again"), TestContext.Current.CancellationToken);

        var global = await File.ReadAllLinesAsync(Path.Combine(_root, "global", "2026-11-19.jsonl"), TestContext.Current.CancellationToken);
        var module = await File.ReadAllLinesAsync(Path.Combine(_root, "module", "kodo", "2026-11-19.jsonl"), TestContext.Current.CancellationToken);
        Assert.Equal(2, global.Length);
        Assert.Equal(2, module.Length);
        Assert.Contains("\"message\":\"disk low\"", global[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Trace_entries_go_to_trace_files()
    {
        var options = new ProgramLogsOptions(_root, ProgramLogLevel.Trace);
        using var sink = new DayFileProgramLogSink(options);
        var pipeline = new ProgramLogPipeline(new LogVerbosityPolicy(options.GlobalMinimum), new RedactionPipeline(), sink);

        await pipeline.WriteAsync(new ProgramLogEntry(DateTimeOffset.UnixEpoch, ProgramLogLevel.Trace, "kodo", "t", "detail"), TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(_root, "global", "1970-01-01.trace.jsonl")));
        Assert.False(File.Exists(Path.Combine(_root, "global", "1970-01-01.jsonl")));
    }

    [Fact]
    public async Task Paths_that_escape_the_root_are_refused()
    {
        using var sink = new DayFileProgramLogSink(new ProgramLogsOptions(_root));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => sink.AppendLineAsync("global/../../escape.jsonl", new byte[] { 0x0A }, TestContext.Current.CancellationToken).AsTask());
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "escape.jsonl")));
    }

    [Fact]
    public void Options_keep_documented_defaults()
    {
        var options = new ProgramLogsOptions(_root);
        Assert.Equal(ProgramLogLevel.Information, options.GlobalMinimum);
        Assert.Equal(30, options.DefaultRetentionDays);
        Assert.Equal(3, options.TraceRetentionDays);
    }
}
