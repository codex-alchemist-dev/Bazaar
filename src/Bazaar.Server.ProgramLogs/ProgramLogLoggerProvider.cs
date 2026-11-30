using System.Globalization;
using Cdax.Annales;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.ProgramLogs;

/// <summary>
/// The <c>ILogger</c> provider that feeds the program log buffer (doc 81 section 6.1). Each category becomes the entry's module id, so
/// the file layout is per module. Entries below <paramref name="floor"/> are not queued, except Error and above and entries with an exception.
/// </summary>
public sealed class ProgramLogLoggerProvider(ProgramLogBuffer buffer, ProgramLogLevel floor) : ILoggerProvider
{
    /// <summary>Creates a logger for one category.</summary>
    /// <param name="categoryName">The category, used as the entry's module id.</param>
    public ILogger CreateLogger(string categoryName) => new ProgramLogLogger(categoryName, buffer, floor);

    /// <summary>Nothing to release: the buffer belongs to the component's container, not to the provider.</summary>
    public void Dispose()
    {
    }
}

/// <summary>One category's logger. Writes an entry to the buffer and returns; it never throws into the caller.</summary>
internal sealed class ProgramLogLogger(string category, ProgramLogBuffer buffer, ProgramLogLevel floor) : ILogger
{
    private const string _originalFormat = "{OriginalFormat}";

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && ToProgramLevel(logLevel) >= floor;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        // Floor rule (doc 81 section 6.7): Error and above, and any entry with an exception, are never filtered by tier.
        var level = ToProgramLevel(logLevel);
        if (logLevel == LogLevel.None || (level < floor && exception is null && level < ProgramLogLevel.Error))
        {
            return;
        }

        var (template, properties) = Describe(state);
        var entry = new ProgramLogEntry(
            DateTimeOffset.UtcNow,
            level,
            category,
            template,
            formatter(state, exception),
            TraceId: System.Diagnostics.Activity.Current?.TraceId.ToHexString(),
            Properties: properties,
            Exception: exception is null ? null : ProgramLogErrorInfo.FromException(exception));
        buffer.TryEnqueue(entry);
    }

    /// <summary>Splits the logger state into the message template and its named values.</summary>
    private static (string Template, IReadOnlyDictionary<string, string>? Properties) Describe<TState>(TState state)
    {
        if (state is not IReadOnlyList<KeyValuePair<string, object?>> pairs)
        {
            return (string.Empty, null);
        }

        var template = string.Empty;
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            if (key == _originalFormat)
            {
                template = value as string ?? string.Empty;
            }
            else
            {
                properties[key] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            }
        }

        return (template, properties.Count == 0 ? null : properties);
    }

    private static ProgramLogLevel ToProgramLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => ProgramLogLevel.Trace,
        LogLevel.Debug => ProgramLogLevel.Debug,
        LogLevel.Information => ProgramLogLevel.Information,
        LogLevel.Warning => ProgramLogLevel.Warning,
        LogLevel.Error => ProgramLogLevel.Error,
        _ => ProgramLogLevel.Critical,
    };
}
