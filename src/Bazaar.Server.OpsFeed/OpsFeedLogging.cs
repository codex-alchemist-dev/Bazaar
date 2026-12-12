using System.Threading.Channels;
using Bazaar.Client.Tui.Dashboard;
using Bazaar.Server.OpsFeed.Abstractions;
using Bazaar.Server.OpsPorts;
using Bazaar.Server.ProgramLogs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.OpsFeed;

/// <summary>
/// The bounded hand-off between logger calls and the file writer. A full queue drops the oldest line, so a log call never waits.
/// </summary>
public sealed class OpsFeedLogBuffer
{
    private long _dropped;
    private readonly Channel<OpsLogLine> _channel;

    public OpsFeedLogBuffer(int capacity = OpsFeedOptionsReader.QueueCapacity)
    {
        _channel = Channel.CreateBounded<OpsLogLine>(
            new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Increment(ref _dropped));
    }

    /// <summary>Lines dropped because the queue was full.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    internal ChannelReader<OpsLogLine> Reader => _channel.Reader;

    public void Enqueue(OpsLogLine line) => _channel.Writer.TryWrite(line);
}

/// <summary>
/// The <c>ILogger</c> provider that feeds the TUI's log file (doc 58 work package 4c). Lines at or above the minimum level are queued with
/// the secret redaction of the program logs applied; <c>module</c> is the shortened category. It never blocks and never throws.
/// </summary>
public sealed class OpsFeedLoggerProvider(OpsFeedLogBuffer queue, OpsLogLevel minimum, TimeProvider time) : ILoggerProvider
{
    private const int _maxMessageLength = 4096;

    private static readonly SecretRedactionRule _redaction = new();

    public ILogger CreateLogger(string categoryName) => new FeedLogger(ShortModule(categoryName), queue, minimum, time);

    public void Dispose()
    {
    }

    /// <summary>
    /// <c>Bazaar.Server.Kodo.KodoMonitor</c> becomes <c>Kodo</c> (the module's namespace segment); any other category becomes its last
    /// segment. A blank category is <c>app</c>. Capped at 40 characters.
    /// </summary>
    internal static string ShortModule(string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return "app";
        }

        var parts = category.Trim().Split('.', StringSplitOptions.RemoveEmptyEntries);
        var skip = parts.Length > 2 && parts[0] == "Bazaar" ? (parts[1] == "Server" ? 2 : 1) : -1;
        var name = skip >= 0 && skip < parts.Length - 1 ? parts[skip] : parts.Length > 0 ? parts[^1] : "app";
        return name.Length > 40 ? name[..40] : name;
    }

    internal static string Redact(string text) =>
        _redaction.Apply(text.Length > _maxMessageLength ? text[.._maxMessageLength] : text);

    private sealed class FeedLogger(string module, OpsFeedLogBuffer queue, OpsLogLevel minimum, TimeProvider time) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && ToOps(logLevel) >= minimum;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
#pragma warning disable CA1031 // A log call must never throw into the caller.
            try
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                var message = formatter(state, exception);
                if (exception is not null)
                {
                    message += $" ({exception.GetType().Name}: {exception.Message})";
                }

                queue.Enqueue(new OpsLogLine(time.GetUtcNow(), ToOps(logLevel), module, Redact(message)));
            }
            catch (Exception)
            {
                // Dropped: the feed is a convenience and must not affect the caller.
            }
#pragma warning restore CA1031
        }

        private static OpsLogLevel ToOps(LogLevel level) => level switch
        {
            LogLevel.Trace => OpsLogLevel.Trace,
            LogLevel.Debug => OpsLogLevel.Debug,
            LogLevel.Information => OpsLogLevel.Information,
            LogLevel.Warning => OpsLogLevel.Warning,
            LogLevel.Error => OpsLogLevel.Error,
            _ => OpsLogLevel.Critical,
        };
    }
}

/// <summary>
/// Drains the queue into the log file on a background task. A write failure is reported once on standard error and the line is lost; on
/// stop the lines still queued are written before the task ends.
/// </summary>
public sealed class OpsFeedLogWriterService(OpsFeedLogBuffer queue, OpsLogFileWriter writer) : BackgroundService
{
    private readonly FeedFailure _failure = new("log");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var line in queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                Write(line);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stop requested: flush below.
        }

        while (queue.Reader.TryRead(out var line))
        {
            Write(line);
        }
    }

    private void Write(OpsLogLine line)
    {
#pragma warning disable CA1031 // Any failure (locked file, full disk) is swallowed after one stderr line.
        try
        {
            writer.Append(line);
            _failure.Succeeded();
        }
        catch (Exception ex)
        {
            _failure.Failed(ex);
        }
#pragma warning restore CA1031
    }
}
