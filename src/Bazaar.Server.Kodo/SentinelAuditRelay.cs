using System.Globalization;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Kodo;

/// <summary>
/// Carries the sentinel's journal into the audit log (doc 46 sections 7.8 and 18.3). The sentinel is a separate process that shares
/// nothing with the server beyond the verifier, so it cannot append to the audit chain itself. It writes its own journal line for each
/// slot switch, rollback and tamper decision; this relay reads those lines and appends one <see cref="AuditEntry"/> per line through
/// <see cref="IAuditLog"/>, so the chain stays the single audit record and Kodo makes no chain of its own.
/// </summary>
/// <remarks>
/// Delivery is at least once and in order: the byte offset of the last line handed to the audit log is kept in a cursor file next to the
/// journal, and only advances after the append returns. A line that is not valid JSON is skipped and counted, never retried. With no
/// <see cref="IAuditLog"/> registered the relay does nothing and says so once.
/// </remarks>
internal sealed partial class SentinelAuditRelay(KodoServerOptions options, IAuditLog? audit, TimeProvider time, ILogger<SentinelAuditRelay> logger) : BackgroundService
{
    /// <summary>The sentinel's journal file name (the sentinel project writes it; the layout is part of doc 46 section 7.8).</summary>
    internal const string JournalFileName = "kodo.sentinel.journal.jsonl";

    /// <summary>The file that holds the offset already relayed.</summary>
    internal const string CursorFileName = "kodo.sentinel.audit.cursor";

    /// <summary>The audit actor for every relayed entry.</summary>
    internal const string Actor = "kodo-sentinel";

    private static readonly TimeSpan _poll = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (audit is null || string.IsNullOrWhiteSpace(options.DataDirectory))
        {
            LogIdle(logger);
            return;
        }

        try
        {
            using PeriodicTimer timer = new(_poll, time);
            do
            {
                try
                {
                    await RelayOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    LogPassFailed(logger, error);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    /// <summary>Relays every complete journal line past the cursor. Returns how many entries were appended.</summary>
    internal async Task<int> RelayOnceAsync(CancellationToken ct)
    {
        if (audit is null || string.IsNullOrWhiteSpace(options.DataDirectory))
        {
            return 0;
        }

        string journalPath = Path.Combine(options.DataDirectory, JournalFileName);
        if (!File.Exists(journalPath))
        {
            return 0;
        }

        string cursorPath = Path.Combine(options.DataDirectory, CursorFileName);
        long offset = ReadCursor(cursorPath);
        byte[] bytes;
        using (FileStream stream = new(journalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            // A journal shorter than the cursor was replaced: start again from the top rather than skip new lines.
            if (offset > stream.Length)
            {
                offset = 0;
            }

            stream.Seek(offset, SeekOrigin.Begin);
            bytes = new byte[stream.Length - offset];
            stream.ReadExactly(bytes);
        }

        int relayed = 0;
        int position = 0;
        while (position < bytes.Length)
        {
            int newline = Array.IndexOf(bytes, (byte)'\n', position);
            if (newline < 0)
            {
                break; // A line still being written: leave it for the next pass.
            }

            ReadOnlySpan<byte> line = bytes.AsSpan(position, newline - position);
            if (TryBuildEntry(line, out AuditEntry? entry))
            {
                await audit.AppendAsync(entry!, ct).ConfigureAwait(false);
                relayed++;
            }
            else
            {
                LogSkippedLine(logger);
            }

            position = newline + 1;
            WriteCursor(cursorPath, offset + position);
        }

        return relayed;
    }

    private static bool TryBuildEntry(ReadOnlySpan<byte> line, out AuditEntry? entry)
    {
        entry = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(line.ToArray());
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("kind", out JsonElement kind)
                || kind.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(kind.GetString())
                || !root.TryGetProperty("at", out JsonElement at)
                || !at.TryGetDateTimeOffset(out DateTimeOffset ts))
            {
                return false;
            }

            // The payload is the sentinel's own record, unchanged: slots, cause and detail are identifiers and codes, never content.
            entry = new AuditEntry(ts, Actor, "kodo." + kind.GetString(), Encoding.UTF8.GetString(line));
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static long ReadCursor(string path)
    {
        try
        {
            return long.TryParse(File.ReadAllText(path), NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : 0;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return 0;
        }
    }

    private static void WriteCursor(string path, long offset)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, offset.ToString(CultureInfo.InvariantCulture));
        File.Move(temp, path, overwrite: true);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The sentinel audit relay is idle: no audit log or no Kodo data directory is configured.")]
    private static partial void LogIdle(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sentinel journal line was not valid and was skipped.")]
    private static partial void LogSkippedLine(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sentinel audit relay pass failed; it retries on the next tick.")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
