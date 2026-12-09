using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.CodingEdit;
using Bazaar.Server.CodingRunner.Handlers;

namespace Bazaar.Server.CodingRunner.ToolResults;

/// <summary>
/// Spills over-size tool results into the agent's own worktree (doc 17, tool-result pipeline). The file goes under
/// <see cref="SpillDirectory"/> through <see cref="IWorktreeFiles"/>, so it sits in the work share and goes away with the worktree;
/// it is never in the Vault or the Passport folder. The model reads it back with <c>read</c> or <c>search</c>, which apply the usual
/// <see cref="PathJail"/>. The secret redactor runs before the write, so a spilled file holds no secret.
/// </summary>
public sealed class WorktreeToolResultSpiller(IWorktreeFilesSource source, ICodingToolHostContext host, ToolResultSpillOptions options) : IToolResultSpiller
{
    /// <summary>The worktree-relative folder spill files go to.</summary>
    public const string SpillDirectory = ".bazaar/spill";

    /// <inheritdoc />
    public async ValueTask<string> ApplyAsync(CodingToolCall toolCall, Guid? callId, string output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(toolCall);
        ArgumentNullException.ThrowIfNull(output);
        // Cheap bounds first: UTF-8 is at most 3 bytes per UTF-16 unit, so a short string cannot reach the cap.
        if (options.InlineCapBytes <= 0 || output.Length * 3L <= options.InlineCapBytes)
            return output;
        if (Encoding.UTF8.GetByteCount(output) <= options.InlineCapBytes || string.IsNullOrWhiteSpace(toolCall.WorktreeKey) || IsSpillRead(toolCall))
            return output;

        try
        {
            var worktree = host.FindWorktree(toolCall.WorktreeKey);
            var files = worktree is null ? null : source.FilesFor(worktree);
            if (files is null)
                return output;

            // Redact first: the preview and the file are both made from the redacted text.
            var redacted = SecretRedactor.Redact(output);
            var path = $"{SpillDirectory}/{(callId ?? Guid.NewGuid()):N}.txt";
            if (!(await PathJail.AuthorizeAsync(files, path, cancellationToken).ConfigureAwait(false)).Allowed)
                return output;
            // A nested ignore file keeps the spill folder out of any commit, whatever the git tools stage: "*" also ignores the file itself.
            const string ignorePath = SpillDirectory + "/.gitignore";
            if (!await files.ExistsAsync(ignorePath, cancellationToken).ConfigureAwait(false))
            {
                var ignore = "*\n"u8.ToArray();
                await files.WriteAsync(ignorePath, ignore, Convert.ToHexStringLower(SHA256.HashData(ignore)), cancellationToken).ConfigureAwait(false);
            }

            var bytes = Encoding.UTF8.GetBytes(redacted);
            await files.WriteAsync(path, bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)), cancellationToken).ConfigureAwait(false);
            return Preview(redacted, bytes.Length, path, options);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // A store failure must not lose the result: the model gets it whole, as it did before spilling existed.
            return output;
        }
    }

    /// <summary>The model-visible JSON for a spilled result. Public for tests.</summary>
    public static string Preview(string text, int totalBytes, string path, ToolResultSpillOptions options)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteBoolean("spilled", true);
            w.WriteNumber("bytes", totalBytes);
            w.WriteString("path", path);
            w.WriteString("note", "The result was too large to show whole. This is its start and end. Read the rest with the read tool (start_line, max_lines) or the search tool on this path.");
            w.WriteString("head", Utf8Slice.Head(text, options.PreviewHeadBytes));
            w.WriteString("tail", Utf8Slice.Tail(text, options.PreviewTailBytes));
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // Reading a spill file back must not spill again, or a big file could never be read.
    private static bool IsSpillRead(CodingToolCall call) =>
        call.Args.ValueKind == JsonValueKind.Object
        && call.Args.TryGetProperty("path", out var p)
        && p.ValueKind == JsonValueKind.String
        && p.GetString() is { } s
        && s.Replace('\\', '/').TrimStart('.', '/').StartsWith(SpillDirectory.TrimStart('.'), StringComparison.Ordinal);
}

/// <summary>Cuts text to a UTF-8 byte budget without splitting a character.</summary>
internal static class Utf8Slice
{
    public static string Head(string text, int maxBytes)
    {
        var bytes = 0;
        var end = 0;
        while (end < text.Length)
        {
            var step = char.IsHighSurrogate(text[end]) && end + 1 < text.Length ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(text.AsSpan(end, step));
            if (bytes + size > maxBytes)
                break;
            bytes += size;
            end += step;
        }

        return text[..end];
    }

    public static string Tail(string text, int maxBytes)
    {
        var bytes = 0;
        var start = text.Length;
        while (start > 0)
        {
            var step = char.IsLowSurrogate(text[start - 1]) && start - 2 >= 0 ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(text.AsSpan(start - step, step));
            if (bytes + size > maxBytes)
                break;
            bytes += size;
            start -= step;
        }

        return text[start..];
    }
}
